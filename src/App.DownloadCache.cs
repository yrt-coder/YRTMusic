// YRT-GPT. Foreground downloads consume cache leases without another website request.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private string selectedCacheDirectory;
        private async Task<DownloadAudioSource> AcquireDownloadAudioAsync(MusicItem item, CancellationToken token, Action<long, long> progress)
        {
            string local = FindLibraryAudio(item);
            if (!String.IsNullOrWhiteSpace(local) && item.ProviderId == "local")
            {
                FileStream pin = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
                return new DownloadAudioSource(() => new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read), pin.Length, LocalAudioMime(local), pin.Dispose);
            }
            if (item.ProviderId == "local") throw new FileNotFoundException(I18n.T("Local audio file is missing."));
            AudioCacheRuntime runtime = await WaitForAudioCacheAsync(token).ConfigureAwait(false);
            AudioCacheIdentity identity = AudioSources.Identity(item);
            if (runtime != null)
            {
                runtime.Prefetch.Hold(identity);
                try
                {
                    AudioCacheReadLease hit;
                    if (runtime.Store.TryAcquire(identity, out hit))
                        return new DownloadAudioSource(hit, () => runtime.Prefetch.ReleaseHold(identity));
                    if (!String.IsNullOrWhiteSpace(local))
                    {
                        runtime.Prefetch.ReleaseHold(identity);
                        FileStream pin = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
                        return new DownloadAudioSource(() => new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read), pin.Length, LocalAudioMime(local), pin.Dispose);
                    }
                    runtime.Prefetch.RetryOnManualDownload(identity);
                    service.InvalidatePreviewUrl(item);
                    PreviewResolution source = await service.GetPreviewResolutionAsync(item, token).ConfigureAwait(false);
                    using (AudioResponse audio = await AudioSources.OpenResolvedAsync(source, token).ConfigureAwait(false))
                        await StoreDownloadAudioAsync(runtime.Store, identity, item, audio.MimeType, audio.Length, audio.Stream, token, progress).ConfigureAwait(false);
                    if (!runtime.Store.TryAcquire(identity, out hit)) throw new IOException(I18n.T("This audio could not be opened. Please retry."));
                    return new DownloadAudioSource(hit, () => runtime.Prefetch.ReleaseHold(identity));
                }
                catch (CacheCapacityException)
                { runtime.Prefetch.ReleaseHold(identity); }
                catch { runtime.Prefetch.ReleaseHold(identity); throw; }
            }
            if (!String.IsNullOrWhiteSpace(local))
            {
                FileStream pin = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
                return new DownloadAudioSource(() => new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read), pin.Length, LocalAudioMime(local), pin.Dispose);
            }
            return await AcquireTemporaryDownloadAudioAsync(item, identity, token, progress).ConfigureAwait(false);
        }

        private async Task<DownloadAudioSource> AcquireTemporaryDownloadAudioAsync(MusicItem item, AudioCacheIdentity identity, CancellationToken token, Action<long, long> progress)
        {
            string parent = Path.GetFullPath(Path.Combine(dataDir, "temporary-audio"));
            string root = Path.GetFullPath(Path.Combine(parent, Guid.NewGuid().ToString("N")));
            if (!root.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid temporary audio directory.");
            AudioCacheStore temporary = null;
            try
            {
                temporary = new AudioCacheStore(root, 0, 0);
                service.InvalidatePreviewUrl(item);
                PreviewResolution source = await service.GetPreviewResolutionAsync(item, token).ConfigureAwait(false);
                using (AudioResponse audio = await AudioSources.OpenResolvedAsync(source, token).ConfigureAwait(false))
                    await StoreDownloadAudioAsync(temporary, identity, item, audio.MimeType, audio.Length, audio.Stream, token, progress).ConfigureAwait(false);
                AudioCacheReadLease lease;
                if (!temporary.TryAcquire(identity, out lease)) throw new IOException(I18n.T("This audio could not be opened. Please retry."));
                AudioCacheStore owned = temporary; temporary = null;
                return new DownloadAudioSource(lease, delegate { try { owned.Dispose(); } finally { DeleteOwnedTemporaryAudio(root, parent); } });
            }
            finally { if (temporary != null) { temporary.Dispose(); DeleteOwnedTemporaryAudio(root, parent); } }
        }
        private static Task<AudioCacheEntryInfo> StoreDownloadAudioAsync(AudioCacheStore store, AudioCacheIdentity identity,
            MusicItem item, string mime, long? length, Stream body, CancellationToken token, Action<long, long> progress = null)
        {
            return store.StoreAsync(new CacheWriteMetadata(identity, item.Title, item.Artist, mime) { ExpectedLength = length }, body, token, progress);
        }

        private static void DeleteOwnedTemporaryAudio(string root, string parent)
        {
            try
            {
                string actual = Path.GetFullPath(root), prefix = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!actual.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(actual)) return;
                if ((File.GetAttributes(actual) & FileAttributes.ReparsePoint) != 0) return;
                foreach (string path in Directory.GetFileSystemEntries(actual, "*", SearchOption.AllDirectories))
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                Directory.Delete(actual, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
