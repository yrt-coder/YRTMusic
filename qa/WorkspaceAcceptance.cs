// YRT-GPT. Runs the built workspace on Windows with owned audio and isolated settings.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]

internal static class WorkspaceAcceptance
{
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr hwnd, ref ComboInformation information);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRectangle bounds);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(IntPtr region, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    private static MainForm form;
    private static string output;
    private static uint windowDpi;
    private static bool failed;
    private static bool initialWorkspaceIsHome;
    private static readonly List<object> checks = new List<object>();
    private static readonly List<TrackStart> starts = new List<TrackStart>();
    private static readonly object eventGate = new object();

    private sealed class TrackStart
    {
        internal long Generation;
        internal string Title;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInformation
    {
        public int Size;
        public NativeRectangle Item, Button;
        public uint ButtonState;
        public IntPtr Combo, Edit, List;
    }

    private static T Field<T>(string name)
    {
        return (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
    }

    private static void SetField(string name, object value)
    {
        typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(form, value);
    }

    private static object Invoke(string name, params object[] args)
    {
        try { return typeof(MainForm).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }

    private static void Check(string name, bool passed, object detail = null)
    {
        RecordCheck(name, passed, detail);
        if (passed) return;
        failed = true;
        CaptureFailureState();
        throw new InvalidOperationException("Acceptance stopped at " + name);
    }

    private static void CheckVisual(string name, bool passed, object detail = null)
    {
        RecordCheck(name, passed, detail);
        if (passed || failed) return;
        failed = true;
        CaptureFailureState();
    }

    private static void RecordCheck(string name, bool passed, object detail)
    {
        checks.Add(new { name = name, passed = passed, detail = detail });
        File.AppendAllText(Path.Combine(output, "Progress.txt"), (passed ? "PASS " : "FAIL ") + name + Environment.NewLine);
    }

    private static string Sha(string file)
    {
        using (FileStream stream = File.OpenRead(file))
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static PlaybackSnapshot Snapshot { get { return Field<PlaybackSnapshot>("playback"); } }
    private static OnlinePlayer Player { get { return Field<OnlinePlayer>("player"); } }
    private static LibraryStore Library { get { return Field<LibraryStore>("library"); } }
    private static string Mode { get { return Field<object>("playbackMode").ToString(); } }
    private static ContextMenuStrip ModeMenu { get { return Field<ContextMenuStrip>("playerModeMenu"); } }
    private static Button PlayButton { get { return Field<Button>("playPause"); } }

    [STAThread]
    private static int Main(string[] args)
    {
        bool layoutOnly = args.Length > 1 && args[1] == "--layout-only";
        bool downloadFlow = args.Length > 1 && args[1] == "--download-flow";
        bool volumePopupOnly = args.Length > 1 && args[1] == "--volume-popup";
        bool rowTypographyOnly = args.Length > 1 && args[1] == "--row-typography";
        output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        string data = Path.Combine(output, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), new JavaScriptSerializer().Serialize(new
        {
            Language = "zh-CN", ReadingPoints = 14, ThemeMode = "Light",
            CacheDirectory = Path.Combine(output, "Cache"), Volume = 0
        }));
        string path = typeof(MainForm).Assembly.Location, before = Sha(path);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs error)
        {
            failed = true;
            File.WriteAllText(Path.Combine(output, "Unhandled.txt"), error.Exception.ToString());
            if (form != null && !form.IsDisposed) Invoke("RequestExit");
        };
        try
        {
            form = new MainForm(data, Path.Combine(output, "Downloads"));
            // These fixture suites start in Search. The dedicated Home suite tests the default route.
            form.Load += delegate
            {
                initialWorkspaceIsHome = Field<string>("libraryPage") == "Home";
                if (initialWorkspaceIsHome) Invoke("ShowLibraryPage", "Search");
            };
            Player.Changed += ObservePlayback;
            Field<Label>("status").TextChanged += delegate
            {
                string line = DateTime.UtcNow.ToString("o") + " " + Field<Label>("status").Text;
                File.AppendAllText(Path.Combine(output, "Status.txt"), line + Environment.NewLine);
            };
            form.Shown += async delegate
            {
                try
                {
                    if (layoutOnly)
                    {
                        windowDpi = GetDpiForWindow(form.Handle);
                        SearchRows(MakeWav("晨间微光", 1, 300).ToMusicItem());
                        await VerifyLayouts(false);
                    }
                    else if (downloadFlow) await RunDownloadFlow(data);
                    else if (volumePopupOnly) await VerifyVolumePopup();
                    else if (rowTypographyOnly) await VerifyRowTypography();
                    else await Run(data);
                }
                catch (Exception error) { RecordFailure(error); }
                finally { if (!form.IsDisposed) Invoke("RequestExit"); }
            };
            Application.Run(form);
            if (!failed && downloadFlow)
            {
                using (MainForm reopened = new MainForm(data, null))
                {
                    string restored = Convert.ToString(typeof(MainForm).GetField("outputDir",
                        BindingFlags.Instance | BindingFlags.NonPublic).GetValue(reopened));
                    Check("Reopening restores the folder selected in the File menu", restored == Path.Combine(output, "Export"), restored);
                }
            }
            else if (!failed && !layoutOnly && !volumePopupOnly && !rowTypographyOnly)
            {
                using (MainForm reopened = new MainForm(data, Path.Combine(output, "Downloads")))
                {
                    object restored = typeof(MainForm).GetField("playbackMode", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(reopened);
                    Check("Reopening restores the last chosen mode", restored.ToString() == "Shuffle", restored.ToString());
                }
            }
        }
        catch (Exception error) { RecordFailure(error); }
        string after = Sha(path);
        checks.Add(new { name = "Executed binary SHA-256 is unchanged", passed = before == after });
        File.WriteAllText(Path.Combine(output, "WorkspaceAcceptance.json"),
            new JavaScriptSerializer().Serialize(new
            {
                schemaVersion = 1, passed = !failed && before == after, architecture = "x64",
                applicationSha256 = before, applicationSha256After = after,
                applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
                executionScope = "ActualWindowsHost", fixtureOnly = true, actualNetwork = false,
                productionSourceCompiledIntoHarness = false, actualDpi = windowDpi, layoutOnly = layoutOnly,
                downloadFlow = downloadFlow, volumePopupOnly = volumePopupOnly, rowTypographyOnly = rowTypographyOnly,
                folderPickerScope = downloadFlow ? "Actual File menu and application dialog. Only the Windows picker's selected path is supplied by the isolated fixture." : null,
                screenshotScope = "Actual window at native pixel size; track names and WAV audio are owned QA fixtures. Covers are the application's own fallback.",
                checks = checks, checkedAtUtc = DateTime.UtcNow.ToString("o")
            }));
        return failed || before != after ? 1 : 0;
    }

    private static void RecordFailure(Exception error)
    {
        failed = true;
        File.WriteAllText(Path.Combine(output, "Failure.txt"), error.ToString());
    }

    private static void CaptureFailureState()
    {
        if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
        try
        {
            PlaybackSnapshot media = Snapshot;
            File.WriteAllText(Path.Combine(output, "FailedState.json"), new JavaScriptSerializer().Serialize(new
            {
                status = Field<Label>("status").Text, mediaState = media.State,
                mediaError = media.Error, mediaTitle = media.Title, title = Field<Label>("playbackTitle").Text,
                position = media.PositionSeconds, opening = Field<bool>("openingPreview"),
                duration = media.DurationSeconds
            }));
            SaveImage(form, "Workspace-Failure.png");
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(output, "DiagnosticsError.txt"), error.ToString()); }
    }

    private static async Task<bool> Until(Func<bool> condition, int milliseconds = 11000)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            if (condition()) return true;
            await Task.Delay(25);
        }
        return condition();
    }

    private static void ObservePlayback(PlaybackSnapshot snapshot)
    {
        if (snapshot.State == "Failed")
            lock (eventGate)
                File.AppendAllText(Path.Combine(output, "PlaybackErrors.txt"),
                    DateTime.UtcNow.ToString("o") + " " + snapshot.Title + ": " + snapshot.Error + Environment.NewLine);
        if (snapshot.State != "Playing" || String.IsNullOrWhiteSpace(snapshot.Title)) return;
        lock (eventGate)
        {
            if (starts.Any(item => item.Generation == snapshot.Generation)) return;
            string title = snapshot.Title.Split(new[] { " · " }, StringSplitOptions.None)[0];
            starts.Add(new TrackStart { Generation = snapshot.Generation, Title = title });
        }
    }

    private static void ResetTrace() { lock (eventGate) starts.Clear(); }
    private static string[] Trace() { lock (eventGate) return starts.Select(item => item.Title).ToArray(); }

    private static LibraryFile MakeWav(string title, double seconds, double frequency, int sampleRate = 16000)
    {
        string path = Path.Combine(output, title + ".wav");
        int samples = (int)(sampleRate * seconds);
        using (BinaryWriter writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples * 2);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(sampleRate);
            writer.Write(sampleRate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples * 2);
            for (int n = 0; n < samples; n++) writer.Write((short)(Math.Sin(n * 2 * Math.PI * frequency / sampleRate) * 2200));
        }
        return Library.ImportFile(path, title, "本地样本");
    }

    private static void SearchRows(params MusicItem[] tracks)
    {
        Invoke("ShowLibraryPage", "Search");
        Invoke("ClearSearchRows");
        Invoke("AppendSearchRows", new object[] { tracks });
        DataGridView grid = Field<DataGridView>("results");
        grid.CurrentCell = grid.Rows[0].Cells["Title"];
        Field<TextBox>("keyword").Text = "本地验收样本";
    }

    private static async Task ChooseMode(string mode)
    {
        Field<Button>("playerModeButton").PerformClick();
        Check("Mode popup opens above player", await Until(() => ModeMenu.Visible, 1300));
        ToolStripMenuItem entry = ModeMenu.Items["PlaybackMode" + mode] as ToolStripMenuItem;
        Check("Mode entry available: " + mode, entry != null && entry.Enabled && entry.Available);
        entry.PerformClick();
        ModeMenu.Close();
        Check("Menu applies and checks " + mode, Mode == mode && entry.Checked &&
            ModeMenu.Items.OfType<ToolStripMenuItem>().Count(x => x.Checked) == 1);
    }

    private static string CurrentTransportGlyph()
    {
        return PlayButton.GetType().GetProperty("Glyph",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(PlayButton, null).ToString();
    }

    private static void DispatchControlEvent(Control control, string method, EventArgs input)
    {
        control.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(control, new object[] { input });
    }

    private static bool IsPlaying(string title)
    {
        PlaybackSnapshot current = Snapshot;
        return current != null && current.State == "Playing" && current.Title.StartsWith(title + " · ", StringComparison.Ordinal);
    }

    private static async Task Stop()
    {
        Invoke("StopPreview");
        await Task.Delay(180);
    }

    private static async Task RunDownloadFlow(string data)
    {
        await Task.Delay(150);
        windowDpi = GetDpiForWindow(form.Handle);
        Check("Running exact v1.4.0 application on Windows",
            typeof(MainForm).Assembly.GetName().Version.ToString(3) == "1.4.0" && windowDpi > 0);
        SetField("audioCacheSettingsOpen", true);
        Invoke("PauseAudioPrefetch");

        string destination = Path.Combine(output, "Export");
        Directory.CreateDirectory(destination);
        await ChooseDownloadFolderFromMenu(destination, data);

        const double duration = 3.4;
        LibraryFile first = MakeWav("QA Export North", duration, 400, 44100);
        LibraryFile second = MakeWav("QA Export South", duration, 520, 44100);
        string firstSourceHash = Sha(first.FilePath), secondSourceHash = Sha(second.FilePath);
        Button local = (Button)form.Controls.Find("SidebarLocal", true).Single();
        local.PerformClick();
        DataGridView grid = Field<DataGridView>("results");
        Check("Local and Downloads shows the two owned WAV inputs",
            Field<string>("libraryPage") == "Local" && grid.Rows.Count == 2 && FindOwnedRow(grid, first.FilePath) >= 0 &&
            FindOwnedRow(grid, second.FilePath) >= 0);
        SearchRows(first.ToMusicItem(), second.ToMusicItem());
        SelectDownloadFormat("FLAC");

        string[] flac = new string[0];
        ActivateGridButton(grid, FindOwnedRow(grid, first.FilePath), "Download");
        Check("The row Download button creates a completed FLAC in the chosen folder",
            await Until(() => !Field<bool>("busy") && (flac = Directory.GetFiles(destination, "*.flac")).Length == 1, 18000),
            Field<Label>("status").Text);
        string originalExport = flac[0], originalExportHash = Sha(originalExport);
        await VerifyExport(originalExport, "flac", "flac", first.Title, first.Artist, duration);
        SaveImage(form, "DownloadFlow-RowComplete.png");

        SearchRows(first.ToMusicItem(), second.ToMusicItem());
        ActivateGridButton(grid, FindOwnedRow(grid, first.FilePath), "Download");
        Check("Repeating the same row download allocates a different file",
            await Until(() => !Field<bool>("busy") && (flac = Directory.GetFiles(destination, "*.flac")).Length == 2, 18000));
        string duplicate = flac.Single(file => file != originalExport);
        Check("Collision handling preserves the first export and names the second with a numeric suffix",
            Sha(originalExport) == originalExportHash && Path.GetFileNameWithoutExtension(duplicate).EndsWith(" (2)", StringComparison.Ordinal),
            new { originalExport, duplicate });
        await VerifyExport(duplicate, "flac", "flac", first.Title, first.Artist, duration);

        SearchRows(first.ToMusicItem(), second.ToMusicItem());
        SelectDownloadFormat("MP3");
        int firstRow = FindOwnedRow(grid, first.FilePath), secondRow = FindOwnedRow(grid, second.FilePath);
        ActivateGridButton(grid, firstRow, "Selected");
        ActivateGridButton(grid, secondRow, "Selected");
        ToolStripMenuItem download = Field<ToolStripMenuItem>("downloadMenu");
        Check("Checking two source rows enables the actual batch action",
            download.Enabled && ((MusicItem)grid.Rows[firstRow].DataBoundItem).Selected &&
            ((MusicItem)grid.Rows[secondRow].DataBoundItem).Selected && Field<MusicService>("service").DownloadFormat == "MP3");
        download.PerformClick();
        string[] mp3 = new string[0];
        Check("Batch Download selected exports both MP3 files to the same chosen folder",
            await Until(() => !Field<bool>("busy") && (mp3 = Directory.GetFiles(destination, "*.mp3")).Length == 2, 22000),
            Field<Label>("status").Text);
        foreach (LibraryFile input in new[] { first, second })
            await VerifyExport(mp3.Single(file => Path.GetFileName(file).StartsWith(input.Title, StringComparison.Ordinal)),
                "mp3", "mp3", input.Title, input.Artist, duration);
        SaveImage(form, "DownloadFlow-BatchComplete.png");

        foreach (var choice in new[] {
            new { name = "WAV", extension = "wav", container = "wav", codec = "pcm_s16le" },
            new { name = "M4A", extension = "m4a", container = "mov", codec = "aac" },
            new { name = "AAC", extension = "aac", container = "aac", codec = "aac" },
            new { name = "OGG", extension = "ogg", container = "ogg", codec = "vorbis" } })
        {
            SearchRows(first.ToMusicItem(), second.ToMusicItem());
            SelectDownloadFormat(choice.name);
            ActivateGridButton(grid, FindOwnedRow(grid, second.FilePath), "Download");
            string[] files = new string[0];
            Check("The actual row download writes " + choice.name + " in the selected destination",
                await Until(() => !Field<bool>("busy") && (files = Directory.GetFiles(destination, "*." + choice.extension)).Length == 1, 18000),
                Field<Label>("status").Text);
            await VerifyExport(files[0], choice.container, choice.codec, second.Title, second.Artist, duration);
        }
        SaveImage(form, "DownloadFlow-AllFormatsComplete.png");

        string initial = Path.Combine(output, "Downloads");
        string cache = Path.Combine(output, "Cache");
        string[] audioExtensions = AudioFormats.All.Select(AudioFormats.Extension).Concat(new[] { ".audio" }).ToArray();
        Check("Exports leave the original source files, previous destination and cache audio untouched",
            Sha(first.FilePath) == firstSourceHash && Sha(second.FilePath) == secondSourceHash &&
            (!Directory.Exists(initial) || !Directory.EnumerateFiles(initial, "*", SearchOption.AllDirectories).Any()) &&
            (!Directory.Exists(cache) || !Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories)
                .Any(file => audioExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))) &&
            !Directory.EnumerateFiles(destination, ".yrt-*").Any(),
            Directory.GetFiles(destination).OrderBy(file => file, StringComparer.Ordinal).ToArray());
    }

    private static void SelectDownloadFormat(string value)
    {
        Field<Button>("sidebarSettings").PerformClick();
        form.Controls.Find("SettingsTabFiles", true).OfType<Button>().Single().PerformClick();
        var choice = form.Controls.Find("SettingsDownloadFormat", true).OfType<ComboBox>().Single(x => x.Visible);
        choice.SelectedItem = value;
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(choice, new object[] { EventArgs.Empty });
        Check("The Settings download format activates " + value,
            choice.Visible && (string)choice.SelectedItem == value && Field<MusicService>("service").DownloadFormat == value);
        form.Controls.Find("SidebarSearch", true).OfType<Button>().Single().PerformClick();
    }

    private static async Task ChooseDownloadFolderFromMenu(string destination, string data)
    {
        ToolStripMenuItem choose = Field<ToolStripMenuItem>("chooseDirectoryMenu");
        ToolStripMenuItem file = (ToolStripMenuItem)choose.OwnerItem;
        file.ShowDropDown();
        Check("The File menu shows the Download folder command",
            await Until(() => file.DropDown.Visible && choose.Available && choose.Enabled, 1600));
        SaveImage(file.DropDown, "DownloadFlow-FileMenu.png");
        form.BeginInvoke((MethodInvoker)delegate { choose.PerformClick(); });
        Form dialog = null;
        try
        {
            Check("Clicking File > Download folder opens the application's real settings window",
                await Until(() => (dialog = Application.OpenForms["DownloadFolderWindow"]) != null && dialog.Visible, 2500));
            TextBox path = (TextBox)dialog.Controls.Find("DownloadFolderPath", true).Single();
            Button browse = (Button)dialog.Controls.Find("BrowseDownloadFolder", true).Single();
            Button apply = (Button)dialog.Controls.Find("ApplyDownloadFolder", true).Single();
            Check("The real download-folder dialog shows its previous path and an enabled Browse button",
                path.ReadOnly && path.Text == Path.Combine(output, "Downloads") && browse.Enabled && browse.Visible);
            path.Text = destination;
            SaveImage(dialog, "DownloadFlow-NewFolder.png");
            apply.PerformClick();
            Check("Apply closes the dialog and persists the new fixture destination",
                await Until(() => !dialog.Visible, 2000) && Field<string>("outputDir") == destination &&
                ReadSavedDownloadFolder(data) == destination);
        }
        finally
        {
            if (dialog != null && dialog.Visible) dialog.Close();
            if (file.DropDown.Visible) file.HideDropDown();
        }
    }

    private static int FindOwnedRow(DataGridView grid, string path)
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            MusicItem item = row.DataBoundItem as MusicItem;
            if (item != null && String.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase)) return row.Index;
        }
        return -1;
    }

    private static void ActivateGridButton(DataGridView grid, int rowIndex, string column)
    {
        Check("Owned " + column + " cell is present", rowIndex >= 0 && rowIndex < grid.Rows.Count);
        grid.CurrentCell = grid.Rows[rowIndex].Cells[column];
        grid.Focus();
        if (column == "Selected")
        {
            DataGridViewCell cell = grid.CurrentCell;
            foreach (string action in new[] { "OnKeyDown", "OnKeyUp" })
                cell.GetType().GetMethod(action, BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(cell, new object[] { new KeyEventArgs(Keys.Space), rowIndex });
            return;
        }
        int index = grid.Columns[column].Index;
        Rectangle bounds = grid.GetCellDisplayRectangle(index, rowIndex, false);
        DispatchControlEvent(grid, "OnCellMouseEnter", new DataGridViewCellEventArgs(index, rowIndex));
        DispatchControlEvent(grid, "OnCellMouseClick", new DataGridViewCellMouseEventArgs(index, rowIndex,
            bounds.Width / 2, bounds.Height / 2, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)));
    }

    private static async Task VerifyExport(string path, string container, string codec, string title, string artist, double duration)
    {
        string probe = Path.Combine(Path.GetDirectoryName(typeof(MainForm).Assembly.Location), "Components", "YouTube", "ffprobe.exe");
        string json = await Task.Run(() =>
        {
            var info = new ProcessStartInfo(probe, "-v error -protocol_whitelist file,pipe -show_format -show_streams -of json \"" + path + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (Process process = Process.Start(info))
            {
                Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(8000))
                {
                    process.Kill();
                    throw new TimeoutException("Export probe timed out.");
                }
                if (process.ExitCode != 0) throw new InvalidDataException(stderr.GetAwaiter().GetResult());
                return stdout.GetAwaiter().GetResult();
            }
        });
        var result = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        var format = (Dictionary<string, object>)result["format"];
        var streams = (System.Collections.IEnumerable)result["streams"];
        var audio = streams.Cast<Dictionary<string, object>>().Single(stream => (string)stream["codec_type"] == "audio");
        var tags = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (Dictionary<string, object> section in new[] { format, audio })
        {
            object values;
            if (!section.TryGetValue("tags", out values)) continue;
            foreach (KeyValuePair<string, object> tag in (Dictionary<string, object>)values)
                if (!tags.ContainsKey(tag.Key)) tags.Add(tag.Key, tag.Value);
        }
        object titleTag, artistTag;
        tags.TryGetValue("title", out titleTag);
        tags.TryGetValue("artist", out artistTag);
        double actualDuration = Double.Parse((string)format["duration"], CultureInfo.InvariantCulture);
        string actualContainer = (string)format["format_name"], actualCodec = (string)audio["codec_name"];
        Check("ffprobe verifies complete " + Path.GetFileName(path) + " audio and metadata",
            actualContainer.Split(',').Contains(container) && actualCodec == codec && Math.Abs(actualDuration - duration) < .25 &&
            Convert.ToString(titleTag) == title && Convert.ToString(artistTag) == artist,
            new { path, actualContainer, actualCodec, actualDuration, title = titleTag, artist = artistTag, sha256 = Sha(path) });
    }

    private static async Task Run(string data)
    {
        await Task.Delay(180);
        SetField("audioCacheSettingsOpen", true);
        Invoke("PauseAudioPrefetch");
        Player.SetVolume(0);
        windowDpi = GetDpiForWindow(form.Handle);
        Check("Frozen application is v1.4.0", typeof(MainForm).Assembly.GetName().Version.ToString(3) == "1.4.0");
        Check("Workspace native PerMonitorV2 context", AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(form.Handle), new IntPtr(-4)), windowDpi);
        Check("Workspace starts in order mode", Mode == "Order");
        Check("One transport mode button exposes four entries", ModeMenu.Items.OfType<ToolStripMenuItem>().Count() == 4 &&
            form.Controls.Find("PlaybackModeButton", true).Length == 1 &&
            form.Controls.Find("RepeatOnePreview", true).Length == 0 &&
            form.Controls.Find("PlayInOrderPreview", true).Length == 0 &&
            form.Controls.Find("StopPreview", true).Length == 0);

        MusicItem a = MakeWav("晨间微光", 1.65, 300).ToMusicItem();
        MusicItem b = MakeWav("窗边小调", 1.65, 440).ToMusicItem();
        MusicItem c = MakeWav("深夜钢琴", 1.65, 610).ToMusicItem();
        MusicItem longTrack = MakeWav("云间漫步", 8.0, 365).ToMusicItem();
        MusicItem garden = MakeWav("风经过花园", 3.0, 495).ToMusicItem();
        MusicItem lake = MakeWav("湖面回声", 3.0, 535).ToMusicItem();
        SearchRows(a, b, c);
        VerifyRoundedInputs();
        VerifySearchAlignment("Default window");
        await VerifyWorkspaceRows();
        await VerifyNativeDropdown();
        Field<Button>("playerModeButton").PerformClick();
        Check("Native mode popup shows all four choices", await Until(() => ModeMenu.Visible, 1300));
        Check("Playback mode popup has rounded corners", HasRoundedRegion(ModeMenu));
        SaveImage(ModeMenu, "PlaybackModes-ZhCN.png");
        ModeMenu.Close();
        await VerifyNewNavigation();
        await ChooseMode("Order");
        ResetTrace();
        Check("Idle Play is enabled for selected search row", PlayButton.Enabled);
        PlayButton.PerformClick();
        Check("Idle Play starts selected track through the real engine", await Until(() => IsPlaying(a.Title)));
        ((Button)form.Controls.Find("SidebarLocal", true).Single()).PerformClick();
        Check("Sidebar opens local page during playback", Field<string>("libraryPage") == "Local");
        Check("Order keeps original queue and ends naturally",
            await Until(() => Trace().Length >= 3 && Snapshot.State == "Ended", 18000) &&
            Trace().SequenceEqual(new[] { a.Title, b.Title, c.Title }), Trace());
        await Task.Delay(450);
        Check("Order does not wrap", Trace().Length == 3, Trace());
        Check("Playback status no longer reports playing after the queue ends",
            Field<string>("statusKey") != "Audio is playing.", Field<Label>("status").Text);
        await Stop();

        SearchRows(longTrack, b, c, garden, lake);
        ResetTrace();
        Check("Idle regression selects a different row from the previous track",
            Field<MusicItem>("currentTrack").Title == c.Title &&
            Field<DataGridView>("results").CurrentCell.RowIndex == 0);
        PlayButton.PerformClick();
        Check("Idle Play opens the newly selected row instead of the previous track",
            await Until(() => IsPlaying(longTrack.Title) && Snapshot.PositionSeconds >= 1.1));
        Check("Playing displays the Pause glyph", CurrentTransportGlyph() == "Pause");
        CheckVisual("Actual playback uses the transport bar without a duplicate status row",
            !Field<Label>("status").Visible && TableToPlayerGap() <= (int)Math.Ceiling(windowDpi / 96d * 9));
        SaveImage(form, "Workspace-Playing.png");
        long generation = Snapshot.Generation;
        PlayButton.PerformClick();
        Check("Same transport control pauses", await Until(() => Snapshot.State == "Paused", 3000));
        Check("Paused displays the Play glyph", CurrentTransportGlyph() == "Play");
        double pausedAt = Snapshot.PositionSeconds;
        await Task.Delay(350);
        Check("Pause preserves position and current media generation", Math.Abs(Snapshot.PositionSeconds - pausedAt) < 0.15 && Snapshot.Generation == generation);
        SaveImage(form, "Workspace-Paused.png");
        Control seek = Field<Control>("playbackSeek");
        Check("Seek is available for the paused local WAV", Snapshot.CanSeek && seek.Enabled);
        DispatchControlEvent(seek, "OnMouseEnter", EventArgs.Empty);
        Check("Seek slider highlights on pointer entry", (bool)seek.GetType().GetField("pointerOver",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(seek));
        SaveImage(form, "Workspace-Seek-Hover.png");
        DispatchControlEvent(seek, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, seek.Width / 3, seek.Height / 2, 0));
        DispatchControlEvent(seek, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, seek.Width / 2, seek.Height / 2, 0));
        DispatchControlEvent(seek, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, seek.Width / 2, seek.Height / 2, 0));
        Check("Drag seeks the real paused audio without changing its generation",
            await Until(() => Snapshot.State == "Paused" && Math.Abs(Snapshot.PositionSeconds - 4) < 0.45, 4500) &&
            Snapshot.Generation == generation);
        DispatchControlEvent(seek, "OnMouseLeave", EventArgs.Empty);
        Check("Seek slider returns to its resting state after pointer exit", !(bool)seek.GetType().GetField("pointerOver",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(seek));
        await VerifyVolumePopup();
        pausedAt = Snapshot.PositionSeconds;
        PlayButton.PerformClick();
        Check("Same control resumes from the paused position",
            await Until(() => IsPlaying(longTrack.Title) && Snapshot.PositionSeconds >= pausedAt, 3000) && Snapshot.Generation == generation);
        Field<Button>("nextTrack").PerformClick();
        Check("Next opens following track", await Until(() => IsPlaying(b.Title)));
        Field<Button>("previousTrack").PerformClick();
        Check("Previous returns to prior track", await Until(() => IsPlaying(longTrack.Title)));
        await Stop();

        SearchRows(a, b, c);
        DataGridView grid = Field<DataGridView>("results");
        grid.CurrentCell = grid.Rows[1].Cells["Title"];
        grid.Focus();
        DispatchControlEvent(grid, "OnKeyDown", new KeyEventArgs(Keys.Space));
        Check("Space plays the focused song title row", await Until(() => IsPlaying(b.Title)));
        var cover = new DataGridViewCellMouseEventArgs(grid.Columns["Title"].Index, 1,
            grid.CurrentCell.InheritedStyle.Padding.Left + 10, grid.Rows[1].Height / 2, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        DispatchControlEvent(grid, "OnCellMouseMove", cover);
        Check("Artwork has an independent pointer hit area", Field<int>("hoveredCoverRow") == 1);
        DispatchControlEvent(grid, "OnCellMouseClick", cover);
        Check("Clicking the current song's artwork pauses playback", await Until(() => Snapshot.State == "Paused"));
        DispatchControlEvent(grid, "OnCellMouseClick", cover);
        Check("Clicking its artwork again resumes playback", await Until(() => IsPlaying(b.Title)));
        await Stop();

        SearchRows(a, b, c);
        await ChooseMode("RepeatList");
        ResetTrace();
        await (Task)Invoke("PlayItemAsync", c);
        Check("Repeat playlist wraps naturally from last to first",
            await Until(() => Trace().Length >= 2, 12000) && Trace().Take(2).SequenceEqual(new[] { c.Title, a.Title }), Trace());
        await Stop();

        SearchRows(a, b, c);
        await ChooseMode("RepeatOne");
        ResetTrace();
        await (Task)Invoke("PlayItemAsync", b);
        Check("Repeat one decodes the selected track", await Until(() => IsPlaying(b.Title) && Snapshot.PositionSeconds > 0.55));
        Check("Repeat one restarts its time without playing another track",
            await Until(() => IsPlaying(b.Title) && Snapshot.PositionSeconds < 0.40, 9000) && Trace().All(x => x == b.Title), Trace());
        await Stop();

        SearchRows(a, b, c);
        await ChooseMode("Shuffle");
        ResetTrace();
        await (Task)Invoke("PlayItemAsync", a);
        Check("Shuffle visits every row in the round before repetition",
            await Until(() => Trace().Length >= 4, 20000) && Trace().Take(3).Distinct().Count() == 3 &&
            Trace()[0] == a.Title && Trace()[2] != Trace()[3], Trace());
        await Stop();
        Invoke("SaveSettings");
        var saved = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(data, "settings.json")));
        Check("Last selected mode persisted in isolated preferences", Convert.ToString(saved["PlaybackMode"]) == "Shuffle");
        SearchRows(longTrack, a, b, c, garden, lake);
        VerifySidebar();
        await VerifyLayouts(true);
        ((Button)form.Controls.Find("SidebarLocal", true).Single()).PerformClick();
        Check("Native local library has the six owned rows", Field<DataGridView>("results").Rows.Count == 6);
        await Task.Delay(80);
        Check("Local library keeps its contextual play, add and more controls",
            new[] { "LocalPlayAll", "LocalAdd", "LocalMore" }.All(name =>
                form.Controls.Find(name, true).OfType<Button>().Any(button => button.Visible && Inside(button))));
        await VerifyRecycleResponsive();
        await VerifyRoundedDialogs();
        await VerifyDownloadFolderSettings(data);
    }

    private static async Task VerifyVolumePopup()
    {
        var speaker = form.Controls.Find("PreviewVolume", true).SingleOrDefault() as Button;
        Check("The player exposes an accessible speaker button", speaker != null && speaker.Visible &&
            !String.IsNullOrWhiteSpace(speaker.AccessibleName) && Inside(speaker));
        Control slider = Field<Control>("playbackVolume");
        Label label = Field<Label>("volumeLabel");
        ToolStripDropDown popup = Field<ToolStripDropDown>("volumePopup");
        Check("The vertical slider and percentage start hidden in a popup", slider.Name == "VerticalVolume" &&
            slider.AccessibilityObject.Role == AccessibleRole.Slider && !popup.Visible && !label.Visible);

        PlaybackSnapshot before = Player.Current;
        speaker.PerformClick();
        Check("Clicking the speaker opens the vertical slider above it", await Until(() => popup.Visible, 1200) &&
            slider.Visible && slider.Height > slider.Width && label.Visible && !String.IsNullOrWhiteSpace(slider.AccessibleName) &&
            popup.Bottom <= speaker.PointToScreen(Point.Empty).Y + 2,
            new { popup = popup.Bounds.ToString(), speaker = speaker.RectangleToScreen(speaker.ClientRectangle).ToString(),
                slider = slider.Bounds.ToString(), label = label.Text });
        Check("Opening the volume popup leaves the volume and playback unchanged", before.Volume == Player.Current.Volume &&
            before.State == Player.Current.State && before.Generation == Player.Current.Generation);

        DispatchControlEvent(slider, "OnKeyDown", new KeyEventArgs(Keys.Home));
        DispatchControlEvent(slider, "OnKeyDown", new KeyEventArgs(Keys.PageUp));
        Check("Volume keyboard control reaches the player and percentage label",
            await Until(() => Player.Current.Volume == 10 && label.Text == "10%", 2000));
        SaveImage(popup, "VolumePopup.png");
        DispatchControlEvent(slider, "OnKeyDown", new KeyEventArgs(Keys.Space));
        Check("The slider's mute shortcut reaches the player", await Until(() => Player.Current.Volume == 0, 2000));
        DispatchControlEvent(slider, "OnKeyDown", new KeyEventArgs(Keys.Space));
        Check("Unmuting restores the last nonzero setting", await Until(() => Player.Current.Volume == 10, 2000));
        DispatchControlEvent(slider, "OnKeyDown", new KeyEventArgs(Keys.End));
        Check("The vertical slider reaches 100 percent", await Until(() => Player.Current.Volume == 100 && label.Text == "100%", 2000));
        int middleX = slider.Width / 2;
        DispatchControlEvent(slider, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, middleX, slider.Height - 1, 0));
        DispatchControlEvent(slider, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, middleX, slider.Height / 2, 0));
        DispatchControlEvent(slider, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, middleX, slider.Height / 2, 0));
        Check("Dragging upward halfway sets approximately 50 percent and keeps the popup open", await Until(() =>
            Player.Current.Volume >= 48 && Player.Current.Volume <= 52 && label.Text == Player.Current.Volume + "%", 2000) && popup.Visible);
        DispatchControlEvent(slider, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, middleX, 1, 0));
        DispatchControlEvent(slider, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, middleX, 1, 0));
        Check("Clicking the top of the vertical slider sets 100 percent", await Until(() => Player.Current.Volume == 100, 2000));
        DispatchControlEvent(slider, "OnKeyDown", new KeyEventArgs(Keys.Home));
        Check("Changing volume leaves the active track's playback state, generation and paused position unchanged",
            await Until(() => Player.Current.Volume == 0, 2000) && before.State == Player.Current.State &&
            before.Generation == Player.Current.Generation && (before.State != "Paused" ||
            Math.Abs(before.PositionSeconds - Player.Current.PositionSeconds) < 0.2));

        speaker.PerformClick();
        Check("A second speaker click closes the volume popup", await Until(() => !popup.Visible, 1200));
        speaker.PerformClick();
        Check("The volume popup can be reopened", await Until(() => popup.Visible, 1200));
        MethodInfo escape = popup.GetType().GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic);
        escape.Invoke(popup, new object[] { Keys.Escape });
        Check("Escape closes the volume popup", await Until(() => !popup.Visible, 1200));
        speaker.PerformClick();
        Check("The volume popup uses WinForms automatic outside-click dismissal", popup.Visible && popup.AutoClose);
        ToolStripDropDownCloseReason? reason = null;
        popup.Closed += delegate(object sender, ToolStripDropDownClosedEventArgs args) { reason = args.CloseReason; };
        popup.Close(ToolStripDropDownCloseReason.AppClicked);
        Check("An application-click dismissal leaves the popup closed", !popup.Visible && reason == ToolStripDropDownCloseReason.AppClicked);
    }

    private static void VerifySidebar()
    {
        foreach (string page in new[] { "Favorites", "Recent", "Local", "Playlist", "Search" })
        {
            Button button = form.Controls.Find("Sidebar" + page, true).Single() as Button;
            if (button != null) button.PerformClick();
            Check("Sidebar navigates to " + page, button != null && Field<string>("libraryPage") == page);
        }
        Check("Returning to search restores the existing result rows", Field<DataGridView>("results").Rows.Count == 6);
    }

    private static string Outside(Control child)
    {
        if (child.Parent == null || !child.Visible || child.Width <= 0 || child.Height <= 0)
            return "no visible nonempty bounds";
        Rectangle bounds = child.RectangleToScreen(child.ClientRectangle);
        for (Control ancestor = child.Parent; ancestor != null; ancestor = ancestor.Parent)
        {
            Rectangle viewport = ancestor.RectangleToScreen(ancestor.ClientRectangle);
            viewport.Inflate(2, 2);
            if (!viewport.Contains(bounds)) return "outside " + ancestor.Name + " " + viewport;
        }
        return null;
    }

    private static bool Inside(Control child) { return Outside(child) == null; }

    private static async Task VerifyLayouts(bool verifyCaptions)
    {
        Type i18n = typeof(MainForm).Assembly.GetType("YrtMusic.I18n");
        foreach (string language in new[] { "en", "zh-CN", "zh-TW" })
        {
            i18n.GetProperty("Language", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, language, null);
            Invoke("ApplyLanguage");
            string productName = language == "zh-CN" ? "YRT音乐" : language == "zh-TW" ? "YRT音樂" : "YRT Music";
            CheckVisual(language + " window and sidebar have the localized product name without a signer suffix",
                form.Text == productName + " v1.4.0" && Field<Label>("brandTitle").Text == productName,
                new { window = form.Text, sidebar = Field<Label>("brandTitle").Text });
            foreach (int points in new[] { 12, 14, 16 })
            {
                SetField("readingPoints", points);
                Invoke("ApplyReadingSize", true);
                await Task.Delay(30);
                Control seek = Field<Control>("playbackSeek"), volume = form.Controls.Find("PreviewVolume", true).Single();
                Control[] visibleControls = new[] { Field<Control>("navigationSurface"), Field<Control>("playerHost"),
                    Field<Control>("workspaceHeading"), Field<Control>("searchSource"), Field<Control>("keyword"),
                    Field<Control>("results"), Field<Control>("playerCover"), Field<Control>("playerModeButton"),
                    PlayButton, Field<Control>("nextTrack"), seek, volume };
                var geometry = visibleControls.Select(control => new
                {
                    name = control.Name, type = control.GetType().Name, width = control.Width, height = control.Height,
                    screen = control.RectangleToScreen(control.ClientRectangle).ToString(), failure = Outside(control)
                }).ToArray();
                Check(language + " " + points + "pt workspace and player fit",
                    geometry.All(item => item.failure == null) && seek.Width >= (int)Math.Round(windowDpi / 96d * 58),
                    new { windowDpi = windowDpi, seekWidth = seek.Width, sidebarWidth = Field<Control>("navigationSurface").Width, geometry });
                VerifySearchAlignment(language + " " + points + "pt");
                VerifyReadableCells(language, points);
                if (verifyCaptions)
                {
                    VerifySidebarCaptions(language, points);
                    VerifyRoundedButtons(language + " " + points + "pt", new[] { "searchPlayResults" });
                }
                Check(language + " " + points + "pt icons retain localized accessible labels",
                    new[] { Field<Control>("playerModeButton"), Field<Control>("previousTrack"), PlayButton, Field<Control>("nextTrack"), seek }
                    .All(control => !String.IsNullOrWhiteSpace(control.AccessibleName)) &&
                    ModeMenu.Items.Cast<ToolStripItem>().All(item => !String.IsNullOrWhiteSpace(item.Text)));
                if (verifyCaptions && language == "en" && points == 16)
                    SaveImage(form, "Workspace-EN16.png");
            }
        }
        i18n.GetProperty("Language", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, "zh-CN", null);
        SetField("readingPoints", 14);
        Invoke("ApplyLanguage");
        foreach (string theme in new[] { "Light", "Dark", "Custom", "System" })
        {
            SetField("themeMode", theme);
            SetField("customBackground", "#F6D5E0");
            SetField("customAccent", "#163B88");
            Invoke("ApplyTheme");
            await Task.Delay(45);
            object palette = Field<object>("palette");
            Color surface = (Color)palette.GetType().GetProperty("Surface").GetValue(palette, null);
            Check(theme + " sidebar, player and menu follow active palette",
                Field<Control>("navigationSurface").BackColor.ToArgb() == surface.ToArgb() &&
                Field<Control>("playerHost").BackColor.ToArgb() == surface.ToArgb() &&
                ModeMenu.BackColor.ToArgb() == surface.ToArgb());
            Check(theme + " mode menu uses native-scale mode icons",
                ModeMenu.Items.Cast<ToolStripItem>().All(item => item.Image != null &&
                    item.Image.Size == ModeMenu.ImageScalingSize && item.ImageScaling == ToolStripItemImageScaling.None));
            if (verifyCaptions) VerifyRoundedFaces(theme);
            if (theme == "Light" || theme == "Dark") SaveImage(form, "Workspace-" + theme + ".png");
        }
        Field<Button>("playerModeButton").PerformClick();
        Check("Mode menu renders after font, language and theme changes", await Until(() => ModeMenu.Visible, 1300));
        SaveImage(ModeMenu, "PlaybackModes.png");
        ModeMenu.Close();
    }

    private static void VerifyRoundedButtons(string context, string[] names)
    {
        var measured = names.Select(name =>
        {
            Button button = Field<Button>(name);
            string type = button.GetType().Name;
            int margin = 2 * (int)Math.Ceiling(windowDpi / 96d * 8);
            int image = button.Image == null ? 0 : button.Image.Width + (int)Math.Ceiling(windowDpi / 96d * 4);
            Size label = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            bool fits = button.Width - margin - image >= label.Width && button.Height >= label.Height;
            return new { name, type, fits, outside = Outside(button), label = label.Width, available = button.Width - margin - image };
        }).ToArray();
        CheckVisual(context + " rounded workspace controls are visible with complete captions",
            measured.All(item => item.type == "LibraryActionButton" && item.fits && item.outside == null), measured);
    }

    private static bool HasRoundedRegion(Control control)
    {
        return control != null && control.Region != null && !control.Region.IsVisible(0, 0) &&
            control.Region.IsVisible(control.ClientSize.Width / 2, control.ClientSize.Height / 2);
    }

    private static bool PaintsRoundedFace(Control control, int cornerOffset)
    {
        if (control == null || !control.Visible || control.Parent == null || control.Width < 30 || control.Height < 25) return false;
        using (Bitmap image = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            int corner = image.GetPixel(cornerOffset, cornerOffset).ToArgb();
            int background = control.Parent.BackColor.ToArgb();
            int middle = image.Width / 2;
            return corner == background && Enumerable.Range(1, Math.Min(8, image.Height / 4))
                .Any(y => image.GetPixel(middle, y).ToArgb() != background);
        }
    }

    private static bool HasRoundedFace(Button button)
    {
        return button != null && button.GetType().Name == "RoundedWorkspaceButton" && PaintsRoundedFace(button, 3);
    }

    private static void VerifyRoundedInputs()
    {
        TextBox search = Field<TextBox>("keyword");
        Check("Search editor retains its real text input within a curved host",
            search.Parent.Name == "SearchField" && PaintsRoundedFace(search.Parent, 1) &&
            search.BorderStyle == BorderStyle.None);
        Check("Sidebar, results, player and cover keep the rounded workspace geometry",
            new[] { Field<Control>("navigationSurface"), Field<Control>("results"), Field<Control>("playerHost"),
                Field<Control>("playerCover") }.All(HasRoundedRegion));
        ComboBox choice = Field<ComboBox>("searchSource");
        int initial = choice.SelectedIndex;
        Keys move = initial + 1 < choice.Items.Count ? Keys.Down : Keys.Up;
        Check("Search source is rounded and retains its native dropdown",
            choice.GetType().Name == "RoundedComboBox" && HasRoundedRegion(choice) &&
            choice.DropDownStyle == ComboBoxStyle.DropDownList && choice.Focus());
        SendMessage(choice.Handle, 0x0100, (IntPtr)(int)move, (IntPtr)1);
        SendMessage(choice.Handle, 0x0101, (IntPtr)(int)move, (IntPtr)unchecked((int)0xC0000001));
        Check("Search source retains native arrow-key selection",
            choice.SelectedIndex == initial + (move == Keys.Down ? 1 : -1));
        choice.SelectedIndex = initial;
        search.Focus();
    }

    private static void VerifySearchAlignment(string context)
    {
        TextBox keyword = Field<TextBox>("keyword");
        var submit = Field<Button>("search");
        Rectangle[] bounds = new[] { Field<Control>("searchSource"), keyword.Parent, submit }
            .Select(control => control.Parent.RectangleToScreen(control.Bounds)).ToArray();
        var field = bounds[1];
        var source = bounds[0];
        var magnifier = bounds[2];
        bool alignedEditor = Math.Abs(2 * keyword.Top + keyword.Height - keyword.Parent.ClientSize.Height) <= 2;
        int maximum = (int)Math.Ceiling(windowDpi / 96d * 240);
        CheckVisual(context + " compact search has a trailing clickable magnifier inside the field",
            field.Width <= maximum && field.Width > 0 && field.Contains(magnifier) && submit.Parent == keyword.Parent &&
            submit.Left >= keyword.Right && !String.IsNullOrWhiteSpace(submit.AccessibleName) &&
            source.Left >= field.Right && Math.Abs(2 * (field.Top - source.Top) + field.Height - source.Height) <= 2 &&
            Math.Abs(2 * (field.Top - magnifier.Top) + field.Height - magnifier.Height) <= 2 && alignedEditor,
            new { controls = bounds.Select(rectangle => rectangle.ToString()).ToArray(),
                editor = keyword.Bounds.ToString(), fieldHeight = keyword.Parent.ClientSize.Height });
        Control play = Field<Control>("searchPlayResults");
        CheckVisual(context + " Play fits fully in the Search toolbar",
            play.Visible && Inside(play),
            new { play = play.Bounds.ToString(), toolbar = play.Parent.ClientRectangle.ToString() });
    }

    private static int TableToPlayerGap()
    {
        Control table = Field<Control>("results"), bar = Field<Control>("playerHost");
        return bar.Parent.RectangleToScreen(bar.Bounds).Top - table.Parent.RectangleToScreen(table.Bounds).Bottom;
    }

    private static async Task VerifyWorkspaceRows()
    {
        Label status = Field<Label>("status");
        Control grid = Field<Control>("results"), progress = Field<Control>("progressHost"), notice = Field<Control>("notice");
        int gap = TableToPlayerGap();
        CheckVisual("Main results reach the player with the destination and fixed status rows removed",
            form.Controls.Find("DownloadDirectory", true).Length == 0 && !status.Visible &&
            gap >= 0 && gap <= (int)Math.Ceiling(windowDpi / 96d * 9), gap);
        Control toolbar = Field<Control>("searchPlayResults").Parent;
        var commands = (TableLayoutPanel)toolbar.Parent;
        int idleGridTop = grid.RectangleToScreen(grid.ClientRectangle).Top;
        int toolbarGap = grid.RectangleToScreen(grid.ClientRectangle).Top - toolbar.RectangleToScreen(toolbar.ClientRectangle).Bottom;
        CheckVisual("Idle result table starts directly below the action toolbar",
            toolbarGap >= 0 && toolbarGap <= (int)Math.Ceiling(windowDpi / 96d * 14),
            new { toolbarGap, commands = commands.Bounds.ToString(), rows = commands.GetRowHeights(),
                children = new[] { notice, toolbar, status, progress }.Select(control =>
                    new { control.Name, control.Visible, bounds = control.Bounds.ToString() }).ToArray() });
        ToolStripMenuItem choose = Field<ToolStripMenuItem>("chooseDirectoryMenu");
        ToolStripMenuItem open = Field<ToolStripMenuItem>("openDirectoryMenu");
        Check("Choose and open download-folder actions remain in File with their keyboard shortcuts",
            choose.OwnerItem == open.OwnerItem && choose.OwnerItem != null && choose.Enabled && open.Enabled &&
            choose.ShortcutKeys == (Keys.Control | Keys.Shift | Keys.D) && open.ShortcutKeys == (Keys.Control | Keys.O));
        Invoke("SetStatus", "Enter an artist, song title, or part of a title.", false, new object[0]);
        await Task.Delay(30);
        CheckVisual("Actionable feedback expands its row above the result table",
            status.Visible && status.Parent == progress.Parent &&
            commands.GetRowHeights()[2] > 0 && grid.RectangleToScreen(grid.ClientRectangle).Top > idleGridTop &&
            status.Parent.RectangleToScreen(status.Parent.ClientRectangle).Bottom <= grid.RectangleToScreen(grid.ClientRectangle).Top,
            commands.GetRowHeights());
        Invoke("SetStatus", "Ready", false, new object[0]);
        progress.Visible = true;
        await Task.Delay(30);
        CheckVisual("Foreground progress expands its own row while idle feedback collapses",
            commands.GetRowHeights()[2] == 0 && commands.GetRowHeights()[3] > 0 &&
            grid.RectangleToScreen(grid.ClientRectangle).Top > idleGridTop, commands.GetRowHeights());
        progress.Visible = false;
        await Task.Delay(30);
        CheckVisual("Dismissing status and progress returns their space to the result table",
            commands.GetRowHeights()[2] == 0 && commands.GetRowHeights()[3] == 0 &&
            grid.RectangleToScreen(grid.ClientRectangle).Top == idleGridTop, commands.GetRowHeights());
    }

    private static async Task VerifyNativeDropdown()
    {
        ComboBox choice = Field<ComboBox>("searchSource");
        var info = new ComboInformation { Size = Marshal.SizeOf(typeof(ComboInformation)) };
        choice.Focus();
        choice.DroppedDown = true;
        try
        {
            Check("Provider opens the native Windows option list", await Until(() =>
                GetComboBoxInfo(choice.Handle, ref info) && info.List != IntPtr.Zero && IsWindowVisible(info.List), 1200));
            await Task.Delay(55);
            NativeRectangle bounds;
            bool hasBounds = GetWindowRect(info.List, out bounds);
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            IntPtr region = CreateRectRgn(0, 0, 0, 0);
            try
            {
                Check("Provider dropdown list itself has rounded corners",
                    hasBounds && region != IntPtr.Zero && width > 0 && height > 0 &&
                    GetWindowRgn(info.List, region) != 0 && !PtInRegion(region, 0, 0) &&
                    PtInRegion(region, width / 2, height / 2));
            }
            finally { if (region != IntPtr.Zero) DeleteObject(region); }
            SaveNativeImage(info.List, new Size(width, height), "Workspace-SourceDropdown.png");
        }
        finally { choice.DroppedDown = false; }
    }

    private static async Task VerifyRecycleResponsive()
    {
        Button recycle = Field<Button>("recycleButton");
        ToolTip tips = Field<ToolTip>("tips");
        Rectangle original = form.Bounds;
        Size originalMinimum = form.MinimumSize;
        int originalPoints = Field<int>("readingPoints");
        PropertyInfo language = typeof(MainForm).Assembly.GetType("YrtMusic.I18n")
            .GetProperty("Language", BindingFlags.Static | BindingFlags.NonPublic);
        string originalLanguage = Convert.ToString(language.GetValue(null, null));
        Rectangle available = Screen.FromControl(form).WorkingArea;
        PropertyInfo showCaption = recycle.GetType().GetProperty("ShowCaption", BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            form.Bounds = new Rectangle(available.Left + 8, original.Top, available.Width - 16, original.Height);
            await Task.Delay(85);
            string label = recycle.Text;
            int fullWidth = recycle.Width;
            int labelWidth = TextRenderer.MeasureText(label, recycle.Font, Size.Empty,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            int iconWidth = recycle.Image == null ? 0 : recycle.Image.Width;
            int captionWidth = fullWidth - iconWidth - 2 * (int)Math.Ceiling(windowDpi / 96d * 8) -
                (int)Math.Ceiling(windowDpi / 96d * 4);
            CheckVisual("Wide recycle action fits its full localized label with its original icon",
                (bool)showCaption.GetValue(recycle, null) && iconWidth > 0 && labelWidth <= captionWidth &&
                recycle.AccessibleName == label && tips.GetToolTip(recycle) == label && HasRoundedFace(recycle) && Inside(recycle),
                new { fullWidth, labelWidth, captionWidth, label, windowWidth = form.Width });
            SaveImage(form, "Workspace-LocalLibrary.png");
            language.SetValue(null, "en", null);
            SetField("readingPoints", 16);
            Invoke("ApplyLanguage");
            int supportedMinimum = form.MinimumSize.Width;
            form.Width = supportedMinimum;
            await Task.Delay(85);
            bool forcedConstraint = (bool)showCaption.GetValue(recycle, null);
            if (forcedConstraint)
            {
                // Some desktops leave enough toolbar width even at the form's automatic minimum.
                form.MinimumSize = Size.Empty;
                Control toolbar = Field<Control>("libraryNavigation");
                Control area = Field<Control>("resultArea");
                int required = toolbar.Controls.Cast<Control>().Where(control => control.Visible)
                    .Sum(control => control.Width + control.Margin.Horizontal) + recycle.Width + recycle.Margin.Horizontal;
                int room = Math.Max(0, area.ClientSize.Width - required);
                form.Width -= room + (int)Math.Ceiling(windowDpi / 96d * 12);
                await Task.Delay(85);
            }
            label = recycle.Text;
            CheckVisual("Narrow recycle action keeps only its icon and the localized tooltip and accessible name",
                !(bool)showCaption.GetValue(recycle, null) && recycle.Width <= recycle.Height + 3 && recycle.Image != null &&
                recycle.AccessibleName == label && tips.GetToolTip(recycle) == label && HasRoundedFace(recycle) && Inside(recycle),
                new { compactWidth = recycle.Width, compactHeight = recycle.Height, windowWidth = form.Width,
                    supportedMinimum, forcedConstraint, label });
            SaveImage(form, "Workspace-LocalLibrary-Compact.png");
            recycle.PerformClick();
            ComboBox retention = Field<ComboBox>("recycleRetention");
            Check("Compact recycle button still opens the in-window recycle page and rounded retention control",
                Field<string>("libraryPage") == "Recycle" && retention.GetType().Name == "RoundedComboBox" &&
                HasRoundedRegion(retention) && retention.Visible);
        }
        finally
        {
            language.SetValue(null, originalLanguage, null);
            SetField("readingPoints", originalPoints);
            Invoke("ApplyLanguage");
            Invoke("ShowLibraryPage", "Local");
            form.MinimumSize = originalMinimum;
            form.Bounds = original;
        }
    }

    private static void VerifyRoundedFaces(string theme)
    {
        Button search = Field<Button>("search");
        Check(theme + " Search paints a curved field with an accessible inline submit icon",
            PaintsRoundedFace(search.Parent, 1) && !String.IsNullOrWhiteSpace(search.AccessibleName));
        DataGridView grid = Field<DataGridView>("results");
        Check(theme + " no standalone row playback column", !grid.Columns.Contains("Play"));
        var actions = new[] { "Download", "SongAdd", "SongActions" }.Select(name =>
        {
            DataGridViewCell cell = grid.Rows[0].Cells[name];
            return new { name, caption = Convert.ToString(cell.FormattedValue), button = cell is DataGridViewButtonCell,
                logicalWidth = cell.Size.Width * 96d / windowDpi };
        }).ToArray();
        Check(theme + " song-row icons retain compact hit targets and localized control names",
            actions.All(action => action.button && action.caption.Length > 0 &&
                action.logicalWidth >= 30 && action.logicalWidth <= 50) && grid.Rows[0].Cells["Selected"] is DataGridViewCheckBoxCell &&
                grid.Rows[0].Cells["Favorite"].GetType().Name == "HeartCell", actions);
    }

    private static async Task VerifyRoundedDialogs()
    {
        foreach (var expected in new[] {
            new { creator = "CreateAboutWindow", button = "AboutCheckUpdates", image = "Rounded-About.png" },
            new { creator = "CreateUpdateWindow", button = "CheckUpdatesBeta", image = "Rounded-Updates.png" } })
        {
            using (Form dialog = (Form)Invoke(expected.creator))
            {
                dialog.Show(form);
                await Task.Delay(45);
                Button button = dialog.Controls.Find(expected.button, true).Single() as Button;
                Check(expected.button + " dialog action paints a rounded face", HasRoundedFace(button));
                var product = dialog.Controls.Find("ProductName", true).OfType<Label>().Single();
                Check("Product dialog shows YRT音乐 without any visible signer attribution",
                    product.Text == "YRT音乐" && Descendants(dialog).All(control =>
                        (control.Text ?? "").IndexOf("YRT-GPT", StringComparison.OrdinalIgnoreCase) < 0));
                SaveImage(dialog, expected.image);
                dialog.Close();
            }
        }
        SetField("audioCacheSettingsOpen", false);
        Field<Button>("sidebarSettings").PerformClick();
        ((Button)form.Controls.Find("SettingsTabFiles", true).Single()).PerformClick();
        Button apply = (Button)form.Controls.Find("InlineCacheApply", true).Single();
        Check("In-window cache Apply paints a rounded face", HasRoundedFace(apply));
        Control capacity = form.Controls.Find("InlineCacheCapacityField", true).Single();
        TextBox path = (TextBox)form.Controls.Find("InlineCachePath", true).Single();
        Check("Cache capacity field has a curved frame and its read-only folder remains square",
            PaintsRoundedFace(capacity, 1) && path.ReadOnly && path.Region == null && path.BorderStyle != BorderStyle.None);
        SaveImage(form, "Settings-Downloads-And-Cache.png");
        Size previousSize = form.Size;
        if (form.WindowState == FormWindowState.Normal && form.Width > form.MinimumSize.Width + 40)
        {
            form.Width -= 36;
            await Task.Delay(50);
            Check("Resizing Settings preserves the existing form controls", !path.IsDisposed &&
                ReferenceEquals(path, form.Controls.Find("InlineCachePath", true).Single()));
            form.Size = previousSize;
        }
        Type localization = typeof(MainForm).Assembly.GetType("YrtMusic.I18n");
        PropertyInfo language = localization.GetProperty("Language", BindingFlags.Static | BindingFlags.NonPublic);
        string priorLanguage = (string)language.GetValue(null, null);
        int priorPoints = Field<int>("readingPoints");
        foreach (string code in new[] { "en", "zh-CN", "zh-TW" })
        {
            language.SetValue(null, code, null);
            foreach (int points in new[] { 12, 14, 16 })
            {
                SetField("readingPoints", points);
                Invoke("ApplyLanguage");
                Label title = (Label)form.Controls.Find("SettingsHeading", true).Single();
                Check(code + " " + points + "pt settings heading stays readable after a live change",
                    title.Visible && title.Font.SizeInPoints == points + 5 && title.Height >= title.Font.Height);
            }
        }
        language.SetValue(null, priorLanguage, null);
        SetField("readingPoints", priorPoints);
        Invoke("ApplyLanguage");
        Invoke("ShowLibraryPage", "Search");
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
            foreach (Control nested in Descendants(child)) yield return nested;
    }

    private static async Task VerifyRowTypography()
    {
        windowDpi = GetDpiForWindow(form.Handle);
        FileVersionInfo metadata = FileVersionInfo.GetVersionInfo(typeof(MainForm).Assembly.Location);
        CheckVisual("Windows executable details use the product name and omit signature attribution from visible fields",
            metadata.ProductName == "YRT Music" && new[] { metadata.FileDescription, metadata.CompanyName, metadata.LegalCopyright }
                .All(field => (field ?? "").IndexOf("YRT-GPT", StringComparison.OrdinalIgnoreCase) < 0));
        Type releaseHistory = typeof(MainForm).Assembly.GetType("YrtMusic.ReleaseHistory", true);
        string changes = (string)releaseHistory.GetMethod("RenderVersionHistory", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Invoke(null, null);
        CheckVisual("The visible change log retains version entries without signer attribution",
            changes.Contains("1.4.0") && changes.IndexOf("YRT-GPT", StringComparison.OrdinalIgnoreCase) < 0);
        MusicItem first = MakeWav("晨间微光", 5, 300).ToMusicItem();
        MusicItem second = MakeWav("夜色长桥", 5, 370).ToMusicItem();
        MusicItem third = MakeWav("远山合奏", 5, 440).ToMusicItem();
        SearchRows(first, second, third);
        var table = Field<DataGridView>("results");
        var query = Field<TextBox>("keyword");
        query.Focus();
        query.Select(query.TextLength, 0);
        DispatchControlEvent(table, "OnMouseLeave", EventArgs.Empty);
        await Task.Delay(180);
        var heading = (Label)form.Controls.Find("WorkspaceHeading", true).Single();
        var navigation = (Button)form.Controls.Find("SidebarSearch", true).Single();
        float body = table.Rows[0].Cells["Title"].InheritedStyle.Font.SizeInPoints;
        float header = table.ColumnHeadersDefaultCellStyle.Font.SizeInPoints;
        float playerTime = Field<Label>("playbackTime").Font.SizeInPoints;
        CheckVisual("Default typography gives the page, navigation, song title, header and player time distinct roles",
            heading.Font.SizeInPoints >= body + 7 && navigation.Font.SizeInPoints <= 12 &&
            body <= 12 && header < body && playerTime <= body,
            new { heading = heading.Font.SizeInPoints, navigation = navigation.Font.SizeInPoints, body, header, playerTime });

        int col = table.Columns["Title"].Index;
        string[] actions = { "Favorite", "Download", "SongAdd", "SongActions" };
        int like = table.Columns["Favorite"].Index;
        Rectangle likeCell = table.GetCellDisplayRectangle(like, 0, false);
        DispatchControlEvent(table, "OnCellMouseClick", new DataGridViewCellMouseEventArgs(like, 0,
            likeCell.Width / 2, likeCell.Height / 2, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)));
        CheckVisual("A resting favorite hit area does not toggle the song", !Library.IsFavorite(first));
        Rectangle nextRow = InsetCell(table, col, 1);
        SaveImage(form, "Song-Rows-Rest.png");
        using (var rest = new Bitmap(table.Width, table.Height))
        using (var hovered = new Bitmap(table.Width, table.Height))
        using (var afterLeave = new Bitmap(table.Width, table.Height))
        {
            PaintNativeImage(table.Handle, rest, "resting rows");
            foreach (string name in actions)
            {
                Rectangle bounds = InsetCell(table, table.Columns[name].Index, 0);
                CheckVisual("Resting row keeps " + name + " hidden", !bounds.IsEmpty && InkPixels(rest, bounds) == 0,
                    bounds.ToString());
            }
            DispatchControlEvent(table, "OnCellMouseEnter", new DataGridViewCellEventArgs(col, 0));
            await Task.Delay(100);
            SaveImage(form, "Song-Rows-Hover.png");
            PaintNativeImage(table.Handle, hovered, "hovered row");
            foreach (string name in actions)
            {
                Rectangle bounds = InsetCell(table, table.Columns[name].Index, 0);
                Rectangle inkBounds;
                int ink = InkPixels(hovered, bounds, out inkBounds);
                double logicalWidth = inkBounds.Width * 96d / windowDpi;
                double logicalHeight = inkBounds.Height * 96d / windowDpi;
                int rasterLimit = (int)Math.Ceiling(16.5 * windowDpi / 96d);
                CheckVisual("Hover reveals " + name + " at the compact glyph size",
                    ink > 8 && logicalWidth >= 10 && inkBounds.Width <= rasterLimit &&
                    logicalHeight >= 10 && inkBounds.Height <= rasterLimit,
                    new { dpi = windowDpi, nativeWidth = inkBounds.Width, nativeHeight = inkBounds.Height, logicalWidth, logicalHeight });
            }
            CheckVisual("Hover changes only the pointed row", !nextRow.IsEmpty && RegionMatches(rest, hovered, nextRow) &&
                !RegionMatches(rest, hovered, InsetCell(table, col, 0)));
            DispatchControlEvent(table, "OnMouseLeave", EventArgs.Empty);
            await Task.Delay(60);
            PaintNativeImage(table.Handle, afterLeave, "rows after leaving");
            CheckVisual("Mouse exit restores the original resting row", actions.All(name =>
                RegionMatches(rest, afterLeave, InsetCell(table, table.Columns[name].Index, 0))));
        }
        DispatchControlEvent(table, "OnCellMouseEnter", new DataGridViewCellEventArgs(like, 0));
        Rectangle likeHit = (Rectangle)Invoke("SongActionBounds", "Favorite", new Rectangle(Point.Empty, likeCell.Size));
        CheckVisual("The heart keeps a 32-logical-pixel hit area",
            Math.Abs(likeHit.Width * 96d / windowDpi - 32) < .75 && likeHit.Width == likeHit.Height, likeHit.ToString());
        int clickNearEdge = likeHit.Left + (int)Math.Ceiling(4 * windowDpi / 96d);
        DispatchControlEvent(table, "OnCellMouseClick", new DataGridViewCellMouseEventArgs(like, 0,
            clickNearEdge, likeCell.Height / 2, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)));
        CheckVisual("Clicking the visible heart near the edge of its hit area adds the song to Favorites", Library.IsFavorite(first));
        int add = table.Columns["SongAdd"].Index;
        Rectangle addCell = table.GetCellDisplayRectangle(add, 0, false);
        DispatchControlEvent(table, "OnCellMouseEnter", new DataGridViewCellEventArgs(add, 0));
        DispatchControlEvent(table, "OnCellMouseClick", new DataGridViewCellMouseEventArgs(add, 0,
            addCell.Width / 2, addCell.Height / 2, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)));
        var menu = Field<ContextMenuStrip>("songAddMenu");
        CheckVisual("The add icon opens localized commands for the existing queue and playlists",
            menu.Visible && menu.Items.Count >= 2 && menu.Items.Cast<ToolStripItem>().All(item => item.Text.Any(c => c > 127)));
        if (menu.Visible) { SaveImage(menu, "Song-Add-Menu.png"); menu.Close(); }
        query.Focus();
        DispatchControlEvent(table, "OnMouseLeave", EventArgs.Empty);
        await Task.Delay(50);
        using (var likedRest = new Bitmap(table.Width, table.Height))
        {
            PaintNativeImage(table.Handle, likedRest, "liked song at rest");
            CheckVisual("The saved favorite remains recorded while its idle icon is hidden", Library.IsFavorite(first) &&
                InkPixels(likedRest, InsetCell(table, like, 0)) == 0);
        }
        VerifySearchAlignment("Compact search review");
        VerifySearchHistory(table, query);
    }

    private static void VerifySearchHistory(DataGridView table, TextBox query)
    {
        var submit = Field<Button>("search");
        var source = Field<ComboBox>("searchSource");
        const string prompt = "Enter an artist, song title, or part of a title.";
        query.Text = "";
        source.SelectedIndex = 1;
        submit.PerformClick();
        CheckVisual("The magnifier submits through the search validation path", Field<string>("statusKey") == prompt);
        Invoke("SetStatus", "Ready", false, new object[0]);
        DispatchControlEvent(query, "OnKeyDown", new KeyEventArgs(Keys.Enter));
        CheckVisual("Enter submits the focused search without a separate button", Field<string>("statusKey") == prompt);
        Invoke("SetStatus", "Ready", false, new object[0]);
        query.Text = "保留的原搜索词";
        var original = table.Rows.Cast<DataGridViewRow>().Select(row => row.DataBoundItem).ToArray();
        var back = (Button)form.Controls.Find("WorkspaceBack", true).Single();
        var forward = (Button)form.Controls.Find("WorkspaceForward", true).Single();
        Rectangle backBounds = back.RectangleToScreen(back.ClientRectangle);
        Rectangle forwardBounds = forward.RectangleToScreen(forward.ClientRectangle);
        Rectangle inputBounds = query.Parent.RectangleToScreen(query.Parent.ClientRectangle);
        CheckVisual("History chevrons precede the search field and reflect the initial route",
            back.Visible && forward.Visible && back.Enabled == initialWorkspaceIsHome && !forward.Enabled &&
            backBounds.Right <= forwardBounds.Left && forwardBounds.Right <= inputBounds.Left &&
            !String.IsNullOrWhiteSpace(back.AccessibleName) && !String.IsNullOrWhiteSpace(forward.AccessibleName));
        var recent = (Button)form.Controls.Find("SidebarRecent", true).Single();
        recent.PerformClick();
        recent.PerformClick();
        CheckVisual("History arrows remain usable on Recently Played while search and source are hidden",
            Field<string>("libraryPage") == "Recent" && back.Enabled && !forward.Enabled &&
            !source.Visible && !query.Visible && !submit.Visible);
        Field<Button>("sidebarSettings").PerformClick();
        CheckVisual("The workspace records Settings as a visited page", back.Enabled &&
            form.Controls.Find("SettingsPage", true).Single().Visible);
        back.PerformClick();
        CheckVisual("Back returns from Settings to Recently Played", Field<string>("libraryPage") == "Recent" &&
            !form.Controls.Find("SettingsPage", true).Single().Visible && forward.Enabled);
        back.PerformClick();
        CheckVisual("Back restores the keyword, source and same result objects",
            Field<string>("libraryPage") == "Search" && back.Enabled == initialWorkspaceIsHome &&
            forward.Enabled && source.SelectedIndex == 1 &&
            query.Text == "保留的原搜索词" && query.Visible && table.Rows.Cast<DataGridViewRow>()
                .Select(row => row.DataBoundItem).SequenceEqual(original));
        SaveImage(form, "Compact-Search-and-History.png");
        forward.PerformClick();
        CheckVisual("Forward revisits Recently Played", Field<string>("libraryPage") == "Recent");
        ((Button)form.Controls.Find("SidebarFavorites", true).Single()).PerformClick();
        CheckVisual("Opening a new page after going back clears the forward route", Field<string>("libraryPage") == "Favorites" && !forward.Enabled);
    }

    private static Rectangle InsetCell(DataGridView table, int column, int row)
    {
        Rectangle cell = table.GetCellDisplayRectangle(column, row, true);
        if (cell.Width < 16 || cell.Height < 16) return Rectangle.Empty;
        return Rectangle.Inflate(cell, -5, -5);
    }

    private static int InkPixels(Bitmap image, Rectangle bounds)
    {
        Rectangle inkBounds;
        return InkPixels(image, bounds, out inkBounds);
    }

    private static int InkPixels(Bitmap image, Rectangle bounds, out Rectangle inkBounds)
    {
        inkBounds = Rectangle.Empty;
        if (bounds.IsEmpty) return 0;
        Color background = image.GetPixel(bounds.Left, bounds.Top);
        int ink = 0;
        int left = bounds.Right, top = bounds.Bottom, right = bounds.Left, bottom = bounds.Top;
        for (int y = bounds.Top; y < bounds.Bottom; y++)
            for (int x = bounds.Left; x < bounds.Right; x++)
            {
                Color pixel = image.GetPixel(x, y);
                if (Math.Abs(background.R - pixel.R) + Math.Abs(background.G - pixel.G) + Math.Abs(background.B - pixel.B) > 100)
                {
                    ink++;
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x + 1);
                    bottom = y + 1;
                }
            }
        if (ink > 0) inkBounds = Rectangle.FromLTRB(left, top, right, bottom);
        return ink;
    }

    private static bool RegionMatches(Bitmap left, Bitmap right, Rectangle bounds)
    {
        for (int y = bounds.Top; y < bounds.Bottom; y++)
            for (int x = bounds.Left; x < bounds.Right; x++)
                if (left.GetPixel(x, y) != right.GetPixel(x, y)) return false;
        return true;
    }

    private static async Task VerifyNewNavigation()
    {
        Check("Search has no duplicate top-right Me button", form.Controls.Find("OpenMeMenu", true).Length == 0);
        var sidebar = Field<Control>("navigationSurface");
        var toggle = Field<Button>("sidebarToggle");
        int expanded = sidebar.Width;
        toggle.PerformClick();
        await Task.Delay(100);
        Check("Sidebar collapses manually and keeps an accessible label", sidebar.Width < expanded &&
            toggle.Visible && !String.IsNullOrWhiteSpace(toggle.AccessibleName));
        SaveImage(form, "Workspace-Sidebar-Collapsed.png");
        toggle.PerformClick();
        await Task.Delay(100);
        Check("Sidebar expands to its original width", sidebar.Width == expanded);
        Field<Button>("sidebarSettings").PerformClick();
        Check("Settings are part of the same workspace", form.Controls.Find("SettingsPage", true).Single().Visible &&
            !Field<Control>("layout").Visible && Field<Control>("playerHost").Visible);
        ComboBox close = (ComboBox)form.Controls.Find("CloseWindowBehavior", true).Single();
        Check("Close-to-tray is selected by default", close.SelectedIndex == 0);
        SaveImage(form, "Settings-General.png");
        ((Button)form.Controls.Find("SettingsTabFiles", true).Single()).PerformClick();
        TextBox lyrics = (TextBox)form.Controls.Find("SettingsLyricsFolder", true).Single();
        Check("Lyrics has the separate Windows Music destination", lyrics.ReadOnly &&
            lyrics.Text == Environment.GetFolderPath(Environment.SpecialFolder.MyMusic, Environment.SpecialFolderOption.DoNotVerify) &&
            form.Controls.Find("SettingsLyricsFolderBrowse", true).Length == 1);
        SaveImage(form, "Settings-Downloads-And-Cache.png");
        Invoke("ShowLibraryPage", "Search");
        form.Close();
        Check("Title close hides the window in the system tray without disposal", !form.Visible && !form.IsDisposed && Field<NotifyIcon>("trayIcon").Visible);
        Invoke("RestoreFromTray");
        Check("Restore from tray returns the same workspace", form.Visible && !Field<NotifyIcon>("trayIcon").Visible);
        DataGridView grid = Field<DataGridView>("results");
        DispatchControlEvent(grid, "OnCellMouseEnter", new DataGridViewCellEventArgs(grid.Columns["Title"].Index, 1));
        Check("A song-row mouse-enter event activates the hover state", Field<int>("hoveredSongRow") == 1);
        SaveImage(form, "Workspace-Track-Hover.png");
        int actionColumn = grid.Columns["SongActions"].Index;
        grid.CurrentCell = grid.Rows[1].Cells[actionColumn];
        grid.Focus();
        grid.GetType().GetMethod("ProcessDataGridViewKey", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(grid, new object[] { new KeyEventArgs(Keys.Left) });
        grid.CurrentCell = grid.Rows[1].Cells[actionColumn];
        bool handled = (bool)grid.GetType().GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(grid, new object[] { Keys.Enter });
        ContextMenuStrip songMenu = Field<ContextMenuStrip>("resultMenu");
        Check("Keyboard activates the row's more-actions menu", handled && songMenu.Visible &&
            songMenu.Items.Find("DownloadLyricsMenu", false).Length == 1);
        songMenu.Close();
        DispatchControlEvent(grid, "OnMouseLeave", EventArgs.Empty);
        Check("Mouse exit restores the resting row", Field<int>("hoveredSongRow") == -1);
        grid.CurrentCell = grid.Rows[0].Cells["Title"];
        await Task.Delay(120);
    }

    private static async Task VerifyDownloadFolderSettings(string data)
    {
        string destination = Path.Combine(output, "ChosenDownloadFolder");
        await ExerciseDownloadFolderDialog(destination, true);
        Check("Apply saves the chosen download folder in active settings and on disk",
            Field<string>("outputDir") == destination && ReadSavedDownloadFolder(data) == destination);
        await ExerciseDownloadFolderDialog(Path.Combine(output, "CancelledDownloadFolder"), false);
        Check("Cancelling a changed folder preserves the previously applied path",
            Field<string>("outputDir") == destination && ReadSavedDownloadFolder(data) == destination);
    }

    private static string ReadSavedDownloadFolder(string data)
    {
        var saved = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
            File.ReadAllText(Path.Combine(data, "settings.json")));
        return Convert.ToString(saved["OutputDirectory"]);
    }

    private static async Task ExerciseDownloadFolderDialog(string selectedPath, bool apply)
    {
        using (Form dialog = (Form)Invoke("CreateDownloadFolderWindow"))
        {
            var result = new TaskCompletionSource<DialogResult>();
            form.BeginInvoke((MethodInvoker)delegate
            {
                try { result.TrySetResult(dialog.ShowDialog(form)); }
                catch (Exception error) { result.TrySetException(error); }
            });
            try
            {
                Check("Download-folder settings opens in its own native dialog",
                    await Until(() => dialog.Visible, 1600) && dialog.Name == "DownloadFolderWindow");
                TextBox path = (TextBox)dialog.Controls.Find("DownloadFolderPath", true).Single();
                Button browse = (Button)dialog.Controls.Find("BrowseDownloadFolder", true).Single();
                Button applyButton = (Button)dialog.Controls.Find("ApplyDownloadFolder", true).Single();
                Button cancel = (Button)dialog.Controls.Find("CancelDownloadFolder", true).Single();
                if (apply)
                {
                    Check("Download-folder path is read-only and square beside rounded actions",
                        path.Text == Field<string>("outputDir") && path.ReadOnly &&
                        path.BorderStyle == BorderStyle.FixedSingle && path.Region == null &&
                        HasRoundedFace(browse) && HasRoundedFace(applyButton) && HasRoundedFace(cancel) &&
                        ReferenceEquals(dialog.AcceptButton, applyButton) && ReferenceEquals(dialog.CancelButton, cancel));
                    SaveImage(dialog, "DownloadFolderSettings.png");
                }
                // Set the same field as the native picker while leaving the real apply/cancel handlers in charge.
                path.Text = selectedPath;
                (apply ? applyButton : cancel).PerformClick();
                Check("Download-folder dialog " + (apply ? "applies" : "cancels") + " through its actual button",
                    await Until(() => result.Task.IsCompleted, 1600) && result.Task.Status == TaskStatus.RanToCompletion &&
                    result.Task.Result == (apply ? DialogResult.OK : DialogResult.Cancel));
            }
            finally { if (dialog.Visible) dialog.Close(); }
        }
    }

    private static void VerifyReadableCells(string language, int points)
    {
        Label brand = Field<Label>("brandTitle");
        Control icon = Field<Control>("brandIcon");
        int sidebarWidth = Field<Control>("navigationSurface").Width;
        Size brandText = TextRenderer.MeasureText(brand.Text, brand.Font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        bool iconOnly = !brand.Visible && sidebarWidth <= (int)Math.Round(windowDpi / 96d * 62) + 2;
        bool fits = brand.Visible && Inside(brand) && brand.Width >= brandText.Width && brand.Height >= brandText.Height;
        Check(language + " " + points + "pt brand is fully readable in the expanded sidebar",
            Inside(icon) && (iconOnly || fits),
            new { brandWidth = brand.Width, brandHeight = brand.Height, textWidth = brandText.Width, textHeight = brandText.Height, sidebarWidth = sidebarWidth });
        DataGridView grid = Field<DataGridView>("results");
        DataGridViewCell cell = grid.Rows[0].Cells["State"];
        string text = Convert.ToString(cell.FormattedValue);
        DataGridViewCellStyle style = cell.InheritedStyle;
        Size needed = TextRenderer.MeasureText(text, style.Font ?? grid.Font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        int available = cell.Size.Width - style.Padding.Horizontal - 4;
        Check(language + " " + points + "pt completed status fits its column",
            !String.IsNullOrWhiteSpace(text) && needed.Width <= available,
            new { text = text, textWidth = needed.Width, available = available });
    }

    private static void VerifySidebarCaptions(string language, int points)
    {
        Button local = (Button)form.Controls.Find("SidebarLocal", true).Single();
        string visibleName = language == "en" ? "Local & Downloads" : language == "zh-CN" ? "本地和下载" : "本機與下載";
        string accessibleName = language == "en" ? "Local and downloads" : visibleName;
        var captions = new[] { "Search", "Favorites", "Recent", "Local", "Playlist" }.Select(page =>
        {
            Button button = (Button)form.Controls.Find("Sidebar" + page, true).Single();
            bool caption = (bool)button.GetType().GetProperty("ShowCaption", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(button, null);
            int captionChrome = (int)button.GetType().GetField("CaptionChromeWidth", BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue();
            int available = button.Width - (int)Math.Ceiling(windowDpi / 96d * captionChrome);
            int needed = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
            return new { page, caption, available, needed, text = button.Text };
        }).ToArray();
        Check(language + " " + points + "pt full navigation captions and accessible names",
            local.Text == visibleName && local.AccessibleName == accessibleName &&
            captions.All(item => !item.caption || item.needed <= item.available + 1),
            new { expected = visibleName, actual = local.Text, accessibleName = local.AccessibleName, captions });
    }

    private static void SaveImage(Control control, string name)
    {
        using (Bitmap image = new Bitmap(control.Width, control.Height))
        {
            if (control is ToolStripDropDown)
                control.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            else PaintNativeImage(control.Handle, image, name);
            image.Save(Path.Combine(output, name), ImageFormat.Png);
        }
    }

    private static void SaveNativeImage(IntPtr window, Size size, string name)
    {
        using (var image = new Bitmap(size.Width, size.Height))
        {
            PaintNativeImage(window, image, name);
            image.Save(Path.Combine(output, name), ImageFormat.Png);
        }
    }

    private static void PaintNativeImage(IntPtr window, Bitmap image, string name)
    {
        using (Graphics graphics = Graphics.FromImage(image))
        {
            IntPtr device = graphics.GetHdc();
            bool captured;
            try { captured = PrintWindow(window, device, 2) || PrintWindow(window, device, 0); }
            finally { graphics.ReleaseHdc(device); }
            if (!captured) throw new InvalidOperationException("Native capture failed: " + name);
        }
    }
}
