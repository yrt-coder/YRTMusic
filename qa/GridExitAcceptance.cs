// YRT-GPT. Exercise actual Windows form and grid teardown against the built application.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class GridExitAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int ShowWithoutActivation = 4;
    private static readonly List<string> checks = new List<string>();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [STAThread]
    private static int Main(string[] args)
    {
        string evidence = Path.GetFullPath(args[0]);
        string data = Path.Combine(evidence, "Workspace");
        Directory.CreateDirectory(data);
        var json = new JavaScriptSerializer();
        File.WriteAllText(Path.Combine(data, "settings.json"), json.Serialize(new
        {
            Language = "en", ReadingPoints = 14, ThemeMode = "System",
            Volume = 0, CacheDirectory = Path.Combine(evidence, "Cache")
        }));
        string application = typeof(MainForm).Assembly.Location;
        string before = Hash(application);
        string error = null;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        try
        {
            VerifyExplicitExit(data);
            VerifyDisposingUnshownWindow(data);
            foreach (string name in new[] { "library.lock", "playlists.lock", "playback-queue.json.lock" })
                using (var lease = new FileStream(Path.Combine(data, name), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Check("Closing releases " + name, lease.CanWrite);
        }
        catch (Exception failure) { error = failure.ToString(); }
        string after = Hash(application);
        bool passed = error == null && before == after;
        File.WriteAllText(Path.Combine(evidence, "GridExitAcceptance.json"), json.Serialize(new
        {
            schemaVersion = 1, passed, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            applicationSha256 = before, applicationSha256After = after, executionScope = "WindowsHostOffscreen",
            fixtureOnly = true, actualNetwork = false, checks, error, checkedAtUtc = DateTime.UtcNow.ToString("o")
        }));
        Console.WriteLine(passed ? "Grid exit acceptance passed (" + checks.Count + " checks)." : error);
        return passed ? 0 : 1;
    }

    private static void VerifyExplicitExit(string data)
    {
        var form = new MainForm(data, Path.Combine(data, "Downloads"));
        DataGridView results = Field<DataGridView>(form, "results");
        DataGridView queue = Field<DataGridView>(form, "playbackQueueGrid");
        var tracks = Enumerable.Range(1, 24).Select(i => new MusicItem
        {
            Title = "Exit regression sample " + i, Artist = "YRT-GPT", ProviderId = "local",
            SourceId = "exit-regression-" + i, DurationSeconds = 60, State = "Completed",
            FilePath = Path.Combine(data, "ExitRegression" + i + ".wav")
        }).ToArray();
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.Manual;
        Rectangle area = SystemInformation.VirtualScreen;
        form.Location = new Point(area.Left - form.Width - 100, area.Top);
        ShowWindow(form.Handle, ShowWithoutActivation);
        form.Show();
        Application.DoEvents();
        try
        {
            Call(form, "AppendSearchRows", new object[] { tracks });
            Call(form, "QueueTracks", tracks, false);
            Call(form, "TogglePlaybackQueue");
            Check("Both native grids are visible and populated before exit",
                results.Visible && queue.Visible && results.RowCount == tracks.Length && queue.RowCount == tracks.Length);
            results.CurrentCell = results.Rows[12].Cells["Title"];
            queue.CurrentCell = queue.Rows[12].Cells[0];
            results.FirstDisplayedScrollingRowIndex = 12;
            queue.FirstDisplayedScrollingRowIndex = 12;
            form.Close();
            Check("Default close hides the populated window in the tray without disposing either grid",
                !form.IsDisposed && !form.Visible && !results.IsDisposed && !queue.IsDisposed);
            Check("Default tray close preserves both row collections",
                results.RowCount == tracks.Length && queue.RowCount == tracks.Length);
            form.Show();
            Application.DoEvents();
            var file = (ToolStripMenuItem)form.MainMenuStrip.Items[0];
            if (file.Name == "WorkspaceMenu") file = (ToolStripMenuItem)file.DropDownItems[0];
            ((ToolStripMenuItem)file.DropDownItems[file.DropDownItems.Count - 1]).PerformClick();
            Check("File menu Exit disposes the shown main form and both populated grids",
                form.IsDisposed && results.IsDisposed && queue.IsDisposed);
        }
        finally { form.Dispose(); }
    }

    private static void VerifyDisposingUnshownWindow(string data)
    {
        var reopened = new MainForm(data, Path.Combine(data, "Downloads"));
        DataGridView results = Field<DataGridView>(reopened, "results");
        DataGridView queue = Field<DataGridView>(reopened, "playbackQueueGrid");
        try
        {
            Check("Never-shown workspace restores the saved playback queue before teardown",
                !reopened.Visible && results.ColumnCount != 0 && queue.RowCount == 24);
        }
        finally { reopened.Dispose(); }
        Check("Never-shown workspace and both grids dispose without a native layout error",
            reopened.IsDisposed && results.IsDisposed && queue.IsDisposed);
    }

    private static string Hash(string path)
    {
        using (FileStream stream = File.OpenRead(path))
        using (SHA256 hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }

    private static T Field<T>(MainForm form, string name)
    {
        return (T)typeof(MainForm).GetField(name, Hidden).GetValue(form);
    }

    private static void Call(MainForm form, string name, params object[] arguments)
    {
        typeof(MainForm).GetMethod(name, Hidden).Invoke(form, arguments);
    }

    private static void Check(string name, bool passed)
    {
        if (!passed) throw new InvalidOperationException(name);
        checks.Add(name);
    }
}
