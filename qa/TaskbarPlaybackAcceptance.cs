using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class TaskbarPlaybackAcceptance
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const int CommandMessage = 0x0111, ThumbClicked = 0x1800;
    private const int Previous = 0x7651, PlayPause = 0x7652, Next = 0x7653;
    private static MainForm form;
    private static string failure, evidence;
    private static readonly List<string> checks = new List<string>();
    private static int explorerMessages;
    private static bool explorerFixtureAvailable, explorerToolbarRegistered, taskbarElementFound;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string caption);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    private sealed class ExplorerMessageObserver : NativeWindow, IDisposable
    {
        private readonly uint ready = RegisterWindowMessage("TaskbarButtonCreated");
        public ExplorerMessageObserver(IntPtr window) { AssignHandle(window); }
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == ready) explorerMessages++;
        }
        public void Dispose() { ReleaseHandle(); }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        evidence = Path.GetFullPath(args[0]);
        bool explorer = args.Length > 1 && args[1] == "--explorer";
        string title = "YRT Music taskbar QA " + Guid.NewGuid().ToString("N").Substring(0, 8);
        string path = typeof(MainForm).Assembly.Location;
        string before = Hash(path);
        string data = Path.Combine(evidence, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), new JavaScriptSerializer().Serialize(new
        {
            Language = "en", Volume = 0, CacheDirectory = Path.Combine(data, "Cache"), ThemeMode = "Light"
        }));
        try
        {
            if (explorer) Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID("YrtMusic.QA.Taskbar." + Guid.NewGuid().ToString("N")));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs args2)
            {
                failure = args2.Exception.ToString();
                Application.ExitThread();
            };
            IntPtr handle;
            using (form = new MainForm(data, Path.Combine(evidence, "Downloads")))
            {
                typeof(MainForm).GetField("homeRequest", Private).SetValue(form, new CancellationTokenSource());
                form.Text = title;
                form.StartPosition = FormStartPosition.Manual;
                if (explorer) form.Location = new Point(-27000, -27000);
                handle = form.Handle;
                if (explorer) RunExplorer(handle, title);
                else
                {
                    form.Shown += async delegate
                    {
                        try { await TestPlaybackAsync(); }
                        catch (Exception error) { failure = error.ToString(); }
                        finally { if (!form.IsDisposed) Call("RequestExit"); }
                    };
                    Application.Run(form);
                }
            }
            if (failure == null) Check(!IsWindow(handle), "The fixture destroys its own HWND on exit");
        }
        catch (Exception error) { failure = error.ToString(); }
        string after = Hash(path);
        bool passed = failure == null && before == after;
        File.WriteAllText(Path.Combine(evidence, "TaskbarPlaybackAcceptance.json"), new JavaScriptSerializer().Serialize(new
        {
            passed, applicationSha256 = before, applicationSha256After = after, checks, error = failure,
            scope = explorer ? "Real Explorer registration with a minimized, non-activating unique fixture. UIA lookup is read-only. No hover or pointer action."
                : "Private Windows desktop exercises native WM_COMMAND delivery and the real application audio player. Explorer is not present.",
            explorerFixtureAvailable, explorerMessages, explorerToolbarRegistered, taskbarElementFound,
        }));
        return passed ? 0 : 1;
    }

    private static void RunExplorer(IntPtr handle, string title)
    {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        explorerFixtureAvailable = tray != IntPtr.Zero;
        Check(explorerFixtureAvailable, "Windows Explorer taskbar is accessible in the current desktop session");
        using (var observer = new ExplorerMessageObserver(handle))
        using (var timer = new System.Windows.Forms.Timer { Interval = 70 })
        {
            // The unique app window is present in Explorer only during this probe, but never activated.
            const int extendedStyleIndex = -20, showMinimizedNoActivate = 7;
            const long appWindow = 0x00040000, noActivate = 0x08000000;
            long style = GetWindowLongPtr(handle, extendedStyleIndex).ToInt64();
            SetWindowLongPtr(handle, extendedStyleIndex, new IntPtr(style | appWindow | noActivate));
            var elapsed = Stopwatch.StartNew();
            timer.Tick += delegate
            {
                if (explorerMessages == 0 && elapsed.ElapsedMilliseconds < 6500) return;
                timer.Stop();
                try
                {
                    Check(GetForegroundWindow() != handle && IsIconic(handle), "Explorer fixture remained minimized without activation");
                    Check(explorerMessages > 0, "Explorer sent the real TaskbarButtonCreated message");
                    explorerToolbarRegistered = Field<object>("taskbarPlayback") != null;
                    Check(explorerToolbarRegistered, "Explorer accepted the native thumbnail toolbar registration");
                    taskbarElementFound = HasTaskbarFixtureName(tray, title);
                }
                catch (Exception error) { failure = error.ToString(); }
                finally { ShowWindow(handle, 0); Application.ExitThread(); }
            };
            ShowWindow(handle, showMinimizedNoActivate);
            timer.Start();
            Application.Run();
        }
    }

    private static bool HasTaskbarFixtureName(IntPtr tray, string title)
    {
        try
        {
            var root = AutomationElement.FromHandle(tray);
            return root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, title)) != null;
        }
        catch (ElementNotAvailableException) { return false; }
        catch (COMException) { return false; }
    }

    private static async Task TestPlaybackAsync()
    {
        await (Task)Field<object>("audioCacheInitialization");
        MusicItem[] tracks = { Fixture("First", 120), Fixture("Middle", 196), Fixture("Last", 275) };
        Call("QueueTracks", tracks, false);
        await (Task)Call("PlayQueueIndexAsync", 1);
        Check(await Until(() => Playing(1), 8000), "The real audio player starts the middle test song");

        long generation = Snapshot.Generation;
        SendThumb(PlayPause, 0);
        SendThumb(0x76ff, ThumbClicked);
        await Task.Delay(120);
        Check(Playing(1) && Snapshot.Generation == generation, "Unrelated WM_COMMAND messages leave playback untouched");

        SendThumb(PlayPause, ThumbClicked);
        Check(await Until(() => Snapshot.State == "Paused", 3500) && Snapshot.Generation == generation,
            "The taskbar play/pause notification pauses the current song");
        VerifyButtonState(true, true, true, "Play");
        SendThumb(PlayPause, ThumbClicked);
        Check(await Until(() => Playing(1), 3500) && Snapshot.Generation == generation,
            "The taskbar play/pause notification resumes the same audio generation");
        VerifyButtonState(true, true, true, "Pause");

        SendThumb(Previous, ThumbClicked);
        Check(await Until(() => Playing(0), 8000), "The taskbar previous notification plays the first song");
        VerifyButtonState(false, true, true, "Pause");
        ShowWindow(form.Handle, 6);
        Check(IsIconic(form.Handle), "The application was minimized to the taskbar without closing");
        SendThumb(Next, ThumbClicked);
        Check(await Until(() => Playing(1), 8000) && IsIconic(form.Handle),
            "The taskbar next notification advances without restoring the window");
        SendThumb(Next, ThumbClicked);
        Check(await Until(() => Playing(2), 8000) && IsIconic(form.Handle),
            "Next advances once more while the application is minimized");
        VerifyButtonState(true, true, false, "Pause");
        ShowWindow(form.Handle, 9);
        Check(!IsIconic(form.Handle) && Playing(2), "Restoring the window keeps the selected song playing");
    }

    private static void VerifyButtonState(bool previous, bool play, bool next, string middleTooltip)
    {
        Array buttons = (Array)Call("TaskbarPlaybackButtons");
        bool[] enabled = { previous, play, next };
        int[] ids = { Previous, PlayPause, Next };
        try
        {
            Check(buttons.Length == ids.Length, "The taskbar thumbnail toolbar contains exactly three buttons");
            for (int i = 0; i < ids.Length; i++)
            {
                object button = buttons.GetValue(i);
                Check(Convert.ToInt32(ButtonField(button, "Id")) == ids[i] &&
                    ((Convert.ToInt32(ButtonField(button, "Flags")) & 1) == 0) == enabled[i] &&
                    (IntPtr)ButtonField(button, "Icon") != IntPtr.Zero,
                    "Native button " + i + " keeps its position, enabled state and icon");
            }
            Check((string)ButtonField(buttons.GetValue(1), "Tooltip") == middleTooltip,
                "The taskbar middle button says " + middleTooltip + " for the current playback state");
        }
        finally
        {
            foreach (object button in buttons)
            {
                IntPtr icon = (IntPtr)ButtonField(button, "Icon");
                if (icon != IntPtr.Zero) DestroyIcon(icon);
            }
        }
    }

    private static void SendThumb(int id, int notification) { SendMessage(form.Handle, CommandMessage, new IntPtr((notification << 16) | id), IntPtr.Zero); }
    private static object ButtonField(object button, string field) { return button.GetType().GetField(field, Members).GetValue(button); }
    private static PlaybackSnapshot Snapshot { get { return Field<PlaybackSnapshot>("playback"); } }
    private static bool Playing(int index)
    {
        return Field<int>("sequentialIndex") == index && Snapshot.State == "Playing" && Snapshot.PositionSeconds > .20;
    }
    private static async Task<bool> Until(Func<bool> condition, int timeout)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < timeout) await Task.Delay(25);
        return condition();
    }
    private static MusicItem Fixture(string name, int hertz)
    {
        string path = Path.Combine(evidence, name + ".wav");
        const int rate = 16000, samples = rate * 35;
        using (var wave = new BinaryWriter(File.Create(path), Encoding.ASCII))
        {
            wave.Write(Encoding.ASCII.GetBytes("RIFF")); wave.Write(36 + samples * 2);
            wave.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); wave.Write(16);
            wave.Write((short)1); wave.Write((short)1); wave.Write(rate);
            wave.Write(rate * 2); wave.Write((short)2); wave.Write((short)16);
            wave.Write(Encoding.ASCII.GetBytes("data")); wave.Write(samples * 2);
            for (int i = 0; i < samples; i++) wave.Write((short)(Math.Sin(i * 2 * Math.PI * hertz / rate) * 1100));
        }
        return Field<LibraryStore>("library").ImportFile(path, name, "Taskbar QA").ToMusicItem();
    }
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        checks.Add(name);
    }
    private static T Field<T>(string field) { return (T)typeof(MainForm).GetField(field, Private).GetValue(form); }
    private static object Call(string method, params object[] args)
    {
        try { return typeof(MainForm).GetMethod(method, Private).Invoke(form, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }
    private static string Hash(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
}
