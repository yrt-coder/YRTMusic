// YRT-GPT. Common controls preserve one generation/sequence across media engines.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal sealed class AudioDecoderOpeningException : IOException
    {
        internal AudioDecoderOpeningException(string message, bool rejectsAudio = false) : base(message)
        { RejectsAudio = rejectsAudio; }

        internal bool RejectsAudio { get; private set; }
    }

    public interface IPlaybackEngine : IDisposable
    {
        event Action<PlaybackSnapshot> Changed;
        PlaybackSnapshot Current { get; }
        Task PlayAsync(string url, string title, CancellationToken token);
        void Pause(); void Resume(); void Stop(); void Seek(double seconds);
        void SeekForGeneration(double seconds, long expectedGeneration);
        void SetVolume(int value); void SetRepeatOne(bool enabled);
    }

    public sealed class OnlinePlayer : IDisposable
    {
        public const int DefaultNativeBufferingTargetMs = 1000;
        public const int MaximumNativeBufferingTargetMs = 60000;
        private readonly object gate = new object();
        private readonly string dataDirectory;
        private IPlaybackEngine engine;
        private Task<WebAudioEngine> preparedBrowserAudio;
        private PlaybackSnapshot current = new PlaybackSnapshot { State = "Idle", Title = "", Url = "", Volume = 35 };
        private long generation, sequence;
        private int volume = 35;
        private int nativeBufferingTargetMs = DefaultNativeBufferingTargetMs;
        private int nativeBalance;
        private bool repeatOne, disposed, sourceForceBrowser;
        private string sourceUrl, sourceTitle;
        public event Action<PlaybackSnapshot> Changed;

        public OnlinePlayer() : this(Path.Combine(Path.GetTempPath(), "YRTMusic-Audio-" + Guid.NewGuid().ToString("N"))) { }
        public OnlinePlayer(string dataDir) { dataDirectory = Path.GetFullPath(dataDir); }
        public PlaybackSnapshot Current { get { lock (gate) return Copy(current); } }

        internal void PrepareBrowserAudio()
        {
            lock (gate)
            {
                if (disposed || preparedBrowserAudio != null) return;
                preparedBrowserAudio = Task.Run(async delegate
                {
                    WebAudioEngine candidate = null;
                    try
                    {
                        WebAudioDependencies.Initialize();
                        candidate = new WebAudioEngine(Path.Combine(dataDirectory, "audio-profile"));
                        await candidate.PrepareAsync().ConfigureAwait(false);
                        return candidate;
                    }
                    catch
                    {
                        if (candidate != null) candidate.Dispose();
                        return null;
                    }
                });
            }
        }

        internal async void DiscardPreparedBrowserAudio()
        {
            Task<WebAudioEngine> pending;
            lock (gate) { pending = preparedBrowserAudio; preparedBrowserAudio = null; }
            if (pending == null) return;
            WebAudioEngine unused = await pending.ConfigureAwait(false);
            if (unused != null) await Task.Run((Action)unused.Dispose).ConfigureAwait(false);
        }

        public Task PlayAsync(string url, string title, CancellationToken token) { return PlayCoreAsync(url, title, false, token); }
        public Task PlayBrowserAsync(string url, string title, CancellationToken token) { return PlayCoreAsync(url, title, true, token); }
        private async Task PlayCoreAsync(string url, string title, bool forceBrowser, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            IPlaybackEngine previous, selected; long epoch;
            lock (gate)
            {
                Check(); epoch = ++generation; previous = engine; engine = null;
                sourceUrl = url; sourceTitle = title ?? ""; sourceForceBrowser = forceBrowser;
            }
            if (previous != null) previous.Dispose();
            try
            {
                Uri parsed;
                if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) || (parsed.Scheme != "http" && parsed.Scheme != "https")) throw new ArgumentException("A valid HTTP audio address is required.");
                bool mp4 = forceBrowser || parsed.AbsolutePath.EndsWith(".aac", StringComparison.OrdinalIgnoreCase) || parsed.AbsolutePath.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) || parsed.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || parsed.AbsolutePath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) || parsed.AbsolutePath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase);
#if YRT_ARM64
                mp4 = true;
