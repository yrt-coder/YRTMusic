// YRT-GPT. One incoming audio stream can feed the player and cache together.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private CachePlaybackServer youtubeStreamingServer;
        private ProgressivePlaybackOwner progressivePlaybackOwner;
        private static bool IsBrowserAudioMime(string mime)
        {
#if YRT_ARM64
            // ARM64 uses the bundled audio engine for every supported audio type.
            return true;
#else
            return mime == "audio/aac" || mime == "audio/aacp" || mime == "audio/mp4" || mime == "audio/x-m4a" || mime == "audio/ogg" || mime == "audio/flac" || mime == "audio/x-flac";
#endif
        }
        private void ReleaseProgressiveOwner() { ProgressivePlaybackOwner owner = progressivePlaybackOwner; progressivePlaybackOwner = null; if (owner != null) owner.Dispose(); }

        private AudioResponse OpenCachedYouTubeAudio(AudioCacheRuntime runtime, MusicItem item)
        {
            if (audioCacheDisposed || runtime == null || !AudioSources.IsYouTube(item)) return null;
            AudioCacheReadLease lease;
            if (!runtime.Store.TryAcquire(AudioSources.Identity(item), out lease)) return null;
            try { return new AudioResponse(lease, default(CancellationTokenRegistration), lease.OpenRead(), lease.Entry.MimeType, lease.Entry.Length); }
            catch { lease.Dispose(); throw; }
        }

        private sealed class ProgressivePlaybackOwner : IDisposable
        {
            private readonly object gate = new object();
            internal ProgressiveAudioSession Session;
            internal CancellationTokenSource Lifetime;
            internal CachePrefetchCoordinator.PlaybackReservation Reservation;
            internal bool OwnsSession;
            internal AudioCacheIdentity Identity;
            internal string Title, Artist, MimeType;
            private AudioCacheReadLease pin;
            private bool disposed;
            internal void Pin(AudioCacheReadLease selected) { lock (gate) { if (disposed) selected.Dispose(); else pin = selected; } }
            public void Dispose()
            {
                CancellationTokenSource lifetime; ProgressiveAudioSession session; AudioCacheReadLease selectedPin;
                lock (gate)
                {
                    if (disposed) return; disposed = true;
                    lifetime = Lifetime; session = Session; selectedPin = pin; pin = null;
                }
                // Cancellation can run stream callbacks. Never hold the pin lock while invoking them.
                if (lifetime != null) lifetime.Cancel();
                if (session != null && OwnsSession) session.Dispose();
                if (lifetime != null) lifetime.Dispose();
                if (selectedPin != null) selectedPin.Dispose();
                if (Reservation != null) Reservation.Dispose();
            }
        }

        private async Task PlayProgressiveSourceAsync(MusicItem item, PreviewResolution source,
            ProgressiveAudioSession shared, AudioCacheRuntime runtime,
            CachePrefetchCoordinator.PlaybackReservation reservation, long request, CancellationToken token)
        {
            var owner = new ProgressivePlaybackOwner { Lifetime = CancellationTokenSource.CreateLinkedTokenSource(audioCacheLifetime.Token, token),
                Identity = AudioSources.Identity(item), Title = item.Title, Artist = item.Artist,
                Reservation = reservation, Session = shared, OwnsSession = shared == null };
            CachePlaybackTicket ticket = null;
            AudioResponse response = null;
            try
            {
                if (shared == null)
                {
                    response = playbackAudioFixtureTransport == null
                        ? await AudioSources.OpenResolvedAsync(source, owner.Lifetime.Token)
                        : await playbackAudioFixtureTransport(source, owner.Lifetime.Token);
                    owner.Session = ProgressiveAudioSession.ForPlayback(response, owner.Lifetime.Token);
                    response = null;
                }
                token.ThrowIfCancellationRequested();
                if (request != Interlocked.Read(ref cachedPlaybackRequest) || closing)
                    throw new OperationCanceledException(token);
                owner.MimeType = owner.Session.MimeType;
                if (runtime == null && youtubeStreamingServer == null) youtubeStreamingServer = new CachePlaybackServer();
                CachePlaybackServer server = runtime == null ? youtubeStreamingServer : runtime.Server;
                bool knownLength = owner.Session.ExpectedLength.HasValue;
                bool useBrowser = !knownLength || IsBrowserAudioMime(owner.MimeType) || !AudioSources.IsGequhai(item);
                if (knownLength)
                {
                    ticket = useBrowser
                        ? server.RegisterForBrowser(owner.Session.OpenRead, owner.Session.Length, owner.MimeType, owner.Dispose)
                        : server.Register(owner.Session.OpenRead, owner.Session.Length, owner.MimeType, owner.Dispose);
                }
                else ticket = server.RegisterForwardOnlyForBrowser(owner.Session.OpenRead, owner.MimeType, owner.Dispose);
                progressivePlaybackOwner = owner;
                if (reservation != null) reservation.Opened(shared != null);
                using (var start = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    Task playing = PlayRegisteredSourceAsync(item, ticket, request, useBrowser, start.Token);
                    Task acquisition = owner.Session.Completion;
                    if (await Task.WhenAny(playing, acquisition) == acquisition && acquisition.Status != TaskStatus.RanToCompletion)
                    {
                        // Stop this decoder attempt, but keep the parent playback request
                        // and propagate the source failure so it can be classified.
                        start.Cancel();
                        try { await playing; } catch { }
                        await acquisition;
                    }
                    if (acquisition.IsFaulted || acquisition.IsCanceled)
                    {
                        try { await playing; } catch { }
                        await acquisition;
                    }
                    await playing;
                    if (acquisition.IsFaulted || acquisition.IsCanceled) await acquisition;
                }
                if (owner.OwnsSession) StoreProgressiveAudioAsync(runtime, owner);
                ObserveProgressiveSourceAsync(owner.Session, ticket, request, owner.Lifetime.Token);
            }
            catch
            {
                if (ticket != null) ReleaseSelectedCacheTicket(ticket); else owner.Dispose();
                throw;
            }
            finally { if (response != null) response.Dispose(); }
        }

        private async Task PlayRegisteredSourceAsync(MusicItem item, CachePlaybackTicket ticket, long request,
            bool useBrowser, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request != Interlocked.Read(ref cachedPlaybackRequest) || closing) throw new OperationCanceledException(token);
            cachedPlaybackTicket = ticket;
            cachedPlaybackGeneration = -1;
            if (useBrowser) await player.PlayBrowserAsync(ticket.Url, item.Title + " · " + item.Artist, token);
            else await player.PlayAsync(ticket.Url, item.Title + " · " + item.Artist, token);
            PlaybackSnapshot snapshot = player.Current;
            if (Object.ReferenceEquals(cachedPlaybackTicket, ticket) && String.Equals(snapshot.Url, ticket.Url, StringComparison.Ordinal))
                cachedPlaybackGeneration = snapshot.Generation;
            token.ThrowIfCancellationRequested();
        }

        private async void StoreProgressiveAudioAsync(AudioCacheRuntime runtime, ProgressivePlaybackOwner owner)
        {
            try
            {
                CancellationToken token = owner.Lifetime.Token;
                AudioCacheRuntime available = runtime ?? await WaitForAudioCacheAsync(token).ConfigureAwait(false);
                if (available == null) return;
                await Task.Run(async delegate
                {
                    using (Stream reader = owner.Session.OpenRead())
                        await available.Store.StoreAsync(new CacheWriteMetadata(owner.Identity, owner.Title, owner.Artist, owner.MimeType) { ExpectedLength = owner.Session.ExpectedLength }, reader, token).ConfigureAwait(false);
                    AudioCacheReadLease pin;
                    if (available.Store.TryAcquire(owner.Identity, out pin)) owner.Pin(pin);
                }, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch { /* Playback may continue even if persistent cache is unavailable/full. */ }
            finally { RequestAudioCacheSnapshot(); }
        }
        private async void ObserveProgressiveSourceAsync(ProgressiveAudioSession session, CachePlaybackTicket ticket,
            long request, CancellationToken token)
        {
            Exception failure;
            try { await session.Completion.ConfigureAwait(false); return; }
            catch (Exception error) { failure = error; }
            // An already-faulted completion can run synchronously on the UI thread. Let
            // the successful opener publish its queue generation before handling a late break.
            await Task.Yield();
            if (token.IsCancellationRequested) return;
            Ui(delegate
            {
                if (closing || token.IsCancellationRequested || request != Interlocked.Read(ref cachedPlaybackRequest) ||
                    !Object.ReferenceEquals(cachedPlaybackTicket, ticket)) return;
                PlaybackSnapshot interrupted = player.Current;
                if (!String.Equals(interrupted.Url, ticket.Url, StringComparison.Ordinal)) return;
                player.Stop();
                ReleaseSelectedCacheTicket(ticket);
                if (!NotifySequentialSourceFailure(interrupted, failure.Message))
                    SetPlaybackStatus("Playback failed: {0}", true, failure.Message);
            });
        }
        private void DisposeYouTubePlayback()
        {
            if (youtubeStreamingServer != null) { youtubeStreamingServer.Dispose(); youtubeStreamingServer = null; }
        }
    }
}
