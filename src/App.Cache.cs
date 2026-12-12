// YRT-GPT. Cache integration; only the user-selected play command starts audio.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private sealed class AudioCacheRuntime : IDisposable
        {
            internal AudioCacheStore Store;
            internal CachePlaybackServer Server;
            internal CachePrefetchCoordinator Prefetch;
            public void Dispose()
            {
                if (Prefetch != null) Prefetch.Dispose();
                if (Server != null) Server.Dispose();
                if (Store != null) Store.Dispose();
            }
        }

        private readonly object audioCacheSync = new object();
        private readonly object audioPrefetchUpdateSync = new object();
        private readonly CancellationTokenSource audioCacheLifetime = new CancellationTokenSource();
        private readonly Func<PreviewResolution, CancellationToken, Task<AudioResponse>> playbackAudioFixtureTransport;
        private Task<AudioCacheRuntime> audioCacheInitialization;
        private AudioCacheRuntime audioCacheRuntime;
        private MusicItem[] audioCacheUiItems = new MusicItem[0];
        private MusicItem[] playbackPrefetchOrder;
        private volatile bool audioCacheDisposed, audioPrefetchPaused = true, audioPrefetchRequested, audioCacheSettingsOpen;
        private string audioCacheRoot, audioCacheErrorKey;
        private string cachePrefetchMode = "Standard loading";
        private int audioCacheMaintenanceRunning;
        private System.Windows.Forms.Timer audioCacheMaintenanceTimer;
        private CachePlaybackTicket cachedPlaybackTicket;
        private long cachedPlaybackGeneration = -1, cachedPlaybackRequest;
        private CancellationTokenSource playbackOpeningCancellation;

        private static string NormalizeCachePrefetchMode(string value)
        { return value == "Extended preloading" ? value : "Standard loading"; }

        private static int CachePrefetchConcurrency(string value)
        { return IsExtendedLoading(value) ? 2 : 1; }

        private void InitializeAudioCache()
        {
            int days = cacheRetentionDays;
            long limit = cacheLimitBytes;
            int concurrentTransfers = CachePrefetchConcurrency(cachePrefetchMode);
            string assemblyDirectory = Path.GetDirectoryName(typeof(MainForm).Assembly.Location);
            audioCacheRoot = !String.IsNullOrWhiteSpace(selectedCacheDirectory) ? Path.GetFullPath(selectedCacheDirectory) : String.IsNullOrWhiteSpace(assemblyDirectory) ? null : Path.Combine(assemblyDirectory, ".cache");
            service.PlaybackLyricsCacheRoot = audioCacheRoot;
            service.AcquireDownloadSourceAsync = AcquireDownloadAudioAsync;
            audioCacheMaintenanceTimer = new System.Windows.Forms.Timer { Interval = 60 * 60 * 1000 };
            audioCacheMaintenanceTimer.Tick += async delegate { await MaintainAudioCacheAsync(); };
            audioCacheMaintenanceTimer.Start();
            audioCacheInitialization = Task.Run(delegate
            {
                var runtime = new AudioCacheRuntime();
                try
                {
                    if (String.IsNullOrWhiteSpace(audioCacheRoot)) throw new IOException("The application directory is unavailable.");
                    runtime.Store = new AudioCacheStore(audioCacheRoot, days, limit);
                    runtime.Store.CleanupExpired(DateTime.UtcNow);
                    runtime.Store.EvictToLimit();
                    runtime.Server = new CachePlaybackServer();
                    runtime.Prefetch = playbackAudioFixtureTransport == null
                        ? new CachePrefetchCoordinator(runtime.Store, service.GetPlaybackResolutionAsync)
                        : new CachePrefetchCoordinator(runtime.Store, service.GetPlaybackResolutionAsync,
                            (url, token) => playbackAudioFixtureTransport(new PreviewResolution { Url = url }, token));
                    runtime.Prefetch.MaximumConcurrentTransfers = concurrentTransfers;
                    runtime.Prefetch.Pause();
                    runtime.Prefetch.Changed += RequestAudioCacheSnapshot;
                    service.OpenCachedYouTubeAudio = item => OpenCachedYouTubeAudio(runtime, item);
                    lock (audioCacheSync)
                    {
                        if (audioCacheDisposed) { runtime.Prefetch.Changed -= RequestAudioCacheSnapshot; runtime.Dispose(); return null; }
                        audioCacheRuntime = runtime;
                    }
                    RequestAudioCacheSnapshot();
                    return runtime;
                }
                catch (Exception error)
                {
                    try { runtime.Dispose(); } catch { }
                    lock (audioCacheSync)
                    {
                        audioCacheErrorKey = error is CryptographicException ? "This Windows user cannot open the cache key." :
                            error is IOException || error is UnauthorizedAccessException ? "The cache folder is unavailable or not writable." :
                            error is InvalidDataException ? "Cache data is damaged. Online playback is still available." :
                            "Cache is unavailable. Online playback is still available.";
                    }
                    Ui(ApplyAudioCacheSnapshot);
                    return null;
                }
            });
        }

        private async Task<AudioCacheRuntime> WaitForAudioCacheAsync(CancellationToken token)
        {
            Task<AudioCacheRuntime> initialization = audioCacheInitialization;
            if (initialization == null || audioCacheDisposed) return null;
            token.ThrowIfCancellationRequested();
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true)))
                if (initialization != await Task.WhenAny(initialization, cancelled.Task).ConfigureAwait(false)) token.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            return await initialization.ConfigureAwait(false);
        }

        private void QueueAudioPrefetch()
        {
            QueueAudioPrefetch((IEnumerable<MusicItem>)playbackPrefetchOrder ?? items);
        }

        private void UpdatePlaybackPrefetch(IEnumerable<MusicItem> queue, int currentIndex)
        {
            MusicItem[] order = queue == null ? new MusicItem[0] : queue.ToArray();
            if (currentIndex < 0 || currentIndex >= order.Length)
            {
                playbackPrefetchOrder = null;
                return;
            }
            // Keep the selected track eligible for cache retention but put it last.
            // Its foreground reservation owns the current transfer.
            bool cacheReady;
            lock (audioCacheSync) cacheReady = audioCacheRuntime != null;
            playbackPrefetchOrder = order.Skip(currentIndex + 1)
                .Concat(order.Take(currentIndex + (cacheReady ? 1 : 0))).ToArray();
            QueueAudioPrefetch(playbackPrefetchOrder);
        }

        private async void QueueAudioPrefetch(IEnumerable<MusicItem> queue)
        {
            if (closing || audioCacheDisposed) return;
            // Copy only immutable display/source values; background work never reads row controls.
            MusicItem[] snapshot = queue.Where(item => item != null && item.ProviderId != "local").Select(item => new MusicItem {
                Title = item.Title, Artist = item.Artist, SourcePage = item.SourcePage, ProviderId = item.ProviderId,
                SourceId = item.SourceId, DurationSeconds = item.DurationSeconds, ArtworkUrl = item.ArtworkUrl }).ToArray();
            lock (audioCacheSync) audioCacheUiItems = snapshot;
            audioPrefetchRequested = true;
            UpdateExtendedPreload(snapshot);
            try
            {
                AudioCacheRuntime runtime = await WaitForAudioCacheAsync(audioCacheLifetime.Token);
                if (runtime == null || closing || audioCacheDisposed) return;
                // A newer search or playback snapshot takes precedence while initialization is pending.
                lock (audioCacheSync) if (!Object.ReferenceEquals(snapshot, audioCacheUiItems)) return;
                if (audioPrefetchPaused || busy || audioCacheSettingsOpen || AudioPrefetchChromeVisible())
                { audioPrefetchPaused = true; runtime.Prefetch.Pause(); }
                runtime.Prefetch.MaximumConcurrentTransfers = CachePrefetchConcurrency(cachePrefetchMode);
                await Task.Run(delegate
                {
                    lock (audioPrefetchUpdateSync)
                    {
                        lock (audioCacheSync)
                            if (!Object.ReferenceEquals(snapshot, audioCacheUiItems) ||
                                !Object.ReferenceEquals(runtime, audioCacheRuntime)) return;
                        runtime.Prefetch.Update(snapshot);
                    }
                }, audioCacheLifetime.Token);
                ResumeAudioPrefetch();
                RefreshAudioCacheUi();
            }
            catch (OperationCanceledException) { }
            catch { Ui(ApplyAudioCacheSnapshot); }
        }

        private void PauseAudioPrefetch()
        {
            audioPrefetchPaused = true;
            AudioCacheRuntime runtime; lock (audioCacheSync) runtime = audioCacheRuntime;
            if (runtime != null) runtime.Prefetch.Pause();
            service.PlaybackLyricsCacheRoot = null;
            CancelExtendedLyrics();
            RequestAudioCacheSnapshot();
        }

        private void ResumeAudioPrefetch()
        {
            bool pause = closing || audioCacheDisposed || busy || audioCacheSettingsOpen || !audioPrefetchRequested || AudioPrefetchChromeVisible();
            audioPrefetchPaused = pause;
            AudioCacheRuntime runtime; lock (audioCacheSync) runtime = audioCacheRuntime;
            if (runtime != null)
            {
                runtime.Prefetch.MaximumConcurrentTransfers = CachePrefetchConcurrency(cachePrefetchMode);
                if (pause) runtime.Prefetch.Pause();
                else runtime.Prefetch.Resume();
            }
            // A song page that was already opened for audio can supply its published lyrics in either mode.
            service.PlaybackLyricsCacheRoot = closing || audioCacheDisposed || audioCacheSettingsOpen ? null : audioCacheRoot;
            RequestAudioCacheSnapshot();
            RefreshExtendedPreload();
        }

        private bool AudioPrefetchChromeVisible() { return !background || !service.IsBackground; }



        private void RefreshAudioCacheUi() { }

        private void RequestAudioCacheSnapshot() { /* Background cache is intentionally silent. */ }

        private void ApplyAudioCacheSnapshot() { }

        private async Task MaintainAudioCacheAsync()
        {
            if (audioCacheDisposed || audioCacheSettingsOpen || Interlocked.CompareExchange(ref audioCacheMaintenanceRunning, 1, 0) != 0) return;
            try
            {
                AudioCacheRuntime runtime = await WaitForAudioCacheAsync(audioCacheLifetime.Token).ConfigureAwait(false);
                if (runtime != null && !audioCacheDisposed)
                    await Task.Run(delegate { runtime.Store.CleanupExpired(DateTime.UtcNow); runtime.Store.EvictToLimit(); }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch { }
            finally { Interlocked.Exchange(ref audioCacheMaintenanceRunning, 0); RequestAudioCacheSnapshot(); }
        }

        private async void ShowAudioCacheSettings()
        {
            if (closing || audioCacheDisposed || busy || audioCacheSettingsOpen) return;
            audioCacheSettingsOpen = true;
            PauseAudioPrefetch();
            try
            {
                AudioCacheRuntime runtime = await WaitForAudioCacheAsync(audioCacheLifetime.Token);
                if (closing || audioCacheDisposed) return;
                string error; lock (audioCacheSync) error = audioCacheErrorKey;
                using (var dialog = new CacheSettingsForm(Icon, readingPoints, palette, cacheRetentionDays, cacheLimitBytes, audioCacheRoot,
                    error == null ? null : I18n.T(error),
                    async delegate
                    {
                        if (runtime == null) return null;
                        return await Task.Run(() => runtime.Store.GetUsage());
                    },
                    async delegate
                    {
                        if (runtime == null) throw new InvalidOperationException("Cache is unavailable.");
                        return await ClearAudioCacheAsync(runtime);
                    }))
                {
                    dialog.SelectedPrefetchMode = cachePrefetchMode;
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        await ApplyCacheSettingsAndSpeedAsync(runtime, dialog.SelectedRootPath, dialog.SelectedRetentionDays, dialog.SelectedLimitBytes, dialog.SelectedPrefetchMode);

                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { if (!closing) SetStatus("Could not apply cache settings. Check the cache folder.", true); }
            finally { audioCacheSettingsOpen = false; ResumeAudioPrefetch(); RefreshAudioCacheUi(); }
        }

        private Task<CacheMaintenanceResult> ClearAudioCacheAsync(AudioCacheRuntime runtime)
        {
            // Clearing is a user pause, not a request to immediately refill the current list.
            audioPrefetchRequested = false;
            audioPrefetchPaused = true;
            runtime.Prefetch.Pause();
            runtime.Prefetch.MaximumConcurrentTransfers = CachePrefetchConcurrency(cachePrefetchMode);
            runtime.Prefetch.Update(Enumerable.Empty<MusicItem>());
            RequestAudioCacheSnapshot();
            return Task.Run(() => runtime.Store.Clear());
        }

        private async Task<string> PlayWithAudioCacheAsync(MusicItem item)
        {
            if (item == null || closing) return null;
            if (IsCurrentTrack(item) && playback != null && (playback.State == "Playing" || playback.State == "Buffering")) { player.Pause(); return null; }
            if (IsCurrentTrack(item) && playback != null && playback.State == "Paused") { player.Resume(); return null; }
            if (experimentalLyricsEnabled) CancelExperimentalLyrics();
            bool localSelection = item.ProviderId == "local" || !String.IsNullOrWhiteSpace(item.FilePath) &&
                (libraryPage == "Local" || libraryPage == "Downloaded");
            string localFile = desktop.PreferDownloads || localSelection ? FindLibraryAudio(item) : null;
            if (!String.IsNullOrWhiteSpace(localFile)) return await PlayLibraryFileAsync(item, localFile);
            if (item.ProviderId == "local") return I18n.T("Local audio file is missing.");
            return await RunPlaybackOpeningAsync(item, (request, token) => OpenOnlinePlaybackAsync(item, request, token));
        }

        private void CancelPlaybackOpening()
        {
            CancellationTokenSource pending = playbackOpeningCancellation;
            if (pending == null) return;
            playbackOpeningCancellation = null;
            openingPreview = false;
            pending.Cancel();
            player.DiscardPreparedBrowserAudio();
        }

        private async Task<string> RunPlaybackOpeningAsync(MusicItem item, Func<long, CancellationToken, Task> open)
        {
            long diagnosticStart = StartDiagnosticTiming();
            CancelPlaybackOpening();
            player.Stop();
            ReleaseCachedPlayback();
            long request = Interlocked.Increment(ref cachedPlaybackRequest);
            var pending = CancellationTokenSource.CreateLinkedTokenSource(audioCacheLifetime.Token);
            playbackOpeningCancellation = pending;
            currentTrack = item;
            openingPreview = true;
            RefreshPlayback(player.Current);
            bool retainSkipNotice = HasSequentialSkipNotice();
            if (!retainSkipNotice) SetPlaybackStatus("Opening audio: {0}", false, item.Title);
            try
            {
                await open(request, pending.Token);
                FinishDiagnostic(DiagnosticArea.Playback, pending.IsCancellationRequested ? DiagnosticOutcome.Cancelled :
                    DiagnosticOutcome.Completed, diagnosticStart);
                if (Object.ReferenceEquals(playbackOpeningCancellation, pending) && statusKey == "Retrying {0}…")
                    SetPlaybackStatus("Opening audio: {0}", false, item.Title);
                return null;
            }
            catch (Exception error)
            {
                if (error is OperationCanceledException || pending.IsCancellationRequested || closing ||
                    !Object.ReferenceEquals(playbackOpeningCancellation, pending))
                {
                    FinishDiagnostic(DiagnosticArea.Playback, DiagnosticOutcome.Cancelled, diagnosticStart);
                    return null;
                }
                FinishDiagnostic(DiagnosticArea.Playback, DiagnosticOutcome.Failed, diagnosticStart, error);
                string message = PlaybackOpeningMessage(error);
                if (!sequentialOpening) SetPlaybackStatus("Playback failed: {0}", true, message);
                return message;
            }
            finally
            {
                if (Object.ReferenceEquals(playbackOpeningCancellation, pending))
                {
                    playbackOpeningCancellation = null;
                    openingPreview = false;
                    player.DiscardPreparedBrowserAudio();
                    RefreshPlayback(player.Current);
                }
                pending.Dispose();
            }
        }

        private void SetPlaybackStatus(string message, bool error, params object[] values)
        {
            if (!closing && !busy) SetStatus(message, error, values);
        }

        private bool HasSequentialSkipNotice()
        {
            return sequentialOpening && sequentialLastFailed && (statusKey == "Skipped {0}: {1}" ||
                statusKey == "Skipped {0}: unable to play this song.");
        }

        private async Task OpenOnlinePlaybackAsync(MusicItem item, long request, CancellationToken token)
        {
            if (AudioSources.IsYouTube(item)) player.PrepareBrowserAudio();
            AudioCacheRuntime runtime;
            lock (audioCacheSync) runtime = audioCacheDisposed ? null : audioCacheRuntime;
            AudioCacheIdentity identity = AudioSources.Identity(item);
            // Prevent the background queue from starting this same song between the two attempts.
            if (runtime != null) runtime.Prefetch.Hold(identity);
            try
            {
                try
                {
                    await OpenOnlinePlaybackAttemptsAsync(item, request, token, runtime, identity);
                    return;
                }
                catch (GequhaiPlayerAudioUnavailableException) { }

                token.ThrowIfCancellationRequested();
                if (request != Interlocked.Read(ref cachedPlaybackRequest) || closing) throw new OperationCanceledException(token);
                try { await PlayGequhaiAuditionAsync(item, runtime, identity, request, token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    token.ThrowIfCancellationRequested();
                    if (request != Interlocked.Read(ref cachedPlaybackRequest) || closing) throw new OperationCanceledException(token);
                    if (runtime != null) runtime.Prefetch.DeferFailedPlayback(identity);
                    throw new AuditionPlaybackOpeningException(error);
                }
            }
            finally { if (runtime != null) runtime.Prefetch.ReleaseHold(identity); }
        }

        private async Task OpenOnlinePlaybackAttemptsAsync(MusicItem item, long request, CancellationToken token,
            AudioCacheRuntime runtime, AudioCacheIdentity identity)
        {
            for (int attempt = 0; ; attempt++)
            {
                var reservation = runtime == null ? null : runtime.Prefetch.BeginPlayback(identity);
                PreviewResolution source = null;
                try
                {
                    if (attempt == 0 && runtime != null && await TryPlayCachedAsync(runtime, identity, item, reservation, request, token)) return;
                    if (reservation != null) reservation.PrioritizeResolution();
                    ProgressiveAudioSession shared = attempt == 0 && reservation != null
                        ? await WaitForPrefetchedSourceAsync(reservation, token) : null;
                    if (shared == null)
                    {
                        if (AudioSources.IsGequhai(item))
                        {
                            browserUsed = true;
                            if (service.IsBackground != background) await service.SetBrowserVisibleAsync(!background, token);
                        }
                        source = await service.GetPlaybackResolutionAsync(item, token);
                    }
                    var owned = reservation;
                    reservation = null;
                    await PlayProgressiveSourceAsync(item, source, shared, runtime, owned, request, token);
                    return;
                }
                catch (Exception error)
                {
                    token.ThrowIfCancellationRequested();
                    if (request != Interlocked.Read(ref cachedPlaybackRequest) || closing) throw new OperationCanceledException(token);
                    if (error is GequhaiPlayerAudioUnavailableException) throw;
                    if (attempt != 0 || !CanRetryOpening(error, source))
                    {
                        if (runtime != null) runtime.Prefetch.DeferFailedPlayback(identity);
                        throw;
                    }
                    service.InvalidatePlaybackResolution(item);
                    if (!HasSequentialSkipNotice()) SetPlaybackStatus("Retrying {0}…", false, item.Title);
                }
                finally { if (reservation != null) reservation.Dispose(); }
            }
        }

        private static string PlaybackOpeningMessage(Exception error)
        {
            Exception cause = error is CachePlaybackOpeningException ? error.InnerException : error;
            var http = cause as AudioSourceHttpException;
            if (http != null && http.StatusCode == 407)
                return I18n.T("The system proxy requires authentication (HTTP 407). Configure its access in Windows.");
            if (!(cause is AudioTransportException)) return error.Message;
            switch (DiagnosticJournal.Classify(cause))
            {
                case DiagnosticReason.Dns: return I18n.T("Could not resolve the audio server. Check DNS or your connection.");
                case DiagnosticReason.Proxy: return I18n.T("Could not connect through the system proxy. Check Windows proxy settings.");
                case DiagnosticReason.Connection: return I18n.T("Could not connect to the audio server. Try again or check your connection.");
                case DiagnosticReason.Tls: return I18n.T("Could not establish a secure connection to the audio server.");
                case DiagnosticReason.Stream: return I18n.T("The connection stopped while receiving audio. Try again.");
                default: return error.Message;
            }
        }

        internal sealed class CachePlaybackOpeningException : IOException
        {
            internal CachePlaybackOpeningException(Exception cause) : base(cause.Message, cause) { }
        }

        internal sealed class AuditionPlaybackOpeningException : IOException
        {
            internal AuditionPlaybackOpeningException(Exception cause)
                : base(I18n.T("Neither online nor audition audio could be played: {0}", PlaybackOpeningMessage(cause)), cause) { }
        }

        private static bool CanRetryOpening(Exception error, PreviewResolution source)
        {
            if (error is OperationCanceledException || error is GequhaiSiteAttentionException || error is AudioSourceProxyRequiredException) return false;
            var http = error as AudioSourceHttpException;
            if (http != null)
            {
                if (http.StatusCode == 408 || http.StatusCode >= 500 && http.StatusCode <= 599) return true;
                return source != null && (source.WasCached || source.YouTube != null) &&
                    (http.StatusCode == 404 || http.StatusCode == 410 ||
                     http.StatusCode == 403 && source.YouTube != null && source.YouTube.ExpiresUtc <= DateTime.UtcNow);
            }
            var youtube = error as YouTubeSourceException;
            if (youtube != null)
                return youtube.Code == "TimedOut" || youtube.Code == "ExpiredAudio";
            return error is CachePlaybackOpeningException || error is AudioDecoderOpeningException ||
                error is TimeoutException || error is System.Net.Sockets.SocketException ||
                error is IOException && !(error is FileNotFoundException) && !(error is DirectoryNotFoundException);
        }

        private static async Task<ProgressiveAudioSession> WaitForPrefetchedSourceAsync(
            CachePrefetchCoordinator.PlaybackReservation reservation, CancellationToken token)
        {
            Task<ProgressiveAudioSession> source = reservation.ExistingSession;
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true)))
                if (source != await Task.WhenAny(source, cancelled.Task).ConfigureAwait(false)) token.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            ProgressiveAudioSession session = await source.ConfigureAwait(false);
            if (session == null && reservation.TransferFailure != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(reservation.TransferFailure).Throw();
            return session;
        }

        private async Task<bool> TryPlayCachedAsync(AudioCacheRuntime runtime, AudioCacheIdentity identity,
            MusicItem item, CachePrefetchCoordinator.PlaybackReservation reservation, long request, CancellationToken token)
        {
            CachePlaybackTicket ticket = null;
            AudioCacheReadLease lease = null;
            AudioCacheEntryInfo entry = null;
            try
            {
                lease = await Task.Run(delegate
                {
                    AudioCacheReadLease result;
                    return runtime.Store.TryAcquire(identity, out result) ? result : null;
                }, token);
                if (lease == null) return false;
                token.ThrowIfCancellationRequested();
                entry = lease.Entry;
                bool useBrowser = IsBrowserAudioMime(entry.MimeType) || !AudioSources.IsGequhai(item);
                ticket = useBrowser
                    ? runtime.Server.RegisterForBrowser(lease.OpenRead, lease.Entry.Length, lease.Entry.MimeType, lease.Dispose)
                    : runtime.Server.Register(lease.OpenRead, lease.Entry.Length, lease.Entry.MimeType, lease.Dispose);
                lease = null;
                reservation.Opened();
                await PlayRegisteredSourceAsync(item, ticket, request, useBrowser, token);
                return true;
            }
            catch (OperationCanceledException) { ReleaseSelectedCacheTicket(ticket); throw; }
            catch (Exception error)
            {
                var decoderFailure = error as AudioDecoderOpeningException;
                if (entry != null && decoderFailure != null && decoderFailure.RejectsAudio)
                    runtime.Store.RetirePlaybackEntry(entry);
                ReleaseSelectedCacheTicket(ticket);
                throw new CachePlaybackOpeningException(error);
            }
            finally { if (lease != null) lease.Dispose(); }
        }

        private void ReleaseSelectedCacheTicket(CachePlaybackTicket ticket)
        {
            if (ticket == null) return;
            if (Object.ReferenceEquals(auditionPlaybackTicket, ticket)) auditionPlaybackTicket = null;
            if (Object.ReferenceEquals(cachedPlaybackTicket, ticket))
            { cachedPlaybackTicket = null; cachedPlaybackGeneration = -1; ReleaseProgressiveOwner(); }
            ticket.Dispose();
        }

        private void ReleaseCachedPlayback()
        {
            Interlocked.Increment(ref cachedPlaybackRequest);
            CachePlaybackTicket ticket = cachedPlaybackTicket; cachedPlaybackTicket = null; cachedPlaybackGeneration = -1;
            auditionPlaybackTicket = null;
            ReleaseProgressiveOwner();
            if (ticket != null) ticket.Dispose();
        }

        private void ReleaseCachedPlaybackForSnapshot(PlaybackSnapshot snapshot)
        {
            CachePlaybackTicket ticket = cachedPlaybackTicket;
            if (snapshot == null || ticket == null || (snapshot.State != "Ended" && snapshot.State != "Failed") ||
                !String.Equals(snapshot.Url, ticket.Url, StringComparison.Ordinal) ||
                cachedPlaybackGeneration >= 0 && snapshot.Generation != cachedPlaybackGeneration) return;
            // The awaiting opener owns its ticket until it accepts the engine result.
            // Releasing the logical request here can invalidate a same-track fallback.
            if (openingPreview) return;
            ReleaseSelectedCacheTicket(ticket);
            RequestAudioCacheSnapshot();
        }

        private void DisposeAudioCache()
        {
            if (audioCacheDisposed) return;
            audioCacheDisposed = true;
            if (audioCacheMaintenanceTimer != null) { audioCacheMaintenanceTimer.Stop(); audioCacheMaintenanceTimer.Dispose(); audioCacheMaintenanceTimer = null; }
            try { audioCacheLifetime.Cancel(); } catch { }
            ReleaseCachedPlayback();
            DisposeYouTubePlayback();
            AudioCacheRuntime runtime;
            lock (audioCacheSync) { runtime = audioCacheRuntime; audioCacheRuntime = null; }
            if (runtime != null)
            {
                runtime.Prefetch.Changed -= RequestAudioCacheSnapshot;
                runtime.Dispose();
            }
        }
    }
}