#endif
                selected = null;
                if (mp4)
                {
                    Task<WebAudioEngine> pending;
                    lock (gate)
                    {
                        if (disposed || epoch != generation) throw new OperationCanceledException(token);
                        pending = preparedBrowserAudio;
                        preparedBrowserAudio = null;
                    }
                    if (pending != null) selected = await pending.ConfigureAwait(false);
                    if (selected == null)
                    {
                        token.ThrowIfCancellationRequested();
                        WebAudioDependencies.Initialize();
                        selected = new WebAudioEngine(Path.Combine(dataDirectory, "audio-profile"));
                    }
                }
                else selected = new NativeOnlinePlayer();
                bool accepted;
                lock (gate)
                {
                    accepted = !disposed && epoch == generation && !token.IsCancellationRequested;
                    if (accepted)
                    {
                        engine = selected;
                        var native = selected as NativeOnlinePlayer;
                        if (native != null)
                        {
                            native.SetBufferingTargetMs(nativeBufferingTargetMs);
                            native.SetBalance(nativeBalance);
                        }
                    }
                }
                if (!accepted)
                {
                    selected.Dispose();
                    throw new OperationCanceledException(token);
                }
                selected.Changed += snapshot => Publish(snapshot, epoch);
                selected.SetVolume(volume); selected.SetRepeatOne(repeatOne);
                await selected.PlayAsync(url, title, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { StopForGeneration(epoch); throw; }
            catch (Exception error)
            {
                Publish(new PlaybackSnapshot { State = "Failed", Title = title ?? "", Url = url, Error = error.Message, Volume = volume }, epoch);
                throw;
            }
        }
        public void Pause() { IPlaybackEngine selected; lock (gate) { Check(); selected = engine; } if (selected != null) selected.Pause(); }
        public void Resume()
        {
            IPlaybackEngine selected; PlaybackSnapshot observed;
            lock (gate) { Check(); selected = engine; observed = Copy(current); }
            if (observed.State == "Stopped" || observed.State == "Ended") RestartExplicitly();
            else if (selected != null) selected.Resume();
        }
        private async void RestartExplicitly()
        { try { string url, title; bool browser; lock (gate) { url = sourceUrl; title = sourceTitle; browser = sourceForceBrowser; } if (!String.IsNullOrEmpty(url)) await PlayCoreAsync(url, title, browser, CancellationToken.None).ConfigureAwait(false); } catch { } }
        public void Stop() { long epoch; lock (gate) epoch = generation; StopForGeneration(epoch); }
        private void StopForGeneration(long expected)
        {
            IPlaybackEngine selected; PlaybackSnapshot stopped; long epoch;
            lock (gate)
            {
                if (disposed || expected != generation) return;
                epoch = ++generation; selected = engine;
                stopped = Copy(current); stopped.State = "Stopped"; stopped.PositionSeconds = 0; stopped.CanSeek = false; stopped.Error = null;
            }
            if (selected != null) selected.Stop();
            Publish(stopped, epoch);
        }
        public void Seek(double seconds) { long expected; lock (gate) expected = generation; SeekForGeneration(seconds, expected); }
        public void SeekForGeneration(double seconds, long expected)
        {
            IPlaybackEngine selected;
            lock (gate) { Check(); if (generation != expected) return; selected = engine; }
            if (selected != null) selected.Seek(seconds);
        }
        public void SetVolume(int value)
        {
            IPlaybackEngine selected;
            lock (gate) { Check(); volume = Math.Max(0, Math.Min(100, value)); selected = engine; }
            if (selected != null) selected.SetVolume(volume);
            PublishPreferences();
        }
        public void SetNativeBufferingTargetMs(int milliseconds)
        {
            lock (gate)
            {
                Check();
                nativeBufferingTargetMs = Math.Max(0, Math.Min(MaximumNativeBufferingTargetMs, milliseconds));
                var native = engine as NativeOnlinePlayer;
                if (native != null) native.SetBufferingTargetMs(nativeBufferingTargetMs);
            }
        }
        public void SetNativeBalance(int balance)
        {
            lock (gate)
            {
                Check();
                nativeBalance = Math.Max(-100, Math.Min(100, balance));
                var native = engine as NativeOnlinePlayer;
                if (native != null) native.SetBalance(nativeBalance);
            }
        }
        public void SetRepeatOne(bool enabled)
        {
            IPlaybackEngine selected;
            lock (gate) { Check(); repeatOne = enabled; selected = engine; }
            if (selected != null) selected.SetRepeatOne(enabled);
            PublishPreferences();
        }
        private void PublishPreferences()
        {
            PlaybackSnapshot snapshot; Action<PlaybackSnapshot> listeners;
            lock (gate)
            {
                if (disposed) return;
                snapshot = Copy(current); snapshot.Volume = volume; snapshot.RepeatOne = repeatOne;
                snapshot.Generation = generation; snapshot.Sequence = ++sequence; current = snapshot; listeners = Changed;
            }
            if (listeners != null) foreach (Action<PlaybackSnapshot> listener in listeners.GetInvocationList()) try { listener(Copy(snapshot)); } catch { }
        }
        private void Publish(PlaybackSnapshot snapshot, long expected)
        {
            PlaybackSnapshot copy; Action<PlaybackSnapshot> listeners;
            lock (gate)
            {
                if (disposed || expected != generation) return;
                copy = Copy(snapshot); copy.Generation = expected; copy.Sequence = ++sequence;
                copy.Volume = volume; copy.RepeatOne = repeatOne; current = copy;
                listeners = Changed;
            }
            if (listeners != null) foreach (Action<PlaybackSnapshot> listener in listeners.GetInvocationList()) try { listener(Copy(copy)); } catch { }
        }
        private static PlaybackSnapshot Copy(PlaybackSnapshot value)
        {
            return new PlaybackSnapshot { State = value.State, Title = value.Title, Url = value.Url, Error = value.Error,
                PositionSeconds = value.PositionSeconds, DurationSeconds = value.DurationSeconds, CanSeek = value.CanSeek,
                Volume = value.Volume, BufferingTargetMs = value.BufferingTargetMs, RepeatOne = value.RepeatOne,
                LoopIteration = value.LoopIteration, Generation = value.Generation, Sequence = value.Sequence };
        }
        private void Check() { if (disposed) throw new ObjectDisposedException("OnlinePlayer"); }
        public void Dispose()
        {
            IPlaybackEngine selected;
            lock (gate) { if (disposed) return; disposed = true; generation++; selected = engine; engine = null; }
            DiscardPreparedBrowserAudio();
            if (selected != null) selected.Dispose();
        }
    }
}
