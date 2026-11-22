// YRT-GPT. Download an owned, same-song audition before handing it to the playback engine.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private CachePlaybackTicket auditionPlaybackTicket;
        private const string AuditionLoadingStatus = "Online audio is unavailable. Downloading the audition…";

        private async Task PlayGequhaiAuditionAsync(MusicItem item, AudioCacheRuntime runtime,
            AudioCacheIdentity onlineIdentity, long request, CancellationToken token)
        {
            var identity = new AudioCacheIdentity(onlineIdentity.ProviderId, onlineIdentity.TrackId, "audition-download-v1");
            DownloadAudioSource audio = null;
            CachePlaybackTicket ticket = null;
            AudioCacheEntryInfo cachedEntry = null;
            try
            {
                if (runtime != null)
                {
                    audio = await Task.Run(() =>
                    {
                        AudioCacheReadLease hit;
                        return runtime.Store.TryAcquire(identity, out hit) ? new DownloadAudioSource(hit, null) : null;
                    }, token);
                }
                if (audio == null)
                {
                    token.ThrowIfCancellationRequested();
                    if (request != Interlocked.Read(ref cachedPlaybackRequest) || closing) throw new OperationCanceledException(token);
                    SetPlaybackStatus(AuditionLoadingStatus, false);
                    audio = await AcquireGequhaiAuditionAudioAsync(item, runtime, identity, token);
                }
                token.ThrowIfCancellationRequested();
                if (request != Interlocked.Read(ref cachedPlaybackRequest) || closing) throw new OperationCanceledException(token);
                cachedEntry = audio.CachedEntry;
                if (runtime == null && youtubeStreamingServer == null) youtubeStreamingServer = new CachePlaybackServer();
                CachePlaybackServer server = runtime == null ? youtubeStreamingServer : runtime.Server;
                bool useBrowser = IsBrowserAudioMime(audio.MimeType);
                ticket = useBrowser
                    ? server.RegisterForBrowser(audio.OpenRead, audio.Length, audio.MimeType, audio.Dispose)
                    : server.Register(audio.OpenRead, audio.Length, audio.MimeType, audio.Dispose);
                audio = null;
                auditionPlaybackTicket = ticket;
                await PlayRegisteredSourceAsync(item, ticket, request, useBrowser, token);
            }
            catch (Exception error)
            {
                try
                {
                    var decoderFailure = error as AudioDecoderOpeningException;
                    if (cachedEntry != null && decoderFailure != null && decoderFailure.RejectsAudio)
                        runtime.Store.RetirePlaybackEntry(cachedEntry);
                }
                finally { ReleaseSelectedCacheTicket(ticket); }
                throw;
            }
            finally
            {
                if (audio != null) audio.Dispose();
                RequestAudioCacheSnapshot();
            }
        }

        private async Task<DownloadAudioSource> AcquireGequhaiAuditionAudioAsync(MusicItem item,
            AudioCacheRuntime runtime, AudioCacheIdentity identity, CancellationToken token)
        {

            PreviewResolution source = await service.GetGequhaiAuditionResolutionAsync(item, token).ConfigureAwait(false);
            AudioResponse response = playbackAudioFixtureTransport == null
                ? await AudioSources.OpenResolvedAsync(source, token).ConfigureAwait(false)
                : await playbackAudioFixtureTransport(source, token).ConfigureAwait(false);
            ProgressiveAudioSession complete = null;
            try
            {
                // Await verified EOF before any decoder gets a playback ticket. The
                // completed spool can serve temporarily if the regular cache is full.
                complete = ProgressiveAudioSession.ForPlayback(response, token);
                response = null;
                await complete.Completion.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                long length = complete.BufferedBytes;
                if (runtime != null)
                {
                    try
                    {
                        using (Stream reader = complete.OpenRead())
                            await StoreDownloadAudioAsync(runtime.Store, identity, item, complete.MimeType,
                                length, reader, token).ConfigureAwait(false);
                        AudioCacheReadLease hit;
                        if (runtime.Store.TryAcquire(identity, out hit)) return new DownloadAudioSource(hit, null);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                var temporary = new DownloadAudioSource(complete.OpenRead, length, complete.MimeType, complete.Dispose);
                complete = null;
                return temporary;
            }
            finally
            {
                if (response != null) response.Dispose();
                if (complete != null) complete.Dispose();
            }
        }
    }
}
