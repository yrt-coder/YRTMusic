// YRT-GPT. Native online preview playback, independent of browser/download/history state.
using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed class PlaybackSnapshot
    {
        public string State { get; internal set; }
        public double PositionSeconds { get; internal set; }
        public double? DurationSeconds { get; internal set; }
        public string Title { get; internal set; }
        public string Error { get; internal set; }
        public string Url { get; internal set; }
        public int Volume { get; internal set; }
        public bool CanSeek { get; internal set; }
        public int? BufferingTargetMs { get; internal set; }
        public bool RepeatOne { get; internal set; }
        public int LoopIteration { get; internal set; }
        public long Generation { get; internal set; }
        public long Sequence { get; internal set; }
    }

    /// <summary>
    /// Owns an invisible Windows Media Player COM object on a dedicated STA.
    /// No content is loaded or played by construction. PlayAsync is an explicit user action.
    /// Changed runs on the player thread; consumers must marshal their UI updates.
    /// Position/duration come from the actual media engine, never an application clock.
    /// </summary>
    internal sealed class NativeOnlinePlayer : IPlaybackEngine
    {
        private readonly object sync = new object();
        private readonly TaskCompletionSource<Control> dispatcherReady = new TaskCompletionSource<Control>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread thread;
        private Control dispatcher;
        private ApplicationContext context;
        private System.Windows.Forms.Timer timer;
        private object player, controls, settings, errors, network;
        private int disposed;
        private int volume = 35;
        private int bufferingTargetMs = OnlinePlayer.DefaultNativeBufferingTargetMs;
        private int openingTimeoutSeconds = 45;
        private int balance;
        private bool repeatOne;
        private long requestedGeneration;
        private long activeGeneration;
        private long sequence;
        private long activeCycle;
        private long queuedEndCycle = -1;
        private int loopIteration, startupPlayAttempts, suppressNativeEvents;
        private double lastPosition;
        private double? lastDuration;
        private Action<int> nativePlayStateChanged;
        private bool nativeEventsAttached;
        // Values verified against Microsoft's Windows SDK wmp.h / wmpids.h.
        private static readonly Guid NativeEventsId = new Guid("6BF52A51-394A-11d3-B153-00C04F79FAA6");
        private const int PlayStateChangedDispatchId = 5101;
        private string url = "", title = "", desired = "Stopped";
        private bool played;
        private DateTime openingStarted, lastPlayRequest;
        private TaskCompletionSource<bool> pendingPlay;
        private PlaybackSnapshot current = new PlaybackSnapshot { State = "Idle", Title = "", Url = "", Volume = 35 };

        public event Action<PlaybackSnapshot> Changed;

        public NativeOnlinePlayer()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "YRT Music online preview" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public PlaybackSnapshot Current { get { lock (sync) return Copy(current); } }

        public void SetRepeatOne(bool enabled)
        {
            ThrowIfDisposed();
            lock (sync) repeatOne = enabled;
            Queue(delegate
            {
                PlaybackSnapshot snapshot = Current;
                Publish(snapshot);
            });
        }

        public async Task PlayAsync(string mediaUrl, string mediaTitle, CancellationToken token)
        {
            ValidateUrl(mediaUrl);
            ThrowIfDisposed();
            token.ThrowIfCancellationRequested();
            long generation = Interlocked.Increment(ref requestedGeneration);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(delegate
            {
                Queue(delegate
                {
                    if (activeGeneration == generation) StopCore();
                    completion.TrySetCanceled();
                });
            }))
            {
                await InvokeAsync(delegate
                {
                    if (token.IsCancellationRequested || generation != Interlocked.Read(ref requestedGeneration)) { completion.TrySetCanceled(); return; }
                    try { StartCore(mediaUrl, mediaTitle ?? "", generation, completion); }
                    catch (Exception error) { Fail(error); completion.TrySetException(Unwrap(error)); }
                }).ConfigureAwait(false);
                await completion.Task.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
        }

        public void Pause()
        {
            ThrowIfDisposed();
            Queue(delegate
            {
                if (player == null || String.IsNullOrEmpty(url) || desired == "Stopped" || desired == "Ended" || desired == "Failed") return;
                desired = "Paused";
                Method(controls, "pause");
                Poll();
            });
        }

        public void Resume()
        {
            ThrowIfDisposed();
            Queue(delegate
            {
                if (String.IsNullOrEmpty(url)) return;
                if (player == null || String.IsNullOrEmpty(Convert.ToString(Get(player, "URL"), CultureInfo.InvariantCulture)))
                {
                    long generation = Interlocked.Increment(ref requestedGeneration);
                    StartCore(url, title, generation, null);
                }
                else
                {
                    desired = "Playing";
                    Method(controls, "play");
                    lastPlayRequest = DateTime.UtcNow;
                }
                Poll();
            });
        }

        public void Stop()
        {
            if (Volatile.Read(ref disposed) != 0) return;
            long stoppedGeneration = Interlocked.Increment(ref requestedGeneration);
            Queue(delegate { if (activeGeneration <= stoppedGeneration) StopCore(); });
        }

        public void Seek(double seconds)
        {
            SeekForGeneration(seconds, Interlocked.Read(ref requestedGeneration));
        }

        public void SeekForGeneration(double seconds, long expectedGeneration)
        {
            ThrowIfDisposed();
            if (Double.IsNaN(seconds) || Double.IsInfinity(seconds)) throw new ArgumentOutOfRangeException("seconds");
            Queue(delegate
            {
                if (activeGeneration != expectedGeneration || Interlocked.Read(ref requestedGeneration) != expectedGeneration) return;
                PlaybackSnapshot snapshot = Current;
                if (player == null || !snapshot.DurationSeconds.HasValue || !snapshot.CanSeek)
                    throw new InvalidOperationException(I18n.T("This stream does not support seeking."));
                double target = Math.Max(0, Math.Min(snapshot.DurationSeconds.Value, seconds));
                Set(controls, "currentPosition", target);
                lastPosition = target;
                Poll();
            });
        }

        public void SetVolume(int value)
        {
            ThrowIfDisposed();
            int selected = Math.Max(0, Math.Min(100, value));
            lock (sync) volume = selected;
            Queue(delegate
            {
                if (settings != null) ApplyVolume();
                PlaybackSnapshot snapshot = Current;
                snapshot.Volume = ReadVolume();
                Publish(snapshot);
            });
        }

        internal void SetBufferingTargetMs(int milliseconds)
        {
            ThrowIfDisposed();
            Volatile.Write(ref bufferingTargetMs, milliseconds);
        }

        private void ApplyBufferingTarget()
        {
            // WMP accepts changes before a stream opens. Windows policy may keep its own value.
            int target = Volatile.Read(ref bufferingTargetMs);
            try
            {
                Set(network, "bufferingTime", target);
                target = Convert.ToInt32(Get(network, "bufferingTime"), CultureInfo.InvariantCulture);
            }
            catch { }
            openingTimeoutSeconds = Math.Max(45, (int)Math.Ceiling(target / 1000.0) + 15);
        }

        internal void SetBalance(int value)
        {
            ThrowIfDisposed();
            Volatile.Write(ref balance, value);
            Queue(delegate
            {
                if (settings != null) ApplyBalance();
            });
        }

        private void ApplyBalance()
        {
            try { Set(settings, "balance", Volatile.Read(ref balance)); } catch { }
        }

        private void Run()
        {
            try
            {
                context = new ApplicationContext();
                dispatcher = new Control();
                IntPtr handle = dispatcher.Handle; // An invisible dispatch window, never an external player UI.
                timer = new System.Windows.Forms.Timer { Interval = 150 };
                timer.Tick += delegate { try { Poll(); } catch (Exception error) { Fail(error); } };
                timer.Start();
                dispatcherReady.TrySetResult(dispatcher);
                Application.Run(context);
            }
            catch (Exception error)
            {
                dispatcherReady.TrySetException(error);
                if (pendingPlay != null) pendingPlay.TrySetException(error);
            }
            finally
            {
                if (timer != null) { timer.Stop(); timer.Dispose(); }
                ReleaseNative();
                if (dispatcher != null) dispatcher.Dispose();
                if (context != null) context.Dispose();
            }
        }

        private void EnsureNative()
        {
            if (player != null) return;
            Type type = Type.GetTypeFromProgID("WMPlayer.OCX", false);
            if (type == null) throw new InvalidOperationException(I18n.T("Online playback is unavailable. Enable Windows Media Player Legacy in Windows Optional Features, then restart the app."));
            try
            {
                player = Activator.CreateInstance(type);
                settings = Get(player, "settings");
                controls = Get(player, "controls");
                errors = Get(player, "error");
                network = Get(player, "network");
                Set(settings, "autoStart", false);
                Set(settings, "enableErrorDialogs", false);
                Set(settings, "invokeURLs", false);
                Set(player, "uiMode", "none");
                Method(settings, "setMode", "loop", false);
                nativePlayStateChanged = OnNativePlayStateChanged;
                ComEventsHelper.Combine(player, NativeEventsId, PlayStateChangedDispatchId, nativePlayStateChanged);
                nativeEventsAttached = true;
                ApplyVolume();
                ApplyBalance();
            }
            catch (Exception error)
            {
                ReleaseNative();
                throw new InvalidOperationException(I18n.T("Online playback is unavailable. Enable Windows Media Player Legacy in Windows Optional Features, then restart the app."), Unwrap(error));
            }
        }

        private void StartCore(string mediaUrl, string mediaTitle, long generation, TaskCompletionSource<bool> completion)
        {
            if (pendingPlay != null) pendingPlay.TrySetCanceled();
            pendingPlay = completion;
            EnsureNative();
            CloseNativeMedia();
            Method(errors, "clearErrorQueue");
            activeGeneration = generation;
            url = mediaUrl; title = mediaTitle; desired = "Playing"; played = false;
            activeCycle++;
            queuedEndCycle = -1;
            loopIteration = 0;
            lastPosition = 0;
            lastDuration = null;
            StartNativeMedia();
        }

        private void StartNativeMedia()
        {
            openingStarted = DateTime.UtcNow;
            lastPlayRequest = openingStarted;
            startupPlayAttempts = 1;
            played = false;
            ApplyBufferingTarget();
            ApplyVolume();
            Set(settings, "autoStart", false); // Set immediately before URL, as required by the WMP contract.
            Method(settings, "setMode", "loop", false);
            Publish(new PlaybackSnapshot { State = "Loading", Title = title, Url = url, DurationSeconds = lastDuration, Volume = ReadVolume() });
            Set(player, "URL", url);
            Method(controls, "play"); // Explicit user request only; construction/selection never plays.
            lastPlayRequest = DateTime.UtcNow;
        }

        private void CloseNativeMedia()
        {
            suppressNativeEvents++;
            try
            {
                if (controls != null) Method(controls, "stop");
                if (player != null) Method(player, "close");
            }
            finally { suppressNativeEvents--; }
        }

        private void OnNativePlayStateChanged(int nativeState)
        {
            if (Volatile.Read(ref disposed) != 0 || suppressNativeEvents != 0 || nativeState != 8 || !played || (desired != "Playing" && desired != "Paused")) return;
            if (!NativeStillAtEnd(true)) return;
            long generation = activeGeneration, cycle = activeCycle;
            if (generation != Interlocked.Read(ref requestedGeneration) || queuedEndCycle == cycle) return;
            queuedEndCycle = cycle;
            // Native COM notifications must return before stop/close changes the engine.
            Queue(delegate { CompleteNaturalEnd(generation, cycle, true); });
        }

        private bool ReadRepeatOne() { lock (sync) return repeatOne; }

        private bool NearKnownEnd()
        {
            return lastDuration.HasValue && lastPosition >= Math.Max(0, lastDuration.Value - 0.5);
        }

        private bool NativeStillAtEnd(bool observedNativeEnd)
        {
            if (player == null) return false;
            int state = Convert.ToInt32(Get(player, "playState"), CultureInfo.InvariantCulture);
            // WMP may already reset to Stopped/Ready before its explicit event
            // returns. Only the actual native Ended event permits that case
            // without a near-end position; a polling fallback must prove it.
            return state == 8 || ((state == 1 || state == 10) && (observedNativeEnd || NearKnownEnd()));
        }

        private void CompleteNaturalEnd(long generation, long cycle, bool observedNativeEnd)
        {
            if (generation != activeGeneration || cycle != activeCycle || generation != Interlocked.Read(ref requestedGeneration) || !played || (desired != "Playing" && desired != "Paused")) return;
            if (!NativeStillAtEnd(observedNativeEnd)) { queuedEndCycle = -1; return; }
            bool repeat = ReadRepeatOne() && desired == "Playing";
            desired = "Ended";
            if (pendingPlay != null) { pendingPlay.TrySetResult(true); pendingPlay = null; }
            CloseNativeMedia();
            if (generation != Interlocked.Read(ref requestedGeneration)) return;
            if (repeat && ReadRepeatOne())
            {
                loopIteration++;
                activeCycle++;
                queuedEndCycle = -1;
                lastPosition = 0;
                desired = "Playing";
                StartNativeMedia();
                return;
            }
            Publish(new PlaybackSnapshot { State = "Ended", PositionSeconds = lastDuration ?? lastPosition, DurationSeconds = lastDuration, Title = title, Url = url, Volume = ReadVolume() });
        }

        private void ApplyVolume()
        {
            int selected = ReadVolume();
            Set(settings, "volume", selected);
            Set(settings, "mute", selected == 0);
        }

        private int ReadVolume() { lock (sync) return volume; }

        private void Poll()
        {
            if (Volatile.Read(ref disposed) != 0 || player == null || String.IsNullOrEmpty(url) || desired == "Stopped" || desired == "Ended" || desired == "Failed") return;
            if (Convert.ToInt32(Get(errors, "errorCount"), CultureInfo.InvariantCulture) > 0)
            {
                object item = null;
                try
                {
                    item = Get(errors, "item", 0);
                    string message = Convert.ToString(Get(item, "errorDescription"), CultureInfo.InvariantCulture);
                    int code = Convert.ToInt32(Get(item, "errorCode"), CultureInfo.InvariantCulture);
                    // Unsupported media, invalid file format, and missing codec are
                    // distinguishable from an unavailable native engine or transport.
                    bool rejectsAudio = code == unchecked((int)0xC00D1199) || code == unchecked((int)0xC00D119A) || code == unchecked((int)0xC00D0BC2);
                    throw new AudioDecoderOpeningException(I18n.T("The audio preview could not be opened: {0}", message + " (0x" + code.ToString("X8", CultureInfo.InvariantCulture) + ")"), rejectsAudio);
                }
                finally { Release(item); }
            }
            int nativeState = Convert.ToInt32(Get(player, "playState"), CultureInfo.InvariantCulture);
            int openState = Convert.ToInt32(Get(player, "openState"), CultureInfo.InvariantCulture);
            double position = Math.Max(0, Convert.ToDouble(Get(controls, "currentPosition"), CultureInfo.InvariantCulture));
            double? duration = null;
            object media = null;
            try
            {
                media = Get(player, "currentMedia");
                if (media != null)
                {
                    double seconds = Convert.ToDouble(Get(media, "duration"), CultureInfo.InvariantCulture);
                    if (seconds > 0 && !Double.IsNaN(seconds) && !Double.IsInfinity(seconds)) duration = seconds;
                }
            }
            finally { Release(media); }
            if (duration.HasValue) lastDuration = duration;
            if (nativeState == 2 || nativeState == 3 || nativeState == 4 || nativeState == 5)
                lastPosition = position;
            string state;
            if (nativeState == 3 || nativeState == 4 || nativeState == 5)
            {
                if (desired == "Paused") { Method(controls, "pause"); return; }
                if (!played)
                {
                    long generation = activeGeneration;
                    WindowsAudioSessionBranding.ApplyToHost(() => Volatile.Read(ref disposed) == 0 &&
                        generation == Interlocked.Read(ref requestedGeneration));
                }
                state = "Playing"; played = true;
            }
            else if (nativeState == 2) state = "Paused";
            else if (nativeState == 8 || played && (nativeState == 1 || nativeState == 10) && NearKnownEnd())
            {
                if (!played) throw new AudioDecoderOpeningException(I18n.T("The audio preview ended before playback became ready."));
                CompleteNaturalEnd(activeGeneration, activeCycle, false);
                return;
            }
            else if (nativeState == 6 || nativeState == 7 || nativeState == 9 || nativeState == 11) state = played ? "Buffering" : "Loading";
            else state = played ? "Stopped" : "Loading";
            if (state == "Loading" && (DateTime.UtcNow - openingStarted).TotalSeconds > openingTimeoutSeconds)
                throw new TimeoutException(I18n.T("The audio preview did not become ready within {0} seconds.", openingTimeoutSeconds));
            // An initial play call can precede native media opening. Retry only
            // that startup, never a stream which has already been Playing.
            // Retrying native Stopped after a missed brief MediaEnded event was
            // the old implicit infinite-repeat path.
            if (!played && desired == "Playing" && openState == 13 && (nativeState == 1 || nativeState == 10) && startupPlayAttempts < 3 && (DateTime.UtcNow - lastPlayRequest).TotalMilliseconds > 750)
            {
                Method(controls, "play"); lastPlayRequest = DateTime.UtcNow; startupPlayAttempts++;
            }
            if (state == "Stopped" && played)
            {
                desired = "Stopped";
                CloseNativeMedia();
                Publish(new PlaybackSnapshot { State = "Stopped", PositionSeconds = position, DurationSeconds = lastDuration, Title = title, Url = url, Volume = ReadVolume() });
                return;
            }
            Publish(new PlaybackSnapshot { State = state, PositionSeconds = position, DurationSeconds = lastDuration, Title = title, Url = url, Volume = ReadVolume(), CanSeek = lastDuration.HasValue && (state == "Playing" || state == "Paused" || state == "Buffering") });
            if ((state == "Playing" || state == "Paused") && pendingPlay != null) { pendingPlay.TrySetResult(true); pendingPlay = null; }
        }

        private void StopCore()
        {
            desired = "Stopped";
            played = false;
            queuedEndCycle = -1;
            if (pendingPlay != null) { pendingPlay.TrySetCanceled(); pendingPlay = null; }
            CloseNativeMedia();
            lastPosition = 0;
            Publish(new PlaybackSnapshot { State = String.IsNullOrEmpty(url) ? "Idle" : "Stopped", PositionSeconds = 0, DurationSeconds = lastDuration, Title = title, Url = url, Volume = ReadVolume() });
        }

        private void Fail(Exception error)
        {
            error = Unwrap(error);
            desired = "Failed";
            try { CloseNativeMedia(); } catch { }
            if (pendingPlay != null) { pendingPlay.TrySetException(error); pendingPlay = null; }
            Publish(new PlaybackSnapshot { State = "Failed", PositionSeconds = lastPosition, DurationSeconds = lastDuration, Title = title, Url = url, Volume = ReadVolume(), Error = error.Message });
        }

        private async Task InvokeAsync(Action action)
        {
            ThrowIfDisposed();
            Control target = await dispatcherReady.Task.ConfigureAwait(false);
            ThrowIfDisposed();
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            target.BeginInvoke(new MethodInvoker(delegate
            {
                try { if (Volatile.Read(ref disposed) != 0) completion.TrySetException(new ObjectDisposedException("OnlinePlayer")); else { action(); completion.TrySetResult(true); } }
                catch (Exception error) { completion.TrySetException(Unwrap(error)); }
            }));
            await completion.Task.ConfigureAwait(false);
        }

        private async void Queue(Action action)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            Exception failure = null;
            try { await InvokeAsync(action).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
            if (failure != null && Volatile.Read(ref disposed) == 0)
            {
                try { await InvokeAsync(delegate { Fail(failure); }).ConfigureAwait(false); } catch { }
            }
        }

        private void Publish(PlaybackSnapshot snapshot)
        {
            snapshot.RepeatOne = ReadRepeatOne();
            snapshot.LoopIteration = loopIteration;
            snapshot.Generation = activeGeneration;
            snapshot.Sequence = ++sequence;
            if (network != null) { try { snapshot.BufferingTargetMs = Convert.ToInt32(Get(network, "bufferingTime"), CultureInfo.InvariantCulture); } catch { } }
            lock (sync) current = Copy(snapshot);
            var handler = Changed;
            if (handler == null || Volatile.Read(ref disposed) != 0) return;
            foreach (Action<PlaybackSnapshot> subscriber in handler.GetInvocationList())
                try { subscriber(Copy(snapshot)); } catch { }
        }

        private static PlaybackSnapshot Copy(PlaybackSnapshot value)
        {
            return new PlaybackSnapshot { State = value.State, PositionSeconds = value.PositionSeconds, DurationSeconds = value.DurationSeconds, Title = value.Title, Error = value.Error, Url = value.Url, Volume = value.Volume, CanSeek = value.CanSeek, BufferingTargetMs = value.BufferingTargetMs, RepeatOne = value.RepeatOne, LoopIteration = value.LoopIteration, Generation = value.Generation, Sequence = value.Sequence };
        }

        private static object Get(object value, string name, params object[] arguments) { return value.GetType().InvokeMember(name, BindingFlags.GetProperty, null, value, arguments, CultureInfo.InvariantCulture); }
        private static void Set(object value, string name, object argument) { value.GetType().InvokeMember(name, BindingFlags.SetProperty, null, value, new[] { argument }, CultureInfo.InvariantCulture); }
        private static void Method(object value, string name, params object[] arguments) { value.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, value, arguments, CultureInfo.InvariantCulture); }
        private static Exception Unwrap(Exception error) { while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException; return error; }
        private static void Release(object value) { if (value != null && Marshal.IsComObject(value)) try { Marshal.FinalReleaseComObject(value); } catch { } }
        private void ThrowIfDisposed() { if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException("OnlinePlayer"); }

        private static void ValidateUrl(string value)
        {
            Uri parsed;
            if (!Uri.TryCreate(value, UriKind.Absolute, out parsed) || (parsed.Scheme != "http" && parsed.Scheme != "https") || !String.IsNullOrEmpty(parsed.UserInfo))
                throw new ArgumentException(I18n.T("Enter a valid public HTTP or HTTPS audio link without embedded credentials."), "mediaUrl");
        }

        private void ReleaseNative()
        {
            if (nativeEventsAttached && player != null && nativePlayStateChanged != null)
                try { ComEventsHelper.Remove(player, NativeEventsId, PlayStateChangedDispatchId, nativePlayStateChanged); } catch { }
            nativeEventsAttached = false;
            nativePlayStateChanged = null;
            try { if (controls != null) Method(controls, "stop"); } catch { }
            try { if (player != null) Method(player, "close"); } catch { }
            Release(network); Release(errors); Release(controls); Release(settings); Release(player);
            network = errors = controls = settings = player = null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Interlocked.Increment(ref requestedGeneration);
            var complete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action close = delegate
            {
                try
                {
                    if (timer != null) timer.Stop();
                    if (pendingPlay != null) { pendingPlay.TrySetCanceled(); pendingPlay = null; }
                    ReleaseNative();
                    if (context != null) context.ExitThread();
                }
                finally { complete.TrySetResult(true); }
            };
            try
            {
                if (Thread.CurrentThread == thread) close();
                else if (dispatcherReady.Task.Wait(2000) && dispatcherReady.Task.Status == TaskStatus.RanToCompletion)
                {
                    dispatcherReady.Task.Result.BeginInvoke(new MethodInvoker(delegate { close(); }));
                    complete.Task.Wait(3000);
                }
            }
            catch { }
        }
    }
}
