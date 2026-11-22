// YRT-GPT. Exercise the tray popup and real playback on a private Windows desktop.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]

internal static class TrayMenuAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<object> Checks = new List<object>();
    private static MainForm form;
    private static string evidence, failure;
    private static bool passed = true;
    private static int dpi;

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr first, IntPtr second);

    [STAThread]
    private static int Main(string[] args)
    {
        evidence = Path.GetFullPath(args[0]);
        string settings = Path.Combine(evidence, "Data");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            using (form = new MainForm(settings, Path.Combine(evidence, "Downloads")))
            {
                form.ShowInTaskbar = false;
                form.Load += delegate { Call("ShowLibraryPage", "Search"); };
                form.Shown += async delegate
                {
                    try { await Run(settings); }
                    catch (Exception error) { failure = error.ToString(); }
                    finally { if (!form.IsDisposed) Call("RequestExit"); }
                };
                Application.Run(form);
            }
        }
        catch (Exception error) { failure = error.ToString(); }

        passed &= failure == null;
        File.WriteAllText(Path.Combine(evidence, "TrayMenuAcceptance.json"), new JavaScriptSerializer().Serialize(new
        {
            passed,
            failure,
            applicationSha256 = args[1],
            theme = args[2],
            language = args[3],
            dpi,
            desktop = "isolated Windows desktop",
            checks = Checks
        }));
        return passed ? 0 : 1;
    }

    private static async Task Run(string data)
    {
        dpi = form.DeviceDpi;
        var tray = Field<NotifyIcon>("trayIcon");
        var menu = Field<ContextMenuStrip>("trayMenu");
        Check("The notification icon uses this native popup", tray != null && menu != null && tray.ContextMenuStrip == menu);
        if (tray == null || menu == null) return;
        await Task.Yield();
        bool iconAtStartup = tray.Visible;

        Call("HideWorkspaceHome");
        var library = Field<LibraryStore>("library");
        MusicItem first = library.ImportFile(Path.Combine(data, "First.wav"), "Moonlit Terrace", "YRT Music QA").ToMusicItem();
        MusicItem second = library.ImportFile(Path.Combine(data, "Second.wav"), "After the Rain", "YRT Music QA").ToMusicItem();
        Call("QueueTracks", new[] { first, second }, false);

        form.Close();
        Check("Window Close preserves the player and shows its tray icon", !form.Visible && !form.IsDisposed && tray.Visible);
        Open(menu);
        Check("The same native popup opens with the main window hidden", menu.Visible && !form.Visible);
        if (!menu.Visible) return;

        var host = menu.Items.Find("TrayNowPlayingHost", false).OfType<ToolStripControlHost>().SingleOrDefault();
        Check("Tray popup provides a hosted now-playing panel", host != null);
        if (host == null) return;
        Control panel = host.Control;
        Button previous = Find<Button>(panel, "TrayPrevious"), play = Find<Button>(panel, "TrayPlayPause"),
            next = Find<Button>(panel, "TrayNext"), favorite = Find<Button>(panel, "TrayFavorite"),
            mode = Find<Button>(panel, "TrayMode");
        Control track = Find<Control>(panel, "TrayTrack"), volume = Find<Control>(panel, "TrayVolume");
        var lyrics = Item(menu, "TrayLyrics");
        var settings = Item(menu, "TraySettings");
        var restore = Item(menu, "TrayRestore");
        var exit = Item(menu, "TrayExit");
        Check("Playback controls, track label, and volume are attached to the popup",
            new Control[] { previous, play, next, favorite, mode, track, volume }.All(control => control != null && control.Visible));
        Check("Lyrics, Settings, Open, and Exit are accessible popup commands",
            new[] { lyrics, settings, restore, exit }.All(item => item != null && item.Available && !String.IsNullOrWhiteSpace(item.Text)));
        if (!passed) return;

        Check("The notification icon remains visible while the main window is open", iconAtStartup);
        int logicalWidth = (int)Math.Round(menu.Width * 96d / dpi);
        int logicalHeight = (int)Math.Round(menu.Height * 96d / dpi);
        Check("The tray menu fits a compact column at the active Windows DPI",
            logicalWidth <= 222 && logicalHeight <= 219, new { logicalWidth, logicalHeight, menu.Width, menu.Height });
        Check("The four commands retain complete labels and at least 24 logical pixels of height",
            new[] { lyrics, settings, restore, exit }.All(item => item.Height >= 24 * dpi / 96 &&
                TextRenderer.MeasureText(item.Text, item.Font).Width < item.Width - 38 * dpi / 96));

        Rectangle previousBounds = BoundsInScreen(previous), playBounds = BoundsInScreen(play), nextBounds = BoundsInScreen(next);
        Check("Transport buttons sit in the order Previous, Play, Next", previousBounds.Right <= playBounds.Left &&
            playBounds.Right <= nextBounds.Left, new { previousBounds, playBounds, nextBounds });
        Check("Song and volume controls are below transport", BoundsInScreen(track).Top >= playBounds.Bottom &&
            BoundsInScreen(volume).Top >= BoundsInScreen(track).Bottom);
        Check("All hosted interaction targets have descriptive accessible names",
            new Control[] { previous, play, next, favorite, mode, volume }.All(control => !String.IsNullOrWhiteSpace(control.AccessibleName)));
        Check("Volume exposes a WinForms Slider accessibility role", volume.AccessibilityObject.Role == AccessibleRole.Slider);
        Check("Retained queue can be played from the tray with the main window hidden", play.Enabled && !previous.Enabled);
        MethodInfo dialogKey = menu.GetType().GetMethod("ProcessDialogKey", Hidden);
        bool reachedPlayback = false, reachedCommand = false;
        for (int i = 0; i < 8; i++)
        {
            dialogKey.Invoke(menu, new object[] { Keys.Tab });
            reachedPlayback |= panel.ContainsFocus;
            reachedCommand |= new[] { lyrics, settings, restore, exit }.Any(item => item.Selected);
        }
        Check("Tab can reach hosted playback controls as well as app commands", reachedPlayback && reachedCommand && menu.Visible,
            new { reachedPlayback, reachedCommand });

        string idlePlayName = play.AccessibleName;
        const uint buttonClick = 0x00F5;
        SendMessage(play.Handle, buttonClick, IntPtr.Zero, IntPtr.Zero);
        Check("The Windows button click starts the first real local audio file", await IsPlaying("Moonlit Terrace"), PlaybackDetail());
        Open(menu);
        Check("The popup now displays the active song and the Pause action", track.Text.Contains("Moonlit Terrace") &&
            !String.IsNullOrWhiteSpace(play.AccessibleName) && idlePlayName != play.AccessibleName);
        Capture(menu, "TrayMenu.png");
        Check("The native popup screenshot was saved", File.Exists(Path.Combine(evidence, "TrayMenu.png")));

        play.PerformClick();
        Check("Tray Pause pauses the same track", await WaitFor(() => Snapshot.State == "Paused"), PlaybackDetail());
        Open(menu);
        play.PerformClick();
        Check("Tray Play resumes instead of restarting the queue", await IsPlaying("Moonlit Terrace"), PlaybackDetail());
        Open(menu);
        Check("The first track exposes Next and disables Previous", next.Enabled && !previous.Enabled);
        next.PerformClick();
        Check("Tray Next opens the second real audio file", await IsPlaying("After the Rain"), PlaybackDetail());
        Open(menu);
        Check("The last track exposes Previous and disables Next in order mode", previous.Enabled && !next.Enabled);
        previous.PerformClick();
        Check("Tray Previous returns to the previous track", await IsPlaying("Moonlit Terrace"), PlaybackDetail());

        Open(menu);
        string favoriteName = favorite.AccessibleName;
        favorite.PerformClick();
        Open(menu);
        Check("Tray favorite updates the library and reflects the selected state",
            library.IsFavorite(first) && !String.Equals(favoriteName, favorite.AccessibleName, StringComparison.Ordinal));
        favorite.PerformClick();
        Check("Favorite can be toggled back from the same popup", !library.IsFavorite(first));
        Open(menu);
        string previousMode = Field<object>("playbackMode").ToString();
        string previousModeName = mode.AccessibleName;
        mode.PerformClick();
        Open(menu);
        Check("The menu playback mode updates the real player mode and its label",
            Field<object>("playbackMode").ToString() != previousMode && previousModeName != mode.AccessibleName);

        var volumeValue = volume.GetType().GetProperty("Value");
        Control mainVolume = Field<Control>("playbackVolume");
        int before = (int)volumeValue.GetValue(volume, null);
        KeyEventArgs key = new KeyEventArgs(Keys.Right);
        volume.GetType().GetMethod("OnKeyDown", Hidden).Invoke(volume, new object[] { key });
        int after = (int)volumeValue.GetValue(volume, null);
        Check("Keyboard volume changes are handled and reach the main player",
            key.Handled && after > before && (int)volumeValue.GetValue(mainVolume, null) == after);
        volumeValue.SetValue(mainVolume, 0, null);
        Open(menu);
        Check("On reopening, the menu copies the main player's current volume",
            (int)volumeValue.GetValue(volume, null) == 0);

        dialogKey.Invoke(menu, new object[] { Keys.Escape });
        Check("Escape dismisses the popup while the hidden player keeps playing",
            !menu.Visible && !form.Visible && tray.Visible && Snapshot.State == "Playing");
        Open(menu);
        lyrics.PerformClick();
        Control lyricView = Find<Control>(form, "LyricsDisplayPage");
        Check("Lyrics command restores the app and opens its in-window lyrics", form.Visible &&
            tray.Visible && lyricView != null && lyricView.Visible);
        form.Close();
        Open(menu);
        settings.PerformClick();
        Control settingsView = Find<Control>(form, "SettingsPage");
        Check("Settings command restores the app and opens its settings workspace", form.Visible &&
            tray.Visible && settingsView != null && settingsView.Visible);
        form.WindowState = FormWindowState.Maximized;
        form.WindowState = FormWindowState.Minimized;
        Open(menu);
        restore.PerformClick();
        Check("Open from the tray restores an ordinarily minimized maximized window",
            form.Visible && form.WindowState == FormWindowState.Maximized && tray.Visible);
        form.Close();
        Open(menu);
        restore.PerformClick();
        Check("Open command restores the same main form and keeps the tray icon",
            form.Visible && !form.IsDisposed && form.WindowState == FormWindowState.Maximized && tray.Visible);
        form.Close();
        Open(menu);
        exit.PerformClick();
        Check("Exit command disposes the main form and clears its tray icon",
            form.IsDisposed && Field<NotifyIcon>("trayIcon") == null);
    }

    private static Rectangle BoundsInScreen(Control control)
    {
        return control.RectangleToScreen(control.ClientRectangle);
    }

    private static void Open(ContextMenuStrip menu)
    {
        menu.Close();
        Rectangle available = Screen.FromControl(form).WorkingArea;
        var anchor = new Point(available.Right - 20, available.Bottom - 24);
        menu.Show(anchor, ToolStripDropDownDirection.AboveLeft);
        menu.Update();
    }

    private static ToolStripMenuItem Item(ContextMenuStrip menu, string name)
    {
        return menu.Items.Find(name, true).OfType<ToolStripMenuItem>().SingleOrDefault();
    }

    private static T Find<T>(Control parent, string name) where T : Control
    {
        return parent.Controls.Find(name, true).OfType<T>().SingleOrDefault();
    }

    private static T Field<T>(string name)
    {
        return (T)typeof(MainForm).GetField(name, Hidden).GetValue(form);
    }

    private static object Call(string name, params object[] args)
    {
        try { return typeof(MainForm).GetMethod(name, Hidden).Invoke(form, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }

    private static PlaybackSnapshot Snapshot { get { return Field<PlaybackSnapshot>("playback"); } }

    private static Task<bool> IsPlaying(string title)
    {
        return WaitFor(() => Snapshot.Title.StartsWith(title, StringComparison.Ordinal) &&
            Snapshot.State == "Playing" && Snapshot.PositionSeconds > 0.2);
    }

    private static async Task<bool> WaitFor(Func<bool> predicate)
    {
        var wait = Stopwatch.StartNew();
        while (!predicate() && wait.ElapsedMilliseconds < 4500) await Task.Delay(30);
        return predicate();
    }

    private static object PlaybackDetail()
    {
        return new { Snapshot.State, Snapshot.Title, Snapshot.PositionSeconds, Snapshot.Error };
    }

    private static void Check(string name, bool result, object detail = null)
    {
        passed &= result;
        Checks.Add(new { name, passed = result, detail });
    }

    private static void Capture(Control control, string name)
    {
        using (var image = new Bitmap(control.Width, control.Height))
        using (Graphics canvas = Graphics.FromImage(image))
        {
            IntPtr dc = canvas.GetHdc();
            try
            {
                if (!PrintWindow(control.Handle, dc, 2) && !PrintWindow(control.Handle, dc, 0)) return;
            }
            finally { canvas.ReleaseHdc(dc); }
            image.Save(Path.Combine(evidence, name), ImageFormat.Png);
        }
    }
}
