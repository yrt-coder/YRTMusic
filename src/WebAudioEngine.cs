// YRT-GPT. Original M4A playback using the packaged fixed WebView2 runtime.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace YrtMusic
{
    /// <summary>
    /// A hidden HWND and an InPrivate native controller own a local HTMLAudioElement.
    /// Media time, duration, end, seekability and loop count come from that element.
    /// Construction opens no media. Changed is raised on the engine's private STA.
    /// </summary>
    public sealed class WebAudioEngine : IPlaybackEngine
    {
        private readonly object sync = new object();
        private readonly string profileRoot;
        private readonly Thread thread;
        private readonly TaskCompletionSource<Control> ready = new TaskCompletionSource<Control>(TaskCreationOptions.RunContinuationsAsynchronously);
        private Control dispatcher;
        private Form owner;
        private ApplicationContext context;
        private System.Windows.Forms.Timer timer;
        private Worker worker;
        private int disposed, volume = 35;
        private bool repeatOne, polling, played;
        private long requestedGeneration, activeGeneration, sequence;
        private string url = "", title = "", nonce = "", desired = "Stopped";
        private double lastPosition;
        private double? lastDuration;
        private int loopIteration;
        private DateTime openingDeadline;
        private TaskCompletionSource<bool> pendingPlay;
        private PlaybackSnapshot current = new PlaybackSnapshot { State = "Idle", Title = "", Url = "", Volume = 35 };
        public event Action<PlaybackSnapshot> Changed;

        public WebAudioEngine(string privateProfileRoot)
        {
            if (String.IsNullOrWhiteSpace(privateProfileRoot)) throw new ArgumentException("A private audio profile root is required.", "privateProfileRoot");
            profileRoot = Path.GetFullPath(privateProfileRoot);
            thread = new Thread(Run) { IsBackground = true, Name = "YRT Music private web audio" };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
        }
        public PlaybackSnapshot Current { get { lock (sync) return Copy(current); } }

        internal Task PrepareAsync()
        {
            return InvokeAsync(delegate
            {
                if (worker == null) worker = new Worker(owner, profileRoot);
                return worker.InitializeAsync();
            });
        }

        public async Task PlayAsync(string mediaUrl, string mediaTitle, CancellationToken token)
        {
            Uri source = ValidateLocalSource(mediaUrl); ThrowIfDisposed(); token.ThrowIfCancellationRequested();
            long generation = Interlocked.Increment(ref requestedGeneration);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(delegate
            {
                Queue(async delegate { if (activeGeneration == generation) await StopCoreAsync(); completion.TrySetCanceled(); });
            }))
            {
                await InvokeAsync(async delegate
                {
                    if (token.IsCancellationRequested || generation != Interlocked.Read(ref requestedGeneration)) { completion.TrySetCanceled(); return; }
                    Exception failure = null;
                    try { await StartCoreAsync(source, mediaTitle ?? "", generation, completion); }
                    catch (Exception error) { failure = error; }
                    if (failure != null) { if (generation == activeGeneration) await FailAsync(failure); completion.TrySetException(Unwrap(failure)); }
                }).ConfigureAwait(false);
                await completion.Task.ConfigureAwait(false); token.ThrowIfCancellationRequested();
            }
        }
        public void Pause()
        {
            ThrowIfDisposed(); Queue(async delegate
            {
                if (worker == null || !IsActive()) return;
                desired = "Paused"; await worker.CommandAsync(nonce, "s.a.pause();"); await PollAsync();
            });
        }
        public void Resume()
        {
            ThrowIfDisposed(); Queue(async delegate
            {
                if (worker == null || !IsActive()) return;
                desired = "Playing"; await worker.CommandAsync(nonce, "s.a.play().catch(e=>s.playError=String(e.message||e));"); await PollAsync();
            });
        }
        public void Stop()
        {
            if (Volatile.Read(ref disposed) != 0) return;
            long generation = Interlocked.Increment(ref requestedGeneration);
            Queue(async delegate { if (activeGeneration <= generation) await StopCoreAsync(); });
        }
        public void Seek(double seconds) { SeekForGeneration(seconds, Interlocked.Read(ref requestedGeneration)); }
        public void SeekForGeneration(double seconds, long expectedGeneration)
        {
            ThrowIfDisposed(); if (Double.IsNaN(seconds) || Double.IsInfinity(seconds)) throw new ArgumentOutOfRangeException("seconds");
            Queue(async delegate
            {
                if (expectedGeneration != activeGeneration || expectedGeneration != Interlocked.Read(ref requestedGeneration)) return;
                PlaybackSnapshot value = Current;
                if (!IsActive() || !value.CanSeek || !value.DurationSeconds.HasValue) throw new InvalidOperationException(I18n.T("This stream does not support seeking."));
                double target = Math.Max(0, Math.Min(value.DurationSeconds.Value, seconds));
                await worker.CommandAsync(nonce, "s.a.currentTime=" + target.ToString("R", CultureInfo.InvariantCulture) + ";"); await PollAsync();
            });
        }
        public void SetVolume(int value)
        {
            ThrowIfDisposed(); int selected = Math.Max(0, Math.Min(100, value)); lock (sync) volume = selected;
            Queue(async delegate
            {
                if (worker != null && IsActive()) await worker.CommandAsync(nonce, "s.a.volume=" + (selected / 100.0).ToString("R", CultureInfo.InvariantCulture) + ";s.a.muted=" + (selected == 0 ? "true" : "false") + ";");
                Publish(Current);
            });
        }
        public void SetRepeatOne(bool enabled)
        {
            ThrowIfDisposed(); lock (sync) repeatOne = enabled;
            Queue(async delegate { if (worker != null && IsActive()) await worker.CommandAsync(nonce, "s.repeat=" + (enabled ? "true" : "false") + ";"); Publish(Current); });
        }
        private bool IsActive() { return !String.IsNullOrEmpty(nonce) && desired != "Stopped" && desired != "Ended" && desired != "Failed"; }

        private void Run()
        {
            try
            {
                context = new ApplicationContext(); owner = new Form { ShowInTaskbar = false, Size = new Size(640, 480) };
                IntPtr hiddenHandle = owner.Handle; dispatcher = new Control(); IntPtr dispatchHandle = dispatcher.Handle;
                timer = new System.Windows.Forms.Timer { Interval = 150 };
                timer.Tick += async delegate { Exception failure = null; try { await PollAsync(); } catch (Exception error) { failure = error; } if (failure != null && Volatile.Read(ref disposed) == 0) await FailAsync(failure); };
                timer.Start(); ready.TrySetResult(dispatcher); Application.Run(context);
            }
            catch (Exception error) { ready.TrySetException(error); if (pendingPlay != null) pendingPlay.TrySetException(error); }
            finally
            {
                if (timer != null) { timer.Stop(); timer.Dispose(); }
                if (worker != null) worker.Close(); if (owner != null) owner.Dispose();
                if (dispatcher != null) dispatcher.Dispose(); if (context != null) context.Dispose();
            }
        }
        private async Task StartCoreAsync(Uri source, string sourceTitle, long generation, TaskCompletionSource<bool> completion)
        {
            if (pendingPlay != null) pendingPlay.TrySetCanceled(); pendingPlay = completion;
            activeGeneration = generation; url = source.AbsoluteUri; title = sourceTitle; desired = "Playing";
            string sourceNonce = Guid.NewGuid().ToString("N"); nonce = sourceNonce; played = false; lastPosition = 0; lastDuration = null; loopIteration = 0;
            openingDeadline = DateTime.UtcNow.AddSeconds(30);
            Publish(new PlaybackSnapshot { State = "Opening", Url = url, Title = title });
            if (worker == null) worker = new Worker(owner, profileRoot);
            await worker.InitializeAsync();
            if (Volatile.Read(ref disposed) != 0 || generation != Interlocked.Read(ref requestedGeneration)) { completion.TrySetCanceled(); return; }
            await worker.StartAsync(source, sourceNonce, ReadVolume(), ReadRepeat(), delegate { return Volatile.Read(ref disposed) == 0 && generation == activeGeneration && generation == Interlocked.Read(ref requestedGeneration) && sourceNonce == nonce; });
        }
        private async Task PollAsync()
        {
            if (polling || worker == null || !IsActive() || Volatile.Read(ref disposed) != 0) return;
            polling = true; long generation = activeGeneration; string sourceNonce = nonce;
            try
            {
                Dictionary<string, object> observed = await worker.SnapshotAsync(sourceNonce);
                if (Volatile.Read(ref disposed) != 0 || generation != activeGeneration || generation != Interlocked.Read(ref requestedGeneration) || sourceNonce != nonce) return;
                if (observed == null || !Flag(observed, "available"))
                {
                    if (DateTime.UtcNow > openingDeadline) await FailAsync(new TimeoutException(I18n.T("The audio stream did not become ready. Try again.")));
                    return;
                }
                string error = Text(observed, "error");
                if (!String.IsNullOrEmpty(error))
                {
                    double code = Number(observed, "errorCode");
                    await FailAsync(new AudioDecoderOpeningException(I18n.T("The audio stream could not be played: {0}", error), code == 3 || code == 4));
                    return;
                }
                lastPosition = Number(observed, "position"); double duration = Number(observed, "duration"); lastDuration = duration > 0 ? (double?)duration : null;
                loopIteration = Convert.ToInt32(observed["loops"], CultureInfo.InvariantCulture);
                if (Flag(observed, "ended") && !ReadRepeat())
                {
                    desired = "Ended"; await worker.StopAsync();
                    if (generation == activeGeneration && sourceNonce == nonce) Publish(new PlaybackSnapshot { State = "Ended", PositionSeconds = lastPosition, DurationSeconds = lastDuration, Url = url, Title = title });
                    return;
                }
                bool nativePlaying = !Flag(observed, "paused") && Number(observed, "ready") >= 3;
                string state = Flag(observed, "paused") ? (desired == "Paused" ? "Paused" : (played ? "Paused" : "Opening")) : nativePlaying ? "Playing" : (played ? "Buffering" : "Opening");
                if (nativePlaying)
                {
                    if (!played)
                        WindowsAudioSessionBranding.ApplyDuringPlayback(() => GetOwnedAudioProcessIdsAsync(generation),
                            () => IsCurrentAudioRequest(generation));
                    played = true; if (pendingPlay != null) { pendingPlay.TrySetResult(true); pendingPlay = null; }
                }
                else if (!played && DateTime.UtcNow > openingDeadline) { await FailAsync(new TimeoutException(I18n.T("The audio stream did not become ready. Try again."))); return; }
                Publish(new PlaybackSnapshot { State = state, PositionSeconds = lastPosition, DurationSeconds = lastDuration, Url = url, Title = title, CanSeek = Flag(observed, "seekable") && lastDuration.HasValue });
            }
            finally { polling = false; }
        }
        private bool IsCurrentAudioRequest(long generation)
        {
            return Volatile.Read(ref disposed) == 0 && generation == Interlocked.Read(ref requestedGeneration);
        }

        private async Task<uint[]> GetOwnedAudioProcessIdsAsync(long generation)
        {
            uint[] processes = new uint[0];
            await InvokeAsync(delegate
            {
                if (IsCurrentAudioRequest(generation) && worker != null)
                    processes = worker.GetProcessIds();
                return Task.FromResult(true);
            }).ConfigureAwait(false);
            return processes;
        }

        private async Task StopCoreAsync()
        {
            long stoppedGeneration = activeGeneration, stoppedRequest = Interlocked.Read(ref requestedGeneration);
            desired = "Stopped"; nonce = ""; played = false;
            TaskCompletionSource<bool> canceled = pendingPlay; pendingPlay = null;
            if (worker != null) await worker.StopAsync();
            if (stoppedGeneration == activeGeneration && stoppedRequest == Interlocked.Read(ref requestedGeneration))
            {
                lastPosition = 0;
                Publish(new PlaybackSnapshot { State = String.IsNullOrEmpty(url) ? "Idle" : "Stopped", PositionSeconds = 0, DurationSeconds = lastDuration, Url = url, Title = title });
            }
            if (canceled != null) canceled.TrySetCanceled();
        }
        private async Task FailAsync(Exception error)
        {
            long failedGeneration = activeGeneration;
            error = Unwrap(error); desired = "Failed"; nonce = "";
            TaskCompletionSource<bool> failed = pendingPlay; pendingPlay = null;
            try { if (worker != null) await worker.StopAsync(); } catch { }
            if (failedGeneration == activeGeneration && failedGeneration == Interlocked.Read(ref requestedGeneration))
                Publish(new PlaybackSnapshot { State = "Failed", PositionSeconds = lastPosition, DurationSeconds = lastDuration, Url = url, Title = title, Error = error.Message });
            if (failed != null) failed.TrySetException(error);
        }
        private async Task InvokeAsync(Func<Task> action)
        {
            ThrowIfDisposed(); Control target = await ready.Task.ConfigureAwait(false); ThrowIfDisposed();
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            target.BeginInvoke(new MethodInvoker(async delegate
            {
                try { if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException("WebAudioEngine"); await action(); completion.TrySetResult(true); }
                catch (Exception error) { completion.TrySetException(Unwrap(error)); }
            }));
            await completion.Task.ConfigureAwait(false);
        }
        private async void Queue(Func<Task> action)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            Exception failure = null;
            try { await InvokeAsync(action).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
            if (failure != null && Volatile.Read(ref disposed) == 0) try { await InvokeAsync(delegate { return FailAsync(failure); }).ConfigureAwait(false); } catch { }
        }
        private void Publish(PlaybackSnapshot snapshot)
        {
            snapshot.Volume = ReadVolume(); snapshot.RepeatOne = ReadRepeat(); snapshot.LoopIteration = loopIteration; snapshot.Generation = activeGeneration; snapshot.Sequence = ++sequence;
            lock (sync) current = Copy(snapshot); var listeners = Changed;
            if (listeners == null || Volatile.Read(ref disposed) != 0) return;
            foreach (Action<PlaybackSnapshot> listener in listeners.GetInvocationList()) try { listener(Copy(snapshot)); } catch { }
        }
        private int ReadVolume() { lock (sync) return volume; }
        private bool ReadRepeat() { lock (sync) return repeatOne; }
        private static PlaybackSnapshot Copy(PlaybackSnapshot x)
        { return new PlaybackSnapshot { State = x.State, PositionSeconds = x.PositionSeconds, DurationSeconds = x.DurationSeconds, Title = x.Title, Url = x.Url, Error = x.Error, Volume = x.Volume, CanSeek = x.CanSeek, BufferingTargetMs = x.BufferingTargetMs, RepeatOne = x.RepeatOne, LoopIteration = x.LoopIteration, Generation = x.Generation, Sequence = x.Sequence }; }
        private static Exception Unwrap(Exception error) { while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException; return error; }
        private void ThrowIfDisposed() { if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException("WebAudioEngine"); }
        private static Uri ValidateLocalSource(string value)
        {
            Uri uri; IPAddress address;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "http" || !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Fragment) || !IPAddress.TryParse(uri.Host.Trim('[', ']'), out address) || !IPAddress.IsLoopback(address))
                throw new ArgumentException("Web audio requires an application-owned loopback HTTP media ticket.", "mediaUrl");
            return uri;
        }
        private static bool Flag(Dictionary<string, object> value, string key) { object x; return value.TryGetValue(key, out x) && x is bool && (bool)x; }
        private static string Text(Dictionary<string, object> value, string key) { object x; return value.TryGetValue(key, out x) && x != null ? Convert.ToString(x, CultureInfo.InvariantCulture) : ""; }
        private static double Number(Dictionary<string, object> value, string key) { object x; return value.TryGetValue(key, out x) && x != null ? Convert.ToDouble(x, CultureInfo.InvariantCulture) : 0; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Interlocked.Increment(ref requestedGeneration); var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action close = async delegate
            {
                try
                {
                    if (timer != null) timer.Stop(); if (pendingPlay != null) pendingPlay.TrySetCanceled();
                    if (worker != null) { try { await worker.Initialization; } catch { } worker.Close(); }
                }
                finally { done.TrySetResult(true); if (context != null) context.ExitThread(); }
            };
            if (Thread.CurrentThread == thread) close();
            else
            {
                try { Control target = ready.Task.GetAwaiter().GetResult(); target.BeginInvoke(close); done.Task.Wait(5000); thread.Join(1000); } catch { }
            }
        }

        private sealed class Worker
        {
            private readonly Form owner;
            private readonly string profileRoot;
            private CoreWebView2Environment environment;
            private CoreWebView2Controller controller;
            private CoreWebView2 core;
            private Task initialization;
            private string documentUrl = "", mediaUrl = "", html = "", expectedNonce = "";
            private bool closed;
            private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
            internal Worker(Form owner, string profileRoot) { this.owner = owner; this.profileRoot = profileRoot; }
            internal Task Initialization { get { return initialization ?? Task.FromResult(true); } }
            internal Task InitializeAsync() { return initialization ?? (initialization = InitializeCoreAsync()); }

            internal uint[] GetProcessIds()
            {
                var result = new List<uint>();
                if (core != null && !closed)
                {
                    result.Add(core.BrowserProcessId);
                    // This environment has a verified, unique user-data folder for the audio controller.
                    foreach (var process in environment.GetProcessInfos())
                        result.Add((uint)process.ProcessId);
                }
                return result.ToArray();
            }

            private async Task InitializeCoreAsync()
            {
                string component = Path.Combine(Path.GetDirectoryName(typeof(WebAudioEngine).Assembly.Location), "Components", "Browser");
                string runtime = Path.Combine(component, "Runtime", ArchitectureConfig.WebViewRuntimeDirectory);
                if (!File.Exists(Path.Combine(runtime, "msedgewebview2.exe"))) throw new FileNotFoundException(I18n.T("The bundled browser component is missing or incomplete. Reinstall the full YRT Music package."));
                foreach (string variable in new[] { "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER", "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER", "WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER" })
                    if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable))) throw new InvalidOperationException(I18n.T("External WebView2 overrides must be removed before private audio playback."));
                string profile = Path.Combine(profileRoot, Guid.NewGuid().ToString("N"));
                if (Directory.Exists(profile)) throw new IOException("The private audio profile already exists.");
                // Preparation after a Play request creates an empty controller. The
                // media ticket is assigned only after the source has been resolved.
                var options = WebMediaAcceleration.CreateOptions("--disable-background-networking --disable-component-update --disable-sync --autoplay-policy=no-user-gesture-required");
                environment = await CoreWebView2Environment.CreateAsync(runtime, profile, options);
                if (!String.Equals(Path.GetFullPath(environment.UserDataFolder), profile, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The private audio profile was overridden by an external policy.");
                var privateOptions = environment.CreateCoreWebView2ControllerOptions(); privateOptions.IsInPrivateModeEnabled = true;
                controller = await environment.CreateCoreWebView2ControllerAsync(owner.Handle, privateOptions);
                if (closed) { controller.Close(); return; }
                controller.Bounds = new Rectangle(0, 0, 640, 480); controller.IsVisible = true;
                core = controller.CoreWebView2;
                if (!core.Profile.IsInPrivateModeEnabled || !environment.BrowserVersionString.StartsWith("156.0.4314.58", StringComparison.Ordinal)) throw new InvalidOperationException("The private fixed audio runtime could not be verified.");
                using (var browser = Process.GetProcessById((int)core.BrowserProcessId))
                    if (!String.Equals(Path.GetFullPath(browser.MainModule.FileName), Path.Combine(runtime, "msedgewebview2.exe"), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Installed WebView2 runtime fallback is not allowed.");
                core.Settings.AreHostObjectsAllowed = false; core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.AreDefaultScriptDialogsEnabled = false; core.Settings.AreDevToolsEnabled = false;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += OnResource;
                core.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e) { if (e.Uri != documentUrl && e.Uri != "about:blank") e.Cancel = true; };
                core.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
                core.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) { e.Cancel = true; e.Handled = true; };
            }
            private void OnResource(object sender, CoreWebView2WebResourceRequestedEventArgs e)
            {
                if (e.Request.Uri == documentUrl)
                    e.Response = environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html), false), 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
                else if (e.Request.Uri != mediaUrl)
                    e.Response = environment.CreateWebResourceResponse(new MemoryStream(new byte[0], false), 404, "Not Found", "Cache-Control: no-store");
            }
            internal async Task StartAsync(Uri source, string nonce, int volume, bool repeat, Func<bool> stillCurrent)
            {
                await StopAsync(); if (!stillCurrent() || closed) return; expectedNonce = nonce; mediaUrl = source.AbsoluteUri;
                var page = new UriBuilder(source) { Path = "/.yrt-audio-" + nonce + ".html", Query = "", Fragment = "" }; documentUrl = page.Uri.AbsoluteUri;
                string config = json.Serialize(new { nonce = nonce, url = mediaUrl, volume = volume / 100.0, muted = volume == 0, repeat = repeat });
                html = "<!doctype html><meta charset=utf-8><title>YRT Music audio</title><body><script>" +
                    "(()=>{const c=" + config + ";const a=document.createElement('audio');const s=window.__yrtAudio={nonce:c.nonce,a:a,repeat:c.repeat,loops:0,restarting:false,playError:null};a.preload='auto';a.volume=c.volume;a.muted=c.muted;a.loop=false;" +
                    "a.addEventListener('playing',()=>{if(s.restarting){s.loops++;s.restarting=false;}});a.addEventListener('ended',()=>{if(s.repeat){s.restarting=true;a.currentTime=0;a.play().catch(e=>s.playError=String(e.message||e));}});a.src=c.url;document.body.appendChild(a);a.play().catch(e=>s.playError=String(e.message||e));})();</script>";
                core.Navigate(documentUrl);
            }
            internal async Task CommandAsync(string nonce, string statement)
            {
                if (core == null || closed || nonce != expectedNonce) return;
                await core.ExecuteScriptAsync("(()=>{const s=window.__yrtAudio;if(!s||s.nonce!==" + json.Serialize(nonce) + ")return false;" + statement + "return true;})()");
            }
            internal async Task<Dictionary<string, object>> SnapshotAsync(string nonce)
            {
                if (core == null || closed || nonce != expectedNonce) return null;
                string script = "(()=>{const s=window.__yrtAudio;if(!s||s.nonce!==" + json.Serialize(nonce) + ")return {available:false};const a=s.a;return {available:true,position:a.currentTime,duration:Number.isFinite(a.duration)?a.duration:null,paused:a.paused,ended:a.ended,ready:a.readyState,seekable:a.seekable.length>0,error:s.playError||(a.error?String(a.error.code)+': '+a.error.message:''),errorCode:a.error?a.error.code:0,loops:s.loops};})()";
                return json.Deserialize<Dictionary<string, object>>(await core.ExecuteScriptAsync(script));
            }
            internal async Task StopAsync()
            {
                string stoppedNonce = expectedNonce;
                expectedNonce = "";
                if (core == null || closed) return;
                if (!String.IsNullOrEmpty(stoppedNonce))
                    await core.ExecuteScriptAsync("(()=>{const s=window.__yrtAudio;if(s&&s.nonce===" + json.Serialize(stoppedNonce) + "){s.repeat=false;s.a.pause();s.a.removeAttribute('src');s.a.load();}return true;})()");
                if (closed || !String.IsNullOrEmpty(expectedNonce)) return;
                core.Navigate("about:blank"); documentUrl = ""; mediaUrl = ""; html = "";
            }
            internal void Close()
            {
                if (closed) return; closed = true;
                if (controller != null) { controller.Close(); controller = null; } core = null;
            }
        }
    }
}
