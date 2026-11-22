// YRT-GPT. Persist cache folder changes only after a verified relocation is prepared.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private AudioCacheRuntime CreateReplacementCacheRuntime(AudioCacheStore store, string prefetchMode, string[] deferredFailures)
        {
            var runtime = new AudioCacheRuntime { Store = store };
            try
            {
                runtime.Server = new CachePlaybackServer();
                runtime.Prefetch = new CachePrefetchCoordinator(store, service.GetPlaybackResolutionAsync);
                runtime.Prefetch.MaximumConcurrentTransfers = CachePrefetchConcurrency(prefetchMode);
                runtime.Prefetch.Pause();
                runtime.Prefetch.RestoreDeferredFailures(deferredFailures);
                runtime.Prefetch.Changed += RequestAudioCacheSnapshot;
                return runtime;
            }
            catch
            {
                if (runtime.Prefetch != null) runtime.Prefetch.Dispose();
                if (runtime.Server != null) runtime.Server.Dispose();
                throw;
            }
        }
        private Task ApplyCacheSettingsAsync(AudioCacheRuntime current, string chosenRoot, int days, long bytes)
        { return ApplyCacheSettingsAndSpeedAsync(current, chosenRoot, days, bytes, cachePrefetchMode); }

        private async Task ApplyCacheSettingsAndSpeedAsync(AudioCacheRuntime current, string chosenRoot, int days, long bytes, string prefetchMode)
        {
            string chosenMode = NormalizeCachePrefetchMode(prefetchMode);
            string candidate = Path.GetFullPath(chosenRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string existing = String.IsNullOrWhiteSpace(audioCacheRoot) ? "" : Path.GetFullPath(audioCacheRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string priorSetting = selectedCacheDirectory;
            int priorDays = cacheRetentionDays; long priorBytes = cacheLimitBytes;
            string priorMode = cachePrefetchMode;
            if (String.Equals(candidate, existing, StringComparison.OrdinalIgnoreCase) && current != null)
            {
                bool persisted = false;
                try
                {
                    cacheRetentionDays = days; cacheLimitBytes = bytes; cachePrefetchMode = chosenMode;
                    if (!SaveSettings()) throw new IOException(I18n.T("Could not save the cache settings."));
                    persisted = true;
                    await Task.Run(delegate { current.Store.SetPolicy(days, bytes); current.Store.CleanupExpired(DateTime.UtcNow); });
                    current.Prefetch.MaximumConcurrentTransfers = CachePrefetchConcurrency(chosenMode);
                }
                catch
                {
                    cacheRetentionDays = priorDays; cacheLimitBytes = priorBytes; cachePrefetchMode = priorMode;
                    current.Prefetch.MaximumConcurrentTransfers = CachePrefetchConcurrency(priorMode);
                    if (persisted)
                    {
                        try { current.Store.SetPolicy(priorDays, priorBytes); } catch { }
                        SaveSettings();
                    }
                    throw;
                }
                return;
            }
            PauseAudioPrefetch();
            if (current != null) await current.Prefetch.PauseAsync(audioCacheLifetime.Token);
            string[] deferredFailures = current == null ? new string[0] : current.Prefetch.SnapshotDeferredFailures();
            player.Stop(); ReleaseCachedPlayback();
            DateTime waitUntil = DateTime.UtcNow.AddSeconds(10);
            while (current != null)
            {
                CacheUsageInfo usage = await Task.Run(() => current.Store.GetUsage());
                if (usage.ActiveLeases == 0 && usage.ActiveWriters == 0 && Interlocked.CompareExchange(ref audioCacheMaintenanceRunning, 0, 0) == 0) break;
                if (DateTime.UtcNow >= waitUntil) throw new IOException(I18n.T("Wait for the current audio task before changing its cache folder."));
                await Task.Delay(100, audioCacheLifetime.Token);
            }
            AudioCacheRuntime replacement = null;
            bool oldFilesRemain = false;
            try
            {
                if (current == null)
                {
                    AudioCacheStore store = await Task.Run(() => new AudioCacheStore(candidate, days, bytes));
                    try { replacement = CreateReplacementCacheRuntime(store, chosenMode, deferredFailures); }
                    catch { store.Dispose(); throw; }
                    selectedCacheDirectory = candidate; cacheRetentionDays = days; cacheLimitBytes = bytes; cachePrefetchMode = chosenMode;
                    if (!SaveSettings()) throw new IOException(I18n.T("Could not save the cache settings."));
                }
                else
                {
                    using (CacheRelocation move = await CacheRelocation.PrepareAsync(current.Store, candidate, audioCacheLifetime.Token))
                    {
                        replacement = CreateReplacementCacheRuntime(move.DestinationStore, chosenMode, deferredFailures);
                        selectedCacheDirectory = candidate; cacheRetentionDays = days; cacheLimitBytes = bytes; cachePrefetchMode = chosenMode;
                        if (!SaveSettings()) throw new IOException(I18n.T("Could not save the cache settings."));
                        replacement.Store = move.Commit();
                        oldFilesRemain = !move.SourceCleanupComplete;
                    }
                }
                lock (audioCacheSync) { audioCacheRuntime = replacement; audioCacheRoot = candidate; audioCacheErrorKey = null; }
                AudioCacheRuntime active = replacement;
                service.OpenCachedYouTubeAudio = item => OpenCachedYouTubeAudio(active, item);
                audioCacheInitialization = Task.FromResult(active);
                replacement = null;
                if (current != null) { current.Prefetch.Changed -= RequestAudioCacheSnapshot; current.Dispose(); }
                MusicItem[] visible;
                lock (audioCacheSync) visible = audioCacheUiItems;
                await Task.Run(delegate
                {
                    active.Store.SetCurrentResults(visible.Select(AudioSources.Identity));
                    active.Store.SetPolicy(days, bytes); active.Store.CleanupExpired(DateTime.UtcNow);
                });
                if (oldFilesRemain) SetStatus("Cache folder changed; some old files are still in use.", false);
                QueueAudioPrefetch();
            }
            catch
            {
                if (replacement != null)
                {
                    try { replacement.Prefetch.Changed -= RequestAudioCacheSnapshot; replacement.Dispose(); } catch { }
                    selectedCacheDirectory = priorSetting; cacheRetentionDays = priorDays; cacheLimitBytes = priorBytes; cachePrefetchMode = priorMode; SaveSettings();
                }
                throw;
            }
        }
    }
}
