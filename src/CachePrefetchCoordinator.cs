// YRT-GPT. Persistent full-audio prefetch for every displayed candidate; no download row/history writes.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed class CachePrefetchCoordinator : IDisposable
    {
        private readonly object sync = new object();
        private readonly object updateSync = new object();
        private readonly AudioCacheStore store;
        private readonly Func<MusicItem, CancellationToken, Task<PreviewResolution>> resolve;
        private readonly Func<PreviewResolution, CancellationToken, Task<AudioResponse>> openAudio;
        private readonly ConcurrentDictionary<string, string> states = new ConcurrentDictionary<string, string>();
        private List<MusicItem> candidates = new List<MusicItem>();
        private readonly Dictionary<string, int> foreground = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> deferredFailures = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> inFlight = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Flight> flights = new Dictionary<string, Flight>(StringComparer.Ordinal);
        private readonly HashSet<Flight> transfers = new HashSet<Flight>();
        private readonly HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
        private CancellationTokenSource cancellation;
        private Task active = Task.FromResult(true);
        private TaskCompletionSource<bool> workerChanged = CreateWorkerSignal();

        private static TaskCompletionSource<bool> CreateWorkerSignal()
        { return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }

        private void WakeWorkersLocked()
        {
            TaskCompletionSource<bool> old = workerChanged;
            workerChanged = CreateWorkerSignal();
            old.TrySetResult(true);
        }
        private long generation;
        private int maximumConcurrentTransfers = 1;
        private int playbackOpenings;
        private bool disposed, paused;
        public event Action Changed;

        internal sealed class Flight
        {
            internal readonly CancellationTokenSource Stop = new CancellationTokenSource();
            internal readonly TaskCompletionSource<ProgressiveAudioSession> Ready =
                new TaskCompletionSource<ProgressiveAudioSession>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Promoted =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> WorkFinished =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal AudioCacheIdentity Identity;
            internal ProgressiveAudioSession Session;
            internal Exception Failure;
            internal bool Resolving = true;
            internal bool Yielded;
            internal bool Finished;
            internal int PlaybackUsers;
        }

        internal sealed class PlaybackReservation : IDisposable
        {
            private CachePrefetchCoordinator coordinator;
            internal readonly AudioCacheIdentity Identity;
            internal readonly Flight Existing;
            internal bool Opening = true;

            internal PlaybackReservation(CachePrefetchCoordinator owner, AudioCacheIdentity identity, Flight existing)
            { coordinator = owner; Identity = identity; Existing = existing; }

            internal Task<ProgressiveAudioSession> ExistingSession
            { get { return Existing == null ? Task.FromResult<ProgressiveAudioSession>(null) : Existing.Ready.Task; } }

            internal Exception TransferFailure { get { return Existing == null ? null : Existing.Failure; } }

            internal void Opened(bool usingExistingSession = false)
            {
                CachePrefetchCoordinator owner = coordinator;
                if (owner != null) owner.ReleasePlaybackOpening(this, usingExistingSession);
            }

            internal void PrioritizeResolution()
            {
                CachePrefetchCoordinator owner = coordinator;
                if (owner != null) owner.YieldBackgroundResolvers(this);
            }

            public void Dispose()
            {
                CachePrefetchCoordinator owner = Interlocked.Exchange(ref coordinator, null);
                if (owner != null) owner.ReleasePlayback(this);
            }
        }

        internal PlaybackReservation BeginPlayback(AudioCacheIdentity identity)
        {
            if (identity == null) throw new ArgumentNullException("identity");
            PlaybackReservation result;
            lock (sync)
            {
                ThrowIfDisposed();
                int count;
                foreground.TryGetValue(identity.CanonicalKey, out count);
                foreground[identity.CanonicalKey] = checked(count + 1);
                Flight existing;
                if (flights.TryGetValue(identity.CanonicalKey, out existing))
                {
                    if (existing.Yielded || existing.Stop.IsCancellationRequested) existing = null;
                    else existing.PlaybackUsers++;
                }
                playbackOpenings++;
                result = new PlaybackReservation(this, identity, existing);
            }
            Notify();
            return result;
        }

        private void YieldBackgroundResolvers(PlaybackReservation reservation)
        {
            var yieldResolvers = new List<CancellationTokenSource>();
            lock (sync)
            {
                if (disposed) return;
                if (!reservation.Opening)
                {
                    reservation.Opening = true;
                    playbackOpenings++;
                }
                foreach (Flight flight in flights.Values)
                {
                    // Do not interrupt an established audio body or another provider.
                    if (flight != reservation.Existing && flight.PlaybackUsers == 0 && flight.Resolving &&
                        flight.Identity.ProviderId == reservation.Identity.ProviderId)
                    {
                        flight.Yielded = true;
                        yieldResolvers.Add(flight.Stop);
                    }
                }
            }
            foreach (CancellationTokenSource resolver in yieldResolvers) CancelOutsideLock(resolver);
        }

        private void ReleasePlaybackOpening(PlaybackReservation reservation, bool promoteExisting = false)
        {
            lock (sync)
            {
                if (!reservation.Opening) return;
                reservation.Opening = false;
                playbackOpenings--;
                Flight existing = reservation.Existing;
                if (promoteExisting && existing != null && existing.PlaybackUsers > 0 && !existing.Finished && !existing.Yielded)
                    existing.Promoted.TrySetResult(true);
                WakeWorkersLocked();
                if (!disposed && !paused) StartLocked();
            }
        }

        private void ReleasePlayback(PlaybackReservation reservation)
        {
            ProgressiveAudioSession release = null;
            CancellationTokenSource abandoned = null;
            lock (sync)
            {
                Flight existing = reservation.Existing;
                if (existing != null && --existing.PlaybackUsers == 0)
                {
                    if (existing.Finished) release = existing.Session;
                    else if (existing.Promoted.Task.IsCompleted && NeedsNetworkData(existing.Session))
                    {
                        existing.Yielded = true;
                        abandoned = existing.Stop;
                    }
                }
            }
            CancelOutsideLock(abandoned);
            if (release != null) release.Dispose();
            ReleasePlaybackOpening(reservation);
            ReleaseHold(reservation.Identity);
        }

        private static bool NeedsNetworkData(ProgressiveAudioSession session)
        {
            if (session == null) return true;
            if (session.IsComplete) return false;
            long? expected = session.ExpectedLength;
            return !expected.HasValue || session.BufferedBytes < expected.Value;
        }

        // Apply the limit at dispatch, leaving established audio transfers intact.
        public int MaximumConcurrentTransfers
        {
            get { lock (sync) return maximumConcurrentTransfers; }
            set
            {
                if (value < 1 || value > 2) throw new ArgumentOutOfRangeException("value");
                lock (sync)
                {
                    ThrowIfDisposed();
                    if (maximumConcurrentTransfers == value) return;
                    maximumConcurrentTransfers = value;
                    WakeWorkersLocked();
                    StartLocked();
                }
            }
        }

        internal string[] SnapshotDeferredFailures()
        {
            lock (sync)
            {
                ThrowIfDisposed(); RequireQuiescentDeferredTransfer();
                return deferredFailures.ToArray();
            }
        }
        internal void RestoreDeferredFailures(IEnumerable<string> canonicalKeys)
        {
            if (canonicalKeys == null) throw new ArgumentNullException("canonicalKeys");
            string[] copy = canonicalKeys.ToArray();
            if (copy.Any(key => String.IsNullOrWhiteSpace(key) || key.Length > 4096 || key.Any(Char.IsControl)))
                throw new ArgumentException("Invalid deferred source identity.", "canonicalKeys");
            lock (sync)
            {
                ThrowIfDisposed(); RequireQuiescentDeferredTransfer();
                foreach (string key in copy) { deferredFailures.Add(key); states[key] = "Cache failed"; }
            }
        }
        private void RequireQuiescentDeferredTransfer()
        {
            if (!paused || !active.IsCompleted || transfers.Count != 0)
                throw new InvalidOperationException("Pause and drain cache tasks before transferring deferred source state.");
        }

        public CachePrefetchCoordinator(AudioCacheStore cache, Func<MusicItem, CancellationToken, Task<PreviewResolution>> resolver)
        { store = cache; resolve = resolver; openAudio = AudioSources.OpenResolvedAsync; }
        internal CachePrefetchCoordinator(AudioCacheStore cache, Func<MusicItem, CancellationToken, Task<PreviewResolution>> resolver, Func<string, CancellationToken, Task<AudioResponse>> transport)
        { store = cache; resolve = resolver; openAudio = (source, token) => transport(source.Url, token); }

        public void Update(IEnumerable<MusicItem> items)
        {
            var selected = new List<MusicItem>(); var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (MusicItem item in items ?? Enumerable.Empty<MusicItem>())
                try { if (item != null && known.Add(AudioSources.Identity(item).CanonicalKey)) selected.Add(item); } catch (ArgumentException) { }
            List<CancellationTokenSource> stops = null;
            lock (updateSync)
            {
                store.SetCurrentResults(selected.Select(AudioSources.Identity));
                lock (sync)
                {
                    ThrowIfDisposed();
                    // Appending or reordering must not cancel established audio bodies.
                    bool appending = candidates.All(item => known.Contains(AudioSources.Identity(item).CanonicalKey));
                    if (!appending) { stops = CancelLocked(false); states.Clear(); }
                    candidates = selected; visited.Clear();
                    WakeWorkersLocked();
                    if (!paused) StartLocked();
                }
            }
            CancelOutsideLock(stops); Notify();
        }

        public void Pause()
        {
            List<CancellationTokenSource> stops;
            lock (sync) { if (disposed) return; paused = true; stops = CancelLocked(false); }
            CancelOutsideLock(stops); Notify();
        }
        public async Task PauseAsync(CancellationToken token)
        { Pause(); await WhenIdleAsync(token).ConfigureAwait(false); }
        public void Resume() { lock (sync) { if (disposed) return; paused = false; StartLocked(); } }
        public void Hold(AudioCacheIdentity identity)
        {
            if (identity == null) throw new ArgumentNullException("identity");
            lock (sync) { if (disposed) return; int count; foreground.TryGetValue(identity.CanonicalKey, out count); foreground[identity.CanonicalKey] = checked(count + 1); }
            Notify();
        }
        public void ReleaseHold(AudioCacheIdentity identity)
        {
            if (identity == null) return;
            lock (sync)
            {
                int count;
                if (foreground.TryGetValue(identity.CanonicalKey, out count))
                {
                    if (count <= 1)
                    {
                        foreground.Remove(identity.CanonicalKey);
                        if (store.Contains(identity))
                        {
                            // A committed whole cache, rather than a started stream, proves success.
                            deferredFailures.Remove(identity.CanonicalKey); visited.Remove(identity.CanonicalKey);
                            states[identity.CanonicalKey] = "Cached";
                        }
                    }
                    else foreground[identity.CanonicalKey] = count - 1;
                }
                // A healthy item skipped for foreground work remains eligible afterwards.
                WakeWorkersLocked();
                if (!disposed && !paused) StartLocked();
            }
            Notify();
        }
        private bool Held(AudioCacheIdentity identity) { lock (sync) return foreground.ContainsKey(identity.CanonicalKey); }
        public void DeferFailedPlayback(AudioCacheIdentity identity)
        {
            lock (sync)
            {
                if (disposed || store.Contains(identity)) return;
                deferredFailures.Add(identity.CanonicalKey);
                states[identity.CanonicalKey] = "Deferred";
            }
            Notify();
        }
        public void RetryOnManualPlay(AudioCacheIdentity identity)
        {
            if (identity == null) return;
            lock (sync)
            {
                // Foreground attempts call the source directly. A failed source must not become
                // background-eligible merely because that manual attempt later releases its hold.
                if (store.Contains(identity)) { deferredFailures.Remove(identity.CanonicalKey); states[identity.CanonicalKey] = "Cached"; }
                if (!deferredFailures.Contains(identity.CanonicalKey)) visited.Remove(identity.CanonicalKey);
            }
        }
        public void RetryOnManualDownload(AudioCacheIdentity identity) { RetryOnManualPlay(identity); }
        public string State(MusicItem item)
        {
            try
            {
                AudioCacheIdentity identity = AudioSources.Identity(item);
                if (store.Contains(identity)) return "Cached";
                if (Held(identity)) return "Streaming";
                string state;
                if (!states.TryGetValue(identity.CanonicalKey, out state) || state == "Cached") return "Not cached";
                return state;
            }
            catch { return "Cache unavailable"; }
        }

        public sealed class ProgressSnapshot
        {
            public int CandidateCount { get; internal set; }
            public int CachedCount { get; internal set; }
            public int FailedCount { get; internal set; }
            public int ActiveCount { get; internal set; }
            public int HeldCount { get; internal set; }
            public bool Paused { get; internal set; }
        }
        public ProgressSnapshot GetSnapshot()
        {
            lock (sync)
            {
                ThrowIfDisposed(); var result = new ProgressSnapshot { CandidateCount = candidates.Count, Paused = paused };
                foreach (MusicItem item in candidates)
                {
                    AudioCacheIdentity identity = AudioSources.Identity(item); string key = identity.CanonicalKey;
                    if (store.Contains(identity)) result.CachedCount++;
                    else if (deferredFailures.Contains(key)) result.FailedCount++;
                    else if (inFlight.Contains(key)) result.ActiveCount++;
                    else if (foreground.ContainsKey(key)) result.HeldCount++;
                }
                return result;
            }
        }

        public async Task WhenIdleAsync(CancellationToken token)
        {
            for (;;)
            {
                Task selected, remaining;
                lock (sync)
                {
                    selected = active;
                    remaining = Task.WhenAll(transfers.Select(flight => (Task)flight.WorkFinished.Task).Concat(new[] { selected }));
                }
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(() => cancelled.TrySetResult(true)))
                    if (remaining != await Task.WhenAny(remaining, cancelled.Task).ConfigureAwait(false)) token.ThrowIfCancellationRequested();
                await remaining.ConfigureAwait(false);
                lock (sync) if (Object.ReferenceEquals(selected, active) && transfers.Count == 0) return;
            }
        }

        private List<CancellationTokenSource> CancelLocked(bool includePlayback)
        {
            generation++;
            var stops = new List<CancellationTokenSource>();
            if (cancellation != null) stops.Add(cancellation);
            cancellation = null;
            foreach (Flight flight in flights.Values)
                if (includePlayback || flight.PlaybackUsers == 0)
                {
                    flight.Yielded = true;
                    stops.Add(flight.Stop);
                }
            foreach (string key in inFlight) visited.Remove(key);
            foreach (var pair in states) if (pair.Value == "Caching") states.TryUpdate(pair.Key, "Not cached", "Caching");
            WakeWorkersLocked();
            return stops;
        }
        private static void CancelOutsideLock(CancellationTokenSource selected)
        { if (selected != null) try { selected.Cancel(); } catch (ObjectDisposedException) { } catch (AggregateException) { } }
        private static void CancelOutsideLock(IEnumerable<CancellationTokenSource> selected)
        { if (selected != null) foreach (CancellationTokenSource stop in selected) CancelOutsideLock(stop); }
        private bool HasPendingLocked()
        {
            foreach (MusicItem item in candidates)
            {
                AudioCacheIdentity identity = AudioSources.Identity(item);
                if (!foreground.ContainsKey(identity.CanonicalKey) && !deferredFailures.Contains(identity.CanonicalKey) &&
                    !inFlight.Contains(identity.CanonicalKey) && !visited.Contains(identity.CanonicalKey) && !store.Contains(identity)) return true;
            }
            return false;
        }
        private MusicItem TakeNextLocked(long version, out Flight flight)
        {
            flight = null;
            if (disposed || paused || playbackOpenings != 0 || generation != version) return null;
            foreach (MusicItem item in candidates)
            {
                AudioCacheIdentity identity = AudioSources.Identity(item);
                if (foreground.ContainsKey(identity.CanonicalKey) || deferredFailures.Contains(identity.CanonicalKey) ||
                    inFlight.Contains(identity.CanonicalKey) || visited.Contains(identity.CanonicalKey) || store.Contains(identity)) continue;
                flight = new Flight { Identity = identity };
                flights.Add(identity.CanonicalKey, flight);
                transfers.Add(flight);
                inFlight.Add(identity.CanonicalKey); visited.Add(identity.CanonicalKey); states[identity.CanonicalKey] = "Caching"; return item;
            }
            return null;
        }
        private void StartLocked()
        {
            if (disposed || paused || playbackOpenings != 0 || cancellation != null || !HasPendingLocked()) return;
            CancellationTokenSource selected = new CancellationTokenSource(); cancellation = selected;
            CancellationToken token = selected.Token;
            long version = ++generation; Task preceding = active;
            active = Task.Run(async delegate
            {
                try
                {
                    // Replacement/pause cancellation drains old writers before another pass starts.
                    try { await preceding.ConfigureAwait(false); } catch { }
                    token.ThrowIfCancellationRequested();
                    int occupiedSlots = 0;
                    Func<Task> worker = async delegate
                    {
                        for (;;)
                        {
                            token.ThrowIfCancellationRequested();
                            MusicItem item = null;
                            Flight flight = null;
                            Task ready;
                            lock (sync)
                            {
                                if (disposed || paused || generation != version) return;
                                if (occupiedSlots < maximumConcurrentTransfers)
                                    item = TakeNextLocked(version, out flight);
                                if (item != null) occupiedSlots++;
                                else if (occupiedSlots == 0) return;
                                ready = workerChanged.Task;
                            }
                            if (item == null)
                            {
                                await ready.ConfigureAwait(false);
                                continue;
                            }
                            Notify();
                            try
                            {
                                Task<int> transfer = TransferAsync(item, flight, version, token);
                                if (transfer == await Task.WhenAny(transfer, flight.Promoted.Task).ConfigureAwait(false))
                                {
                                    int retryDelay = await transfer.ConfigureAwait(false);
                                    if (retryDelay != 0) await Task.Delay(retryDelay, token).ConfigureAwait(false);
                                }
                                // Promotion leaves the transfer and writer tracked separately.
                            }
                            finally
                            {
                                lock (sync)
                                {
                                    occupiedSlots--;
                                    WakeWorkersLocked();
                                }
                            }
                        }
                    };
                    await Task.WhenAll(worker(), worker()).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch { }
                finally
                {
                    lock (sync)
                    {
                        if (Object.ReferenceEquals(cancellation, selected)) cancellation = null;
                        // Also cover Resume while a previously cancelled transfer was draining.
                        if (cancellation == null && !disposed && !paused) StartLocked();
                    }
                    selected.Dispose(); Notify();
                }
            });
        }

        private async Task<int> TransferAsync(MusicItem item, Flight flight, long version, CancellationToken passToken)
        {
            AudioCacheIdentity identity = flight.Identity;
            try
            {
                CancellationToken sourceToken = flight.Stop.Token;
                PreviewResolution source = await resolve(item, sourceToken).ConfigureAwait(false);
                lock (sync) flight.Resolving = false;
                AudioResponse response = await openAudio(source, sourceToken).ConfigureAwait(false);
                try
                {
                    flight.Session = ProgressiveAudioSession.ForPlayback(response, sourceToken);
                    CacheWriteMetadata metadata = new CacheWriteMetadata(identity, item.Title, item.Artist, response.MimeType)
                    { ExpectedLength = response.Length };
                    response = null; // The progressive session now owns the response.
                    flight.Ready.TrySetResult(flight.Session);
                    using (Stream reader = flight.Session.OpenRead())
                        await store.StoreAsync(metadata, reader, sourceToken).ConfigureAwait(false);
                }
                finally { if (response != null) response.Dispose(); }
                Set(identity, "Cached", version);
                return 0;
            }
            catch (OperationCanceledException)
            {
                // Provider-local failures do not terminate the other songs.
                Set(identity, passToken.IsCancellationRequested || flight.Yielded ? "Not cached" : "Cache failed", version);
                return 0;
            }
            catch (AudioSourceHttpException error)
            {
                flight.Failure = error;
                Set(identity, "Cache failed", version);
                return error.StatusCode == 429 ? 1000 : 0;
            }
            catch (YouTubeSourceException error)
            {
                flight.Failure = error;
                Set(identity, "Cache failed", version);
                return error.Code == "RateLimited" ? 1000 : 0;
            }
            catch (Exception error)
            {
                flight.Failure = error;
                Set(identity, "Cache failed", version);
                return 0;
            }
            finally
            {
                FinishTransfer(flight);
            }
        }

        private void FinishTransfer(Flight flight)
        {
            flight.Ready.TrySetResult(null);
            ProgressiveAudioSession release = null;
            lock (sync)
            {
                string key = flight.Identity.CanonicalKey;
                inFlight.Remove(key);
                flights.Remove(key);
                flight.Finished = true;
                if (flight.PlaybackUsers == 0) release = flight.Session;
            }
            try
            {
                if (release != null) release.Dispose();
            }
            finally
            {
                flight.Stop.Dispose();
                lock (sync)
                {
                    transfers.Remove(flight);
                    flight.WorkFinished.TrySetResult(true);
                    WakeWorkersLocked();
                    if (cancellation == null && !disposed && !paused) StartLocked();
                }
                Notify();
            }
        }
        private void Set(AudioCacheIdentity identity, string value, long version)
        {
            lock (sync)
            {
                if (disposed || generation != version) return;
                states[identity.CanonicalKey] = value;
                if (value == "Cached") visited.Add(identity.CanonicalKey);
                if (value == "Not cached") visited.Remove(identity.CanonicalKey);
                if (value == "Cache failed") deferredFailures.Add(identity.CanonicalKey);
            }
            Notify();
        }
        private void Notify() { var handler = Changed; if (handler != null) foreach (Action subscriber in handler.GetInvocationList()) try { subscriber(); } catch { } }
        private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException("CachePrefetchCoordinator"); }
        public void Dispose()
        {
            List<CancellationTokenSource> stops;
            lock (sync) { if (disposed) return; disposed = true; stops = CancelLocked(true); }
            CancelOutsideLock(stops);
            try { store.SetCurrentResults(Enumerable.Empty<AudioCacheIdentity>()); } catch (InvalidOperationException) { }
        }
    }
}
