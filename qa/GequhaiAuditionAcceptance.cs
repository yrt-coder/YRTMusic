// YRT-GPT. Exercises the foreground same-song audition fallback through the window and player.
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YrtMusic;

internal static partial class ProgressivePlaybackAcceptance
{
    private const string AuditionLoading = "Online audio is unavailable. Downloading the audition…";

    private static async Task VerifyGequhaiAuditionAsync()
    {
        var resolver = Field<MusicService>(form, "service");
        Type serviceType = typeof(MusicService);
        FieldInfo onlineFixture = serviceType.GetField("GequhaiPlayerFixtureResolver", HiddenInstance);
        FieldInfo auditionFixture = serviceType.GetField("GequhaiAuditionFixtureResolver", HiddenInstance);
        Check("Candidate has same-song online and audition resolver seams for this controlled fixture",
            onlineFixture != null && auditionFixture != null, null);
        Type unavailableType = serviceType.Assembly.GetType("YrtMusic.GequhaiPlayerAudioUnavailableException");
        Check("Missing online audio has its own typed outcome",
            unavailableType != null && typeof(Exception).IsAssignableFrom(unavailableType), null);

        var regular = CreateGequhaiFixture("910001", "Online track");
        var selected = CreateGequhaiFixture("910002", "Fallback track");
        var unavailable = CreateGequhaiFixture("910003", "Unavailable track");
        var cancelled = CreateGequhaiFixture("910004", "Cancelled track");
        var restrained = CreateGequhaiFixture("910005", "Site restricted track");
        var overflow = CreateGequhaiFixture("910006", "Overflow track");
        var rejected = CreateGequhaiFixture("910007", "Rejected source track");
        int auditionCalls = 0;
        onlineFixture.SetValue(resolver, (Func<MusicItem, CancellationToken, Task<PreviewResolution>>)((item, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (item.SourcePage == regular.SourcePage) return Task.FromResult(OwnedGequhaiResolution("auditionOnline"));
            if (item.SourcePage == restrained.SourcePage)
                throw new GequhaiSiteAttentionException("Owned verification fixture", GequhaiAttentionKind.HumanVerification, null);
            if (item.SourcePage == rejected.SourcePage) throw new InvalidDataException("Owned address rejection fixture");
            throw (Exception)Activator.CreateInstance(unavailableType, true);
        }));
        auditionFixture.SetValue(resolver, (Func<MusicItem, CancellationToken, Task<PreviewResolution>>)((item, token) =>
        {
            token.ThrowIfCancellationRequested();
            auditionCalls++;
            string target = item.SourcePage == selected.SourcePage ? "auditionSuccess" :
                item.SourcePage == cancelled.SourcePage ? "auditionCancel" :
                item.SourcePage == overflow.SourcePage ? "auditionOverflow" :
                item.SourcePage == unavailable.SourcePage ? "auditionFailed" : null;
            if (target == null) throw new InvalidOperationException("Unexpected audition for " + item.Title);
            return Task.FromResult(OwnedGequhaiResolution(target));
        }));

        var runtime = Field<object>(form, "audioCacheRuntime");
        var store = Field<AudioCacheStore>(runtime, "Store");
        var status = Field<Label>(form, "status");
        var artist = Field<Label>(form, "playerArtist");

        await Until(() => !Field<bool>(form, "libraryOperation"), 5000);
        Call("ShowLibraryPage", "Search");
        Check("Search workspace is visible for fallback status", Field<string>(form, "libraryPage") == "Search", null);
        string onlineFailure = await (Task<string>)Call("PlayWithAudioCacheAsync", regular);
        Check("Regular online playback does not resolve audition audio", Current.State == "Playing" &&
            auditionCalls == 0 && !artist.Text.Contains("Audition"), onlineFailure ?? Current.State);
        Call("StopPreview");

        var pending = (Task<string>)Call("PlayWithAudioCacheAsync", selected);
        Check("The audition request uses a grey loading status while downloading",
            await Until(() => server.Requested("auditionSuccess").Length == 1 &&
                Field<string>(form, "statusKey") == AuditionLoading, 2500) &&
                Equals(status.Tag, "muted") && status.Visible, status.Text + " | " + status.Tag + " | visible=" + status.Visible + " | requests=" + server.Requested("auditionSuccess").Length);
        await Task.Delay(300);
        Check("The engine waits until the entire audition is transferred",
            !pending.IsCompleted && Current.State != "Playing", Current.State);
        server.ReleaseTail("auditionSuccess");
        Check("The verified full audition plays with the audition marker", await pending == null &&
            Current.State == "Playing" && artist.Text.StartsWith("Audition"), artist.Text);
        var normal = AudioSources.Identity(selected);
        var alternate = new AudioCacheIdentity(normal.ProviderId, normal.TrackId, "audition-download-v1");
        Check("Only the audition cache variant is populated", CachedLength(store, normal) == 0 &&
            CachedLength(store, alternate) > 0, CachedLength(store, alternate));
        Call("StopPreview");
        Check("Replaying after an online miss reuses the separate audition cache",
            await (Task<string>)Call("PlayWithAudioCacheAsync", selected) == null && auditionCalls == 1 &&
            server.Requested("auditionSuccess").Length == 1, auditionCalls);
        Call("StopPreview");

        string denied = await (Task<string>)Call("PlayWithAudioCacheAsync", restrained);
        Check("Verification continues on the original error path", denied == "Owned verification fixture" &&
            auditionCalls == 1, denied);
        string rejectedReason = await (Task<string>)Call("PlayWithAudioCacheAsync", rejected);
        Check("Address rejection cannot trigger audition fallback", rejectedReason == "Owned address rejection fixture" &&
            auditionCalls == 1, rejectedReason);

        pending = (Task<string>)Call("PlayWithAudioCacheAsync", cancelled);
        Check("Cancellation test begins while the fallback transfer is still incomplete",
            await Until(() => server.Requested("auditionCancel").Length == 1 &&
                Field<string>(form, "statusKey") == AuditionLoading, 2500), status.Text);
        var replacement = (Task<string>)Call("PlayWithAudioCacheAsync", regular);
        server.ReleaseTail("auditionCancel");
        Check("Changing tracks cancels the old audition without a red error or stale marker",
            await pending == null && await replacement == null && Current.State == "Playing" &&
            !Equals(status.Tag, "statusError") && !artist.Text.Contains("Audition"), artist.Text);
        Call("StopPreview");

        store.SetPolicy(30, 32768);
        Check("Cache capacity overflow plays a chunked audition from one temporary download",
            await (Task<string>)Call("PlayWithAudioCacheAsync", overflow) == null &&
            Current.State == "Playing" && artist.Text.StartsWith("Audition") &&
            server.Requested("auditionOverflow").Length == 1, artist.Text);
        Check("Completed chunked temporary playback exposes the full seekable timeline",
            Current.CanSeek && Current.DurationSeconds.GetValueOrDefault() >= 19, Current.DurationSeconds);
        var overflowKey = AudioSources.Identity(overflow);
        Check("Capacity overflow leaves no persistent audition file", CachedLength(store,
            new AudioCacheIdentity(overflowKey.ProviderId, overflowKey.TrackId, "audition-download-v1")) == 0, null);
        Call("StopPreview");
        store.SetPolicy(30, 0);

        Call("ShowLibraryPage", "Search");
        var items = Field<BindingList<MusicItem>>(form, "items");
        items.Clear();
        items.Add(unavailable);
        items.Add(regular);
        await (Task)Call("PlayExplicitSequentialItemAsync", unavailable);
        Check("Both attempts failing emits one red skip and advances the same queue",
            await Until(() => Current.State == "Playing" && Field<MusicItem>(form, "currentTrack").Title == regular.Title, 7500) &&
            Equals(status.Tag, "statusError") && status.Text.Contains(unavailable.Title) &&
            status.Text.Contains("audition audio") && server.Requested("auditionFailed").Length == 1, status.Text);
        Check("Playback-only fallback creates no exported downloads",
            !Directory.Exists(Path.Combine(output, "Downloads")) ||
            !Directory.EnumerateFiles(Path.Combine(output, "Downloads"), "*", SearchOption.AllDirectories).Any(), null);
        Call("StopPreview");
    }

    private static MusicItem CreateGequhaiFixture(string id, string title)
    {
        return new MusicItem { SourcePage = "https://www.gequhai.com/play/" + id, Title = title,
            Artist = "Owned fixture", State = "Ready" };
    }

    private static PreviewResolution OwnedGequhaiResolution(string route)
    {
        var result = new PreviewResolution();
        typeof(PreviewResolution).GetProperty("Url").SetValue(result, server.Track(route, "Selected"), null);
        return result;
    }
}
