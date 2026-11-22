// YRT-GPT. Resolve the public song player's audio independently of the download controls.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal sealed class GequhaiPlayerAudioUnavailableException : Exception
    {
        internal GequhaiPlayerAudioUnavailableException()
            : base(I18n.T("This song currently has no available public player audio.")) { }
    }

    public sealed partial class MusicService
    {
        internal volatile string PlaybackLyricsCacheRoot;
        internal Func<MusicItem, CancellationToken, Task<PreviewResolution>> GequhaiPlayerFixtureResolver;
        internal Func<MusicItem, CancellationToken, Task<PreviewResolution>> GequhaiAuditionFixtureResolver;
        internal Task<PreviewResolution> GetPlaybackResolutionAsync(MusicItem item, CancellationToken token)
        {
            return AudioSources.IsGequhai(item)
                ? GetGequhaiPlayerResolutionAsync(item, token)
                : GetPreviewResolutionAsync(item, token);
        }

        internal void InvalidatePlaybackResolution(MusicItem item)
        {
            string id, source;
            if (item != null && SearchCollector.TrySongUrl(item.SourcePage, out id, out source))
                memoryCache.InvalidatePreview("player:" + source);
            else InvalidatePreviewUrl(item);
        }

        internal async Task<PreviewResolution> GetGequhaiPlayerResolutionAsync(MusicItem item, CancellationToken token)
        {
            string id, source;
            if (item == null || !SearchCollector.TrySongUrl(item.SourcePage, out id, out source))
                throw new InvalidDataException(I18n.T("This song has no valid source page. Search again."));

            token.ThrowIfCancellationRequested();
            if (GequhaiPlayerFixtureResolver != null) return await GequhaiPlayerFixtureResolver(item, token).ConfigureAwait(false);

            string cacheKey = "player:" + source;
            string recent;
            token.ThrowIfCancellationRequested();
            if (memoryCache.TryPreview(cacheKey, out recent)) return GequhaiPlayerResolution(recent, true);

            await operation.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (memoryCache.TryPreview(cacheKey, out recent)) return GequhaiPlayerResolution(recent, true);
                await EnsureBrowserAsync(token).ConfigureAwait(false);
                string resolved = await gequhaiRequests.ExecutePreviewAsync(ct => ResolveGequhaiPlayerOnceAsync(item, id, source, ct), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                memoryCache.PutPreview(cacheKey, resolved);
                return GequhaiPlayerResolution(resolved, false);
            }
            finally { operation.Release(); }
        }

        internal async Task<PreviewResolution> GetGequhaiAuditionResolutionAsync(MusicItem item, CancellationToken token)
        {
            string id, source;
            if (item == null || !SearchCollector.TrySongUrl(item.SourcePage, out id, out source))
                throw new InvalidDataException(I18n.T("This song has no valid source page. Search again."));

            token.ThrowIfCancellationRequested();
            if (GequhaiAuditionFixtureResolver != null) return await GequhaiAuditionFixtureResolver(item, token).ConfigureAwait(false);

            await operation.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await EnsureBrowserAsync(token).ConfigureAwait(false);
                string media = await ResolvePreviewUrlAsync(item, token, id, source).ConfigureAwait(false);
                return new PreviewResolution { Url = media, GequhaiAudition = true };
            }
            finally { operation.Release(); }
        }

        private static PreviewResolution GequhaiPlayerResolution(string url, bool cached)
        { return new PreviewResolution { Url = url, WasCached = cached, GequhaiPlayer = true }; }

        private async Task<string> ResolveGequhaiPlayerOnceAsync(MusicItem item, string id, string source, CancellationToken token)
        {
            await browser.NavigateAsync(source, token).ConfigureAwait(false);
            var page = await WaitPageAsync(s => GequhaiPlayerScripts.IsExpectedPage(Text(s, "url"), id), 12, token).ConfigureAwait(false);
            RememberTrackArtwork(item, Text(page, "artwork"));

            var clock = Stopwatch.StartNew();
            TimeSpan? clickSent = null;
            bool armed = false, failedMediaObserved = false, pointerDelivered = false, playerPresent = false;
            int sent = 0;
            string audio = null;
            ExceptionDispatchInfo failure = null;
            try
            {
                while (clock.Elapsed < TimeSpan.FromSeconds(8))
                {
                    token.ThrowIfCancellationRequested();
                    string lyricsRoot = PlaybackLyricsCacheRoot;
                    var snapshot = AsDict(await browser.EvaluateAsync(GequhaiPlayerScripts.Snapshot(id, PageSnapshot, lyricsRoot != null), token).ConfigureAwait(false));
                    object observed;
                    var observedPage = snapshot != null && snapshot.TryGetValue("page", out observed) ? AsDict(observed) : null;
                    CheckPage(observedPage);
                    if (!GequhaiPlayerScripts.IsExpectedPage(Text(observedPage, "url"), id))
                        throw new InvalidDataException(I18n.T("This song has no valid source page. Search again."));

                    string reportedAddress = Text(snapshot, "audio");
                    string secureAddress = GequhaiPlayerScripts.SecureAudioAddress(reportedAddress);
                    if (!String.IsNullOrWhiteSpace(reportedAddress) && secureAddress == null)
                        throw new InvalidDataException(I18n.T("The website returned an unsupported online audio address."));
                    bool mediaError = Flag(snapshot, "audioError");
                    failedMediaObserved |= mediaError || Flag(snapshot, "unselectedSource");
                    pointerDelivered |= Flag(snapshot, "delivered");
                    playerPresent = Flag(snapshot, "hasPlayer");
                    audio = mediaError ? null : secureAddress;
                    if (audio != null)
                    {
                        object lyrics;
                        if (lyricsRoot != null && snapshot.TryGetValue("lyrics", out lyrics))
                            PreloadPublishedGequhaiLyrics(lyricsRoot, id, AsDict(lyrics), token);
                        break;
                    }
                    // A successful browser command can precede or miss DOM delivery. A
                    // delivered or partial pointer sequence may already have started the site player.
                    bool missed = sent == 1 && clickSent.HasValue &&
                        clock.Elapsed - clickSent.Value >= TimeSpan.FromMilliseconds(350) &&
                        Flag(snapshot, "armed") && !Flag(snapshot, "gestureObserved") &&
                        !Flag(snapshot, "pressed") && !Flag(snapshot, "released") && !Flag(snapshot, "delivered");
                    if (Flag(snapshot, "clickable") && (sent == 0 || missed))
                    {
                        double x = Convert.ToDouble(snapshot["x"]), y = Convert.ToDouble(snapshot["y"]);
                        await browser.MovePagePointerAsync(x, y, token).ConfigureAwait(false);
                        var point = AsDict(await browser.EvaluateAsync(GequhaiPlayerScripts.Arm(id, x, y), token).ConfigureAwait(false));
                        if (Flag(point, "clickable"))
                        {
                            armed = true;
                            await browser.ClickPagePointAsync(x, y, token).ConfigureAwait(false);
                            sent++;
                            clickSent = clock.Elapsed;
                        }
                    }
                    await Task.Delay(125, token).ConfigureAwait(false);
                }
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            if (armed && browser.IsRunning) await StopGequhaiPlayerAsync(id).ConfigureAwait(false);
            if (failure != null) failure.Throw();
            token.ThrowIfCancellationRequested();
            if (audio != null) return audio;
            if (failedMediaObserved || (playerPresent && !pointerDelivered) || (sent != 0 && !pointerDelivered))
                throw new InvalidDataException(I18n.T("The website player could not open the online audio."));
            throw new GequhaiPlayerAudioUnavailableException();
        }

        private void PreloadPublishedGequhaiLyrics(string root, string id, System.Collections.Generic.Dictionary<string, object> snapshot, CancellationToken token)
        {
            if (snapshot == null) return;
            Task.Run(delegate
            {
                try
                {
                    string key = "gequhai:" + id;
                    string verified;
                    if (PlaybackLyricsCacheRoot != root || token.IsCancellationRequested ||
                        ExperimentalLyricsCache.TryRead(root, key, out verified) != null) return;
                    ExperimentalLyricsDocument document = ExperimentalLyricsClient.ReadPublishedGequhaiLyrics(snapshot, id);
                    // A published link may contain timed lyrics absent from the page text.
                    if (document != null && (document.Format == "lrc" || ExperimentalLyricsClient.PublishedGequhaiLyricsLink(snapshot) == null) &&
                        PlaybackLyricsCacheRoot == root)
                        ExperimentalLyricsCache.Write(root, key, document, token);
                }
                catch (Exception) { /* An optional lyrics result cannot delay or fail audio. */ }
            });
        }

        private async Task StopGequhaiPlayerAsync(string id)
        {
            using (var cleanup = new CancellationTokenSource(TimeSpan.FromMilliseconds(600)))
            {
                try { await browser.EvaluateAsync(GequhaiPlayerScripts.Stop(id), cleanup.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (InvalidOperationException) { }
                catch (TimeoutException) { }
            }
        }
    }
}
