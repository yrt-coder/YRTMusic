// YRT-GPT. Exercise the playlist controls in the built Windows application.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]

internal static class PlaylistWorkspaceAcceptance
{
    private static MainForm form;
    private static Exception failure;
    private static string fixtureRoot;
    private static string audioPath;
    private static readonly List<string> Checks = new List<string>();
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    [DllImport("user32.dll")] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string caption);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        string root = Path.GetFullPath(args[0]);
        fixtureRoot = root;
        Directory.CreateDirectory(root);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Open(root, CheckMainFlow);
        if (failure == null) Open(root, CheckReopened);
        bool passed = failure == null;
        File.WriteAllText(Path.Combine(root, "PlaylistWorkspaceAcceptance.json"),
            new JavaScriptSerializer().Serialize(new { passed = passed, checks = Checks, error = failure == null ? null : failure.ToString() }));
        Console.WriteLine("{0}: {1} playlist workspace checks", passed ? "PASS" : "FAIL", Checks.Count);
        if (failure != null) Console.Error.WriteLine(failure);
        return passed ? 0 : 1;
    }

    private static void Open(string root, Func<Task> check)
    {
        using (form = new MainForm(Path.Combine(root, "Data"), Path.Combine(root, "Output")))
        {
            form.Shown += async delegate
            {
                try
                {
                    await Task.Delay(400);
                    await check();
                }
                catch (Exception error) { failure = error; }
                finally { Call("RequestExit"); }
            };
            Application.Run(form);
        }
    }

    private static async Task CheckMainFlow()
    {
        Call("ChangeLanguage", "en");
        Click("SidebarPlaylist");
        Check(Field<string>("libraryPage") == "Playlist" && Find<Label>("WorkspaceHeading").Text == "Playlists",
            "Sidebar opens the playlist page in the main window");
        Check(Find<Button>("NewPlaylist").Visible && Find<Label>("PlaylistNotice").Visible,
            "An empty playlist library has a create action and an empty message");
        WithDialog("PlaylistNameWindow", dialog =>
        {
            Find<TextBox>(dialog, "PlaylistName").Text = "Acceptance Collection";
            Find<Button>(dialog, "SavePlaylistName").PerformClick();
        }, () => Click("NewPlaylist"));
        Check(Find<ComboBox>("PlaylistPicker").Text == "Acceptance Collection" && Rows().Count == 0,
            "New playlist is selected");
        WithDialog("PlaylistNameWindow", dialog =>
        {
            Find<TextBox>(dialog, "PlaylistName").Text = "Renamed Collection";
            Find<Button>(dialog, "SavePlaylistName").PerformClick();
        }, () => Click("RenamePlaylist"));
        Check(Find<ComboBox>("PlaylistPicker").Text == "Renamed Collection", "Rename updates the playlist chooser");
        Click("FavoritePlaylist");
        Click("FavoritePlaylistsTab");
        Check(Find<ComboBox>("PlaylistPicker").Text == "Renamed Collection" &&
            PlaylistCommand("FavoritePlaylist").Text == "Unfavorite playlist", "Favorites shows the same playlist");

        Click("SidebarSearch");
        MusicItem first = AudioSources.CreateDirectItem("https://example.com/first.mp3", "First", "Fixture");
        MusicItem second = AudioSources.CreateDirectItem("https://example.com/second.mp3", "Second", "Fixture");
        MusicItem third = AudioSources.CreateDirectItem("https://example.com/third.mp3", "Third", "Fixture");
        WithDialog("ChoosePlaylistWindow", dialog => Find<Button>(dialog, "ConfirmPlaylistDestination").PerformClick(),
            () => Call("AddToPlaylist", new object[] { new[] { first, second, third } }));
        Click("SidebarPlaylist");
        Check(Rows().Select(item => item.Title).SequenceEqual(new[] { "First", "Second", "Third" }), "Batch add preserves the track order");
        DataGridView grid = Field<DataGridView>("results");
        grid.CurrentCell = grid.Rows[1].Cells["Title"];
        Check(PlaylistCommand("MovePlaylistTrackUp").Enabled, "Moving keyboard focus to the second song enables Move up");
        Click("MovePlaylistTrackUp");
        Check(Rows().Select(item => item.Title).SequenceEqual(new[] { "Second", "First", "Third" }) && grid.CurrentRow.Index == 0,
            "Reordering keeps the moved song focused");
        grid.CurrentCell = grid.Rows[2].Cells["Title"];
        Click("RemovePlaylistTracks");
        Check(Rows().Select(item => item.Title).SequenceEqual(new[] { "Second", "First" }), "Remove songs changes only the playlist order");
        await PlayFixtureFromPlaylist(grid);
        Call("ChangeLanguage", "zh-CN");
        Check(Find<Button>("MyPlaylistsTab").Text == "自建歌单" && Find<Button>("FavoritePlaylistsTab").Text == "收藏歌单",
            "Simplified Chinese playlist tabs");
        Call("ChangeLanguage", "zh-TW");
        Check(Find<Button>("MyPlaylistsTab").Text == "自建歌單" && Find<Button>("FavoritePlaylistsTab").Text == "收藏歌單",
            "Playlist tabs update with the chosen language");
        Click("SidebarSearch");
        Check(Field<string>("libraryPage") == "Search" && !Find<Button>("NewPlaylist").Visible,
            "Search hides playlist actions and retains the shared player");
    }

    private static Task CheckReopened()
    {
        Click("SidebarPlaylist");
        Click("FavoritePlaylistsTab");
        Check(Find<ComboBox>("PlaylistPicker").Text == "Renamed Collection", "Favorite playlist survives app restart");
        Check(Rows().Select(item => item.Title).SequenceEqual(new[] { "Second", "First", "Playlist audio" }), "Playlist edits survive app restart");
        Click("FavoritePlaylist");
        Check(Find<ComboBox>("PlaylistPicker").Items.Count == 0, "Unfavorite removes only the shortcut");
        Click("MyPlaylistsTab");
        Check(Find<ComboBox>("PlaylistPicker").Text == "Renamed Collection" && Rows().Count == 3,
            "Playlist remains available in My playlists after unfavorite");
        byte[] before = File.ReadAllBytes(audioPath);
        ConfirmNativePlaylistDeletion();
        Check(Find<ComboBox>("PlaylistPicker").Items.Count == 0 && Rows().Count == 0, "Confirmed deletion removes the playlist from the workspace");
        Check(before.SequenceEqual(File.ReadAllBytes(audioPath)) && Field<LibraryStore>("library").GetFiles().Any(file => file.FilePath == audioPath),
            "Deleting a playlist preserves audio bytes and the independent library record");
        return Task.FromResult(0);
    }

    private static async Task PlayFixtureFromPlaylist(DataGridView grid)
    {
        audioPath = Path.Combine(fixtureRoot, "Playlist audio.wav");
        const int sampleRate = 16000;
        const int samples = 5 * sampleRate;
        using (var writer = new BinaryWriter(File.Create(audioPath)))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples * 2);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(sampleRate);
            writer.Write(sampleRate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples * 2);
            for (int n = 0; n < samples; n++) writer.Write((short)(Math.Sin(n * 2 * Math.PI * 330 / sampleRate) * 900));
        }
        LibraryFile local = Field<LibraryStore>("library").ImportFile(audioPath, "Playlist audio", "Fixture");
        Click("SidebarLocal");
        Check(Rows().Any(item => item.Title == "Playlist audio"), "Imported local recording is available to add from the library");
        WithDialog("ChoosePlaylistWindow", dialog => Find<Button>(dialog, "ConfirmPlaylistDestination").PerformClick(),
            () => Call("AddToPlaylist", new object[] { new[] { Rows().Single(item => item.Title == "Playlist audio") } }));
        Click("SidebarPlaylist");
        grid.CurrentCell = grid.Rows[2].Cells["Title"];
        Field<OnlinePlayer>("player").SetVolume(0);
        typeof(DataGridView).GetMethod("OnCellMouseClick", Private).Invoke(grid,
            new object[] { new DataGridViewCellMouseEventArgs(grid.Columns["Title"].Index, 2, grid.Rows[2].Cells["Title"].InheritedStyle.Padding.Left + 10, grid.Rows[2].Height / 2,
                new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)) });
        var clock = Stopwatch.StartNew();
        bool advanced;
        PlaybackSnapshot snapshot;
        do
        {
            snapshot = Field<OnlinePlayer>("player").Current;
            advanced = snapshot.State == "Playing" && snapshot.PositionSeconds > 0.35 && snapshot.Title.StartsWith("Playlist audio", StringComparison.Ordinal);
            if (!advanced) await Task.Delay(40);
        }
        while (!advanced && clock.ElapsedMilliseconds < 10000);
        if (!advanced) File.WriteAllText(Path.Combine(fixtureRoot, "PlaylistPlaybackSnapshot.json"),
            new JavaScriptSerializer().Serialize(snapshot));
        Check(advanced, "Playlist row Play decodes and advances the actual local recording");
        Call("StopPreview");
        Check(File.Exists(local.FilePath), "Playlist playback leaves the audio file in its original location");
    }

    private static void ConfirmNativePlaylistDeletion()
    {
        bool confirmed = false;
        using (var timer = new Timer { Interval = 60 })
        {
            int attempts = 0;
            timer.Tick += delegate
            {
                IntPtr dialog = IntPtr.Zero;
                while ((dialog = FindWindowEx(IntPtr.Zero, dialog, "#32770", null)) != IntPtr.Zero)
                    if (GetWindow(dialog, 4) == form.Handle) break;
                if (dialog == IntPtr.Zero)
                {
                    if (++attempts < 50) return;
                    timer.Stop();
                    return;
                }
                timer.Stop();
                IntPtr yes = GetDlgItem(dialog, 6);
                confirmed = yes != IntPtr.Zero && PostMessage(yes, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                if (!confirmed) PostMessage(dialog, 0x0010, IntPtr.Zero, IntPtr.Zero);
            };
            timer.Start();
            Click("DeletePlaylist");
        }
        Check(confirmed, "The native delete playlist confirmation is accepted");
    }

    private static void WithDialog(string name, Action<Form> submit, Action open)
    {
        Exception dialogError = null;
        bool submitted = false;
        using (var timer = new Timer { Interval = 60 })
        {
            int attempts = 0;
            timer.Tick += delegate
            {
                Form dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(window => window.Name == name && window.Visible);
                if (dialog == null)
                {
                    if (++attempts < 50) return;
                    timer.Stop();
                    dialogError = new InvalidOperationException("Timed out waiting for " + name);
                    foreach (Form window in Application.OpenForms.Cast<Form>().Where(window => window != form).ToArray()) window.Close();
                    return;
                }
                timer.Stop();
                try { submit(dialog); submitted = true; }
                catch (Exception error) { dialogError = error; dialog.Close(); }
            };
            timer.Start();
            open();
        }
        if (dialogError != null) throw dialogError;
        Check(submitted, "Actual dialog accepts " + name);
    }

    private static BindingList<MusicItem> Rows() { return Field<BindingList<MusicItem>>("libraryItems"); }
    private static T Field<T>(string name) { return (T)typeof(MainForm).GetField(name, Private).GetValue(form); }
    private static object Call(string name, params object[] args)
    {
        try { return typeof(MainForm).GetMethod(name, Private).Invoke(form, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }

    private static T Find<T>(string name) where T : Control { return Find<T>(form, name); }
    private static T Find<T>(Control parent, string name) where T : Control
    {
        T control = parent.Controls.Find(name, true).OfType<T>().FirstOrDefault();
        if (control == null) throw new InvalidOperationException("Could not find " + name);
        return control;
    }

    private static ToolStripMenuItem PlaylistCommand(string name)
    {
        return Field<ContextMenuStrip>("playlistActions").Items.OfType<ToolStripMenuItem>().FirstOrDefault(item => item.Name == name);
    }

    private static void Click(string name)
    {
        ToolStripMenuItem command = PlaylistCommand(name);
        if (command == null) { Find<Button>(name).PerformClick(); return; }
        Find<Button>("PlaylistMore").PerformClick();
        ContextMenuStrip menu = Field<ContextMenuStrip>("playlistActions");
        Check(menu.Visible && command.Enabled, "Playlist More exposes " + name);
        menu.Close();
        command.PerformClick();
    }
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Checks.Add(name);
    }
}
