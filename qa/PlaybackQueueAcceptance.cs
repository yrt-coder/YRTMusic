// YRT-GPT. Exercise the compiled queue and player with isolated, owned audio.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]

internal static class PlaybackQueueAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<object> Checks = new List<object>();
    private static string output, error;
    private static MainForm form;
    private static CancellationToken openingToken;
    private static int transportCalls;

    [STAThread]
    private static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        string application = typeof(MainForm).Assembly.Location;
        string before = Hash(application);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { Fail(e.Exception); Call("RequestExit"); };
        string data = Path.Combine(output, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), new JavaScriptSerializer().Serialize(new
        {
            Language = "en", Volume = 0, CacheDirectory = Path.Combine(output, "Cache"), ThemeMode = "Light"
        }));
        try
        {
            Execute(data, TestQueueAsync);
            if (error == null) Execute(data, TestRestoredQueueAsync);
            if (error == null) TestDamagedQueue();
        }
        catch (Exception failure) { Fail(failure); }
        string after = Hash(application);
        bool passed = error == null && before == after;
        File.WriteAllText(Path.Combine(output, "PlaybackQueueAcceptance.json"), new JavaScriptSerializer().Serialize(new
        {
            schemaVersion = 1, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            applicationSha256 = before, applicationSha256After = after, executionScope = "WindowsHostOffscreen",
            fixtureOnly = true, passed = passed, error = error, checks = Checks, checkedAtUtc = DateTime.UtcNow.ToString("o")
        }));
        Console.WriteLine("Queue checks " + Checks.Count + ", passed: " + passed);
        return passed ? 0 : 1;
    }

    private static void Execute(string data, Func<Task> tests)
    {
        ConstructorInfo constructor = typeof(MainForm).GetConstructor(Hidden, null, new[]
        {
            typeof(string), typeof(string), typeof(Func<PreviewResolution, CancellationToken, Task<AudioResponse>>)
        }, null);
        using (form = (MainForm)constructor.Invoke(new object[] { data, Path.Combine(output, "Downloads"),
            (Func<PreviewResolution, CancellationToken, Task<AudioResponse>>)DelayedFixtureAsync }))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.ShowInTaskbar = false;
            form.Location = new Point(-32000, -32000);
            form.Opacity = 0;
            Field<Label>("status").TextChanged += delegate
            {
                File.AppendAllText(Path.Combine(output, "Status.txt"), Field<Label>("status").Text + Environment.NewLine);
            };
            form.Shown += async delegate
            {
                try { await tests(); }
                catch (Exception failure) { Fail(failure); }
                finally { if (!form.IsDisposed) Call("RequestExit"); }
            };
            Application.Run(form);
        }
    }

    private static async Task TestQueueAsync()
    {
        await (Task)Field<object>("audioCacheInitialization");
        MusicItem a = MakeWav("A", 16), b = MakeWav("B", 16), c = MakeWav("C", 16), d = MakeWav("D", 16);
        Button open = Field<Button>("queueButton");
        open.PerformClick();
        DataGridView grid = Field<DataGridView>("playbackQueueGrid");
        Check("Bottom queue button opens the right-side queue panel", grid.Visible && grid.Parent.Parent.Dock == DockStyle.Right);
        Check("Empty queue has no playable row or standalone play button", grid.RowCount == 0 &&
            form.Controls.Find("PlayQueuedTrack", true).Length == 0);
        Call("QueueTracks", new[] { a, b, c }, false);
        Check("Append keeps order and does not start playback", Names() == "ABC" && CurrentIndex == -1 && grid.RowCount == 3);
        grid.CurrentCell = grid[0, 2];
        Field<Button>("playbackQueueUp").PerformClick();
        Check("Move up reorders the selected queue row", Names() == "ACB" && grid.CurrentCell.RowIndex == 1);
        Field<Button>("playbackQueueDown").PerformClick();
        Check("Move down reorders it back", Names() == "ABC");
        grid.CurrentCell = grid[0, 1];
        var cover = new DataGridViewCellMouseEventArgs(0, 1, (int)Math.Round(grid.DeviceDpi / 96d * 13),
            grid.Rows[1].Height / 2, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        typeof(DataGridView).GetMethod("OnCellMouseClick", Hidden).Invoke(grid, new object[] { cover });
        Check("Clicking the queue cover opens the real local track", await Playing("B"), DescribePlayback());
        Check("Current row is highlighted and named for accessibility", CurrentIndex == 1 && Convert.ToString(grid[0, 1].Value).StartsWith("Current track: B"));
        Call("QueueTracks", new[] { d }, true);
        Check("Play next inserts after the current track", Names() == "ABDC");
        await (Task)Call("RemovePlaybackQueueTrackAsync", 1);
        Check("Removing active row starts its replacement immediately", Names() == "ADC" && CurrentIndex == 1 && await Playing("D"));
        await (Task)Call("RemovePlaybackQueueTrackAsync", 0);
        Check("Removing an earlier row leaves current audio and fixes its index", Names() == "DC" && CurrentIndex == 0 && IsPlaying("D"));
        await (Task)Call("PlayQueueIndexAsync", 1);
        Check("Direct queue play preserves the current queue", Names() == "DC" && await Playing("C"));
        await (Task)Call("RemovePlaybackQueueTrackAsync", 1);
        Check("Removing active tail in order mode stops", Names() == "D" && CurrentIndex == -1 && await Stopped());

        ResetQueue(a, b);
        Mode("RepeatOne");
        await (Task)Call("PlayQueueIndexAsync", 1);
        Check("Repeat one is enabled before tail removal", await Playing("B") && Snapshot.RepeatOne);
        await (Task)Call("RemovePlaybackQueueTrackAsync", 1);
        Check("Removing active tail in repeat-one stops instead of replaying the removed song",
            Names() == "A" && CurrentIndex == -1 && await Stopped());
        ResetQueue(a, b);
        Mode("RepeatList");
        await (Task)Call("PlayQueueIndexAsync", 1);
        Check("Repeat-list tail starts", await Playing("B"));
        await (Task)Call("RemovePlaybackQueueTrackAsync", 1);
        Check("Removing repeat-list tail wraps to first remaining song", Names() == "A" && CurrentIndex == 0 && await Playing("A"));
        await (Task)Call("RemovePlaybackQueueTrackAsync", 0);
        Check("Removing the only active song stops in repeat-list mode", Names() == "" && CurrentIndex == -1 && await Stopped());

        ResetQueue(a, a);
        Mode("Order");
        await (Task)Call("PlayQueueIndexAsync", 0);
        Check("First duplicate occurrence plays", await Playing("A"));
        long priorGeneration = Snapshot.Generation;
        await (Task)Call("NavigatePlaybackAsync", 1);
        Check("Manual next opens a new playback for the duplicate queue entry",
            CurrentIndex == 1 && await Until(() => IsPlaying("A") && Snapshot.Generation > priorGeneration, 8000));
        long terminalGeneration = Snapshot.Generation;
        await (Task)Call("PlayQueueIndexAsync", 0);
        Check("Direct selection starts the first duplicate again",
            CurrentIndex == 0 && await Until(() => IsPlaying("A") && Snapshot.Generation > terminalGeneration, 8000));

        ResetQueue(a, b, c);
        Mode("Shuffle");
        await (Task)Call("PlayQueueIndexAsync", 2);
        Check("Shuffle tail is playing", await Playing("C"));
        Call("QueueTracks", new[] { d }, true);
        await (Task)Call("NavigatePlaybackAsync", 1);
        Check("Explicit Play next has priority in Shuffle", Names() == "ABCD" && await Playing("D"));
        await (Task)Call("RemovePlaybackQueueTrackAsync", 3);
        Check("Removing the active Shuffle tail advances to an existing song", Names() == "ABC" &&
            await Until(() => new[] { "A", "B", "C" }.Any(IsPlaying), 8000));

        Mode("RepeatOne");
        // Shuffle may already be playing B, in which case a click is a pause.
        Call("StopPreview");
        Call("ShowLibraryPage", "Search");
        MusicItem[] list = { a, b, c };
        Call("ClearSearchRows");
        Call("AppendSearchRows", new object[] { list });
        await (Task)Call("PlayExplicitSequentialItemAsync", b);
        Check("Point play in a displayed list loads its order and current position",
            Names() == "ABC" && CurrentIndex == 1 && await Playing("B"));
        Call("QueueTracks", new[] { d }, true);
        int repeatedIndex = (int)Call("MovePlaybackIndex", 1, true, false);
        Check("Repeat-one automatic selection still returns its current row ahead of Play next",
            repeatedIndex == CurrentIndex && Names() == "ABDC");
        Mode("Shuffle");
        await (Task)Call("NavigatePlaybackAsync", 1);
        Check("Switching to Shuffle still preserves explicit next priority", await Playing("D"));

        MusicItem waiting = AudioSources.CreateDirectItem("https://queue-test.invalid/owned.wav", "Slow", "YRT-GPT");
        ResetQueue(waiting, a);
        Mode("Order");
        Task old = (Task)Call("PlayQueueIndexAsync", 0);
        Check("A first queue track can still be opening", await Until(() => Field<bool>("openingPreview") && transportCalls > 0, 5000));
        await (Task)Call("RemovePlaybackQueueTrackAsync", 0);
        Check("Removing a track in flight cancels its old foreground transport", await Until(() => openingToken.IsCancellationRequested, 4000));
        await old;
        Check("Canceled open cannot overwrite replacement playback", Names() == "A" && await Playing("A"));
        await Task.Delay(300);
        Check("Replacement playback survives older completion", IsPlaying("A"));

        ResetQueue(a, b, c);
        Mode("Shuffle");
        await (Task)Call("PlayQueueIndexAsync", 1);
        Check("Saved cursor test starts B", await Playing("B"));
        Call("QueueTracks", new[] { d }, true);
        Call("MovePlaybackQueueTrack", 0, 1);
        Check("Queue persists order and pending priority with a moved current index", Names() == "BADC" && CurrentIndex == 0);
        Call("StopPreview");
        Check("Stopping retains playback queue", Names() == "BADC" && CurrentIndex == 0);
        Field<Button>("playbackQueueClose").PerformClick();
        Check("Queue close button hides only the side panel", !grid.Visible && Names() == "BADC");
    }

    private static async Task TestRestoredQueueAsync()
    {
        Check("Restart restores queue, current cursor and playback mode without autoplay",
            Names() == "BADC" && CurrentIndex == 0 && (Snapshot.State == "Idle" || Snapshot.State == "Stopped") &&
            Field<object>("playbackMode").ToString() == "Shuffle");
        await (Task)Call("PlayRetainedQueueAsync");
        Check("Restored queue starts its selected local track", await Playing("B"));
        await (Task)Call("NavigatePlaybackAsync", 1);
        Check("Restart also restores pending Play next in Shuffle", await Playing("D"));
    }

    private static void TestDamagedQueue()
    {
        string directory = Path.Combine(output, "Damaged");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "playback-queue.json");
        File.WriteAllText(file, "{\"SchemaVersion\":1,\"CurrentIndex\":8,\"Tracks\":[],\"PlayNext\":[]}");
        string before = Hash(file);
        Type store = typeof(MainForm).Assembly.GetType("YrtMusic.PlaybackQueueStore", true);
        using (var instance = (IDisposable)Activator.CreateInstance(store, Hidden, null, new object[] { directory }, null))
        {
            object restored = store.GetMethod("Read", Hidden).Invoke(instance, null);
            store.GetMethod("Save", Hidden).Invoke(instance, new[] { restored });
            Check("Invalid saved queue is preserved and does not prevent startup", before == Hash(file) &&
                (int)restored.GetType().GetProperty("CurrentIndex").GetValue(restored, null) == -1);
        }
    }

    private static async Task<AudioResponse> DelayedFixtureAsync(PreviewResolution source, CancellationToken token)
    {
        if (source.Url != "https://queue-test.invalid/owned.wav") throw new InvalidOperationException("Unexpected fixture URL.");
        if (Interlocked.Increment(ref transportCalls) == 1) openingToken = token;
        await Task.Delay(Timeout.Infinite, token);
        throw new InvalidOperationException("Expected the removed track to be cancelled.");
    }

    private static void ResetQueue(params MusicItem[] tracks)
    {
        Call("StopPreview");
        Call("InvalidateSequentialPlayback", true);
        Call("QueueTracks", tracks, false);
    }

    private static MusicItem MakeWav(string title, int seconds)
    {
        string path = Path.Combine(output, title + ".wav");
        const int rate = 16000;
        int samples = rate * seconds;
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples * 2);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(rate);
            writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples * 2);
            for (int i = 0; i < samples; i++) writer.Write((short)(Math.Sin(i * 0.18) * 1500));
        }
        return Field<LibraryStore>("library").ImportFile(path, title, "YRT-GPT").ToMusicItem();
    }

    private static void Mode(string value)
    {
        Type type = typeof(MainForm).GetNestedType("PlaybackMode", BindingFlags.NonPublic);
        Call("SetPlaybackMode", Enum.Parse(type, value));
    }

    private static int CurrentIndex { get { return Field<int>("sequentialIndex"); } }
    private static PlaybackSnapshot Snapshot { get { return Field<PlaybackSnapshot>("playback"); } }
    private static string Names() { return String.Concat(Field<List<MusicItem>>("sequentialQueue").Select(item => item.Title)); }
    private static bool IsPlaying(string title)
    {
        return Snapshot != null && Snapshot.Title == title + " · YRT-GPT" && Snapshot.State == "Playing" && Snapshot.PositionSeconds > 0.25;
    }
    private static Task<bool> Playing(string title) { return Until(() => IsPlaying(title), 8000); }
    private static Task<bool> Stopped() { return Until(() => Snapshot.State == "Stopped", 3500); }
    private static async Task<bool> Until(Func<bool> condition, int timeout)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeout && !condition()) await Task.Delay(25);
        return condition();
    }

    private static object DescribePlayback()
    {
        return new { state = Snapshot.State, title = Snapshot.Title, progress = Snapshot.PositionSeconds,
            error = Snapshot.Error, current = CurrentIndex, history = Field<StringBuilder>("history").ToString() };
    }
    private static void Check(string name, bool passed, object detail = null)
    {
        Checks.Add(new { name = name, passed = passed, detail = detail });
        File.AppendAllText(Path.Combine(output, "Progress.txt"), (passed ? "PASS " : "FAIL ") + name + Environment.NewLine);
        if (!passed) throw new InvalidOperationException(name);
    }
    private static void Fail(Exception failure) { if (error == null) error = failure.ToString(); }
    private static T Field<T>(string name) { return (T)typeof(MainForm).GetField(name, Hidden).GetValue(form); }
    private static object Call(string name, params object[] args)
    {
        try { return typeof(MainForm).GetMethod(name, Hidden).Invoke(form, args); }
        catch (TargetInvocationException failure) { throw failure.InnerException ?? failure; }
    }
    private static string Hash(string path)
    {
        using (Stream file = File.OpenRead(path))
        using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }
}
