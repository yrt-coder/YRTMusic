using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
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
    private static bool captureHover, captureControls, probeDwmRecovery, nativeHoverCaptured, fullToolbarVisible;
    private static int nativeThumbnailRequests;
    private static int nativeThumbnailBounds;
    private static string hoverError;
    private static string hoverWindowClass;
    private static bool pointerStayedAtTarget, thumbnailWindowVisible;
    private static string[] nearbyShellWindows = new string[0];
    private static readonly List<object> actualClicks = new List<object>();
    private static int explorerClickCount, lastExplorerButton;
    private static Point ownedPointer;
    private static Rectangle verifiedScreenCard, verifiedScreenCrop;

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
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    private delegate bool WindowCallback(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extraInfo);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeBounds bounds, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmInvalidateIconicBitmaps(IntPtr window);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    private static bool PointerCanBeUsed()
    {
        var data = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
        return GetLastInputInfo(ref data) && unchecked((uint)Environment.TickCount - data.Tick) >= 2600;
    }

    private static void SendPointerMove(Point destination)
    {
        Rectangle desktop = SystemInformation.VirtualScreen;
        int x = (int)Math.Round((destination.X - desktop.Left) * 65535d / Math.Max(1, desktop.Width - 1));
        int y = (int)Math.Round((destination.Y - desktop.Top) * 65535d / Math.Max(1, desktop.Height - 1));
        mouse_event(0xc001, x, y, 0, IntPtr.Zero);
    }

    private sealed class ExplorerMessageObserver : NativeWindow, IDisposable
    {
        private readonly uint ready = RegisterWindowMessage("TaskbarButtonCreated");
        public ExplorerMessageObserver(IntPtr window) { AssignHandle(window); }
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == ready) explorerMessages++;
            if (message.Msg == CommandMessage && ((message.WParam.ToInt64() >> 16) & 0xffff) == ThumbClicked)
            {
                lastExplorerButton = (int)(message.WParam.ToInt64() & 0xffff);
                explorerClickCount++;
            }
            if (message.Msg == 0x0323 && message.Result == IntPtr.Zero)
            {
                nativeThumbnailRequests++;
                nativeThumbnailBounds = unchecked((int)message.LParam.ToInt64());
            }
        }
        public void Dispose() { ReleaseHandle(); }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        evidence = Path.GetFullPath(args[0]);
        captureControls = args.Contains("--capture-controls");
        probeDwmRecovery = args.Contains("--probe-dwm-recovery");
        captureHover = captureControls || args.Contains("--capture-hover");
        bool explorer = probeDwmRecovery || captureHover || args.Contains("--explorer");
        string title = "YRT Music taskbar QA " + Guid.NewGuid().ToString("N").Substring(0, 8);
        string path = typeof(MainForm).Assembly.Location;
        string before = Hash(path);
        string data = Path.Combine(evidence, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), new JavaScriptSerializer().Serialize(new
        {
            Language = captureHover ? "zh-CN" : "en", Volume = 0, CacheDirectory = Path.Combine(data, "Cache"),
            ThemeMode = captureHover ? "Dark" : "Light", Desktop = new { WarmHome = false, AutomaticUpdates = false }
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
        bool passed = failure == null && before == after && (!captureControls ||
            (nativeHoverCaptured && fullToolbarVisible && actualClicks.Count == 2 && hoverError == null));
        File.WriteAllText(Path.Combine(evidence, "TaskbarPlaybackAcceptance.json"), new JavaScriptSerializer().Serialize(new
        {
            passed, applicationSha256 = before, applicationSha256After = after, checks, error = failure,
            scope = captureHover ? "Actual Explorer hover for a minimized, non-activating test window. Only that flyout is captured." :
                explorer ? "Real Explorer registration with a minimized, non-activating unique fixture."
                : "Private Windows desktop exercises native WM_COMMAND delivery and the real application audio player. Explorer is not present.",
            explorerFixtureAvailable, explorerMessages, explorerToolbarRegistered, taskbarElementFound,
            nativeThumbnailRequests, nativeHoverCaptured, hoverError, hoverWindowClass, pointerStayedAtTarget,
            thumbnailWindowVisible, nearbyShellWindows, dpi = checkedDpi, fullToolbarVisible, actualClicks,
        }));
        return passed ? 0 : 1;
    }

    private static void RunExplorer(IntPtr handle, string title)
    {
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        explorerFixtureAvailable = tray != IntPtr.Zero;
        Check(explorerFixtureAvailable, "Windows Explorer taskbar is accessible in the current desktop session");
        var existing = new HashSet<string>(TaskbarButtons(tray).Select(TaskbarButtonId));
        using (var observer = new ExplorerMessageObserver(handle))
        using (var timer = new System.Windows.Forms.Timer { Interval = 70 })
        {
            // The unique app window is present in Explorer only during this probe, but never activated.
            const int extendedStyleIndex = -20, showMinimizedNoActivate = 7;
            const long appWindow = 0x00040000, noActivate = 0x08000000;
            long style = GetWindowLongPtr(handle, extendedStyleIndex).ToInt64();
            SetWindowLongPtr(handle, extendedStyleIndex, new IntPtr(style | appWindow | noActivate));
            var elapsed = Stopwatch.StartNew();
            timer.Tick += async delegate
            {
                if ((explorerMessages == 0 || Field<object>("taskbarPlayback") == null) && elapsed.ElapsedMilliseconds < 6500) return;
                timer.Stop();
                try
                {
                    Check(GetForegroundWindow() != handle && IsIconic(handle), "Explorer fixture remained minimized without activation");
                    Check(explorerMessages > 0, "Explorer sent the real TaskbarButtonCreated message");
                    explorerToolbarRegistered = Field<object>("taskbarPlayback") != null;
                    Check(explorerToolbarRegistered, "Explorer accepted the native thumbnail toolbar registration");
                    var target = FindTaskbarFixture(tray, title);
                    taskbarElementFound = target != null;
                    if (probeDwmRecovery) await TestPreviewWithoutToolbarAsync();
                    else if (captureHover) await CaptureHoverAsync(tray, title, existing);
                }
                catch (Exception error) { failure = error.ToString(); }
                finally { ShowWindow(handle, 0); Application.ExitThread(); }
            };
            ShowWindow(handle, showMinimizedNoActivate);
            timer.Start();
            Application.Run();
        }
    }

    private static async Task TestPreviewWithoutToolbarAsync()
    {
        Call("ReleaseTaskbarToolbar");
        Check(Field<object>("taskbarPlayback") == null, "The fixture has no registered thumbnail toolbar interface");
        Call("QueueTracks", new[] { Fixture("Window preview recovery", 196) }, false);
        await (Task)Call("PlayQueueIndexAsync", 0);
        Check(await Until(() => Playing(0), 6500), "The real player starts an owned local track");
        Check(Field<object>("taskbarPlayback") == null && Field<bool>("taskbarPreviewEnabled"),
            "The song thumbnail enables without a registered playback toolbar");
        using (var small = (Bitmap)Call("RenderTaskbarPreview", 380, 230))
            Check(small != null && small.Width <= 380 && small.Height <= 230,
                "A valid small song thumbnail can be rendered without the COM toolbar");
        ShowWindow(form.Handle, 4); // Show the offscreen fixture without activation, to establish a client size.
        Call("RefreshTaskbarPreview");
        ShowWindow(form.Handle, 7);
        using (var peek = (Bitmap)Call("RenderTaskbarLivePreview"))
            Check(peek != null && peek.Size == Field<Size>("taskbarPreviewClientSize"),
                "The full-window Peek bitmap uses the visible client size");
        SendMessage(form.Handle, 0x031e, IntPtr.Zero, IntPtr.Zero);
        Check(Field<bool>("taskbarPreviewEnabled"), "The song thumbnail rearms after the composition notification");
    }

    private static AutomationElement[] TaskbarButtons(IntPtr tray)
    {
        var shell = AutomationElement.FromHandle(tray);
        return shell.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer"))
            .Cast<AutomationElement>().Where(element => !element.Current.IsOffscreen).ToArray();
    }

    private static string TaskbarButtonId(AutomationElement element)
    {
        return String.Join(".", element.GetRuntimeId());
    }

    private static int checkedDpi;

    private static AutomationElement FindTaskbarFixture(IntPtr window, string title)
    {
        try
        {
            var root = AutomationElement.FromHandle(window);
            if ((root.Current.Name ?? "").Contains(title)) return root;
            string executable = Path.GetFileNameWithoutExtension(Process.GetCurrentProcess().MainModule.FileName);
            return root.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                .FirstOrDefault(element => !element.Current.IsOffscreen &&
                    ((element.Current.Name ?? "").Contains(title) || (element.Current.Name ?? "").Contains(executable)));
        }
        catch (ElementNotAvailableException) { return null; }
        catch (COMException) { return null; }
    }

    private static async Task CaptureHoverAsync(IntPtr tray, string title, HashSet<string> existing)
    {
        checkedDpi = form.DeviceDpi;
        if (captureControls) Check(checkedDpi == 168, "The native capture fixture is on a 175 percent DPI monitor");
        MusicItem[] tracks = { Fixture("First", 120), Fixture("青绿回声", 196), Fixture(captureControls ? "夜航微光" : "Last", 275) };
        tracks[1].Artist = "YRT Studio";
        tracks[2].Artist = "YRT Studio";
        Call("QueueTracks", tracks, false);
        await (Task)Call("PlayQueueIndexAsync", 1);
        Check(await Until(() => Playing(1), 7500), "Explorer fixture is playing its owned local test audio");
        Check(Field<bool>("taskbarPreviewEnabled"), "DWM accepts both iconic thumbnail attributes");
        SaveRenderedPreview("Preview-rendered.png", 380, 230, "青绿回声", "YRT Studio", "播放中");
        AutomationElement button = null;
        await Until(() =>
        {
            button = FindTaskbarFixture(tray, title);
            if (button == null)
            {
                var added = TaskbarButtons(tray).Where(element => !existing.Contains(TaskbarButtonId(element))).ToArray();
                if (added.Length == 1) button = added[0];
            }
            return button != null;
        }, 2600);
        taskbarElementFound = button != null;
        if (button == null) { hoverError = "Explorer did not expose a uniquely identified taskbar button."; return; }
        var bounds = button.Current.BoundingRectangle;
        if (captureControls && !await Until(PointerCanBeUsed, 12000))
        { hoverError = "There was active user input; the test left the desktop pointer alone."; return; }
        Point saved;
        if (bounds.IsEmpty || bounds.Width > 330 || bounds.Height > 180 || bounds.Width < 8 || !GetCursorPos(out saved))
        { hoverError = "Could not obtain safe bounds for the fixture button."; return; }
        Point hover = new Point((int)(bounds.X + bounds.Width / 2), (int)(bounds.Y + bounds.Height / 2));
        int previousRequests = nativeThumbnailRequests;
        if (!SetCursorPos(hover.X - 1, hover.Y))
        { hoverError = "The current desktop did not permit pointer movement (Win32 " + Marshal.GetLastWin32Error() + ")."; return; }
        if (captureControls) SendPointerMove(hover); else mouse_event(1, 1, 0, 0, IntPtr.Zero);
        ownedPointer = hover;
        var className = new StringBuilder(128);
        GetClassName(WindowFromPoint(hover), className, className.Capacity);
        hoverWindowClass = className.ToString();
        IntPtr popup = IntPtr.Zero;
        try
        {
            DwmInvalidateIconicBitmaps(form.Handle);
            bool found = await Until(() =>
            {
                return nativeThumbnailRequests > previousRequests;
            }, 2600);
            Point current;
            if (!found && GetCursorPos(out current) && Math.Abs(current.X - hover.X) <= 1 && current.Y == hover.Y)
            {
                var outside = new Point(hover.X - 1, (int)bounds.Top - 9);
                if (SetCursorPos(outside.X, outside.Y))
                {
                    ownedPointer = outside;
                    await Task.Delay(320);
                    if (GetCursorPos(out current) && current == outside && SetCursorPos(hover.X - 1, hover.Y))
                    {
                        if (captureControls) SendPointerMove(hover); else mouse_event(1, 1, 0, 0, IntPtr.Zero);
                        ownedPointer = hover;
                        found = await Until(() => nativeThumbnailRequests > previousRequests, 3300);
                    }
                }
            }
            if (found) await Task.Delay(180);
            pointerStayedAtTarget = GetCursorPos(out current) && Math.Abs(current.X - hover.X) <= 1 && current.Y == hover.Y;
            if (!found || !pointerStayedAtTarget)
            { hoverError = "Explorer did not show the requested thumbnail or the pointer was moved."; return; }
            if (captureControls)
            {
                await CheckVisibleControlsAsync(tray, hover);
                return;
            }
            popup = FindExplorerFlyout(tray, title, hover);
            thumbnailWindowVisible = popup != IntPtr.Zero;
            if (popup == IntPtr.Zero)
            {
                nativeHoverCaptured = CaptureCompositedCard(hover);
                if (nativeHoverCaptured) Check(true, "The onscreen Explorer thumbnail matched the DWM artwork");
                else hoverError = "Native thumbnail was requested, but the composed pixels could not be located.";
                return;
            }
            NativeBounds region;
            if (DwmGetWindowAttribute(popup, 9, out region, Marshal.SizeOf(typeof(NativeBounds))) != 0)
            { hoverError = "Could not obtain the actual flyout bounds."; return; }
            var rect = Rectangle.FromLTRB(region.Left, region.Top, region.Right, region.Bottom);
            if (rect.Width < 80 || rect.Width > 700 || rect.Height < 65 || rect.Height > 620)
            { hoverError = "The flyout bounds were outside the expected single-preview dimensions."; return; }
            using (var bitmap = new Bitmap(rect.Width, rect.Height))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(rect.Location, Point.Empty, rect.Size);
                bitmap.Save(Path.Combine(evidence, "Taskbar-hover-native.png"), ImageFormat.Png);
                nativeHoverCaptured = true;
            }
            Check(nativeHoverCaptured, "The visible Explorer flyout was captured");
        }
        finally
        {
            Point current;
            if (GetCursorPos(out current) && Math.Abs(current.X - ownedPointer.X) <= 1 && current.Y == ownedPointer.Y)
                SetCursorPos(saved.X, saved.Y);
        }
    }

    private static async Task CheckVisibleControlsAsync(IntPtr tray, Point hover)
    {
        Point pausePoint, nextPoint;
        nativeHoverCaptured = CaptureCompositedCard(hover, "01-playing.png", true, out pausePoint, out nextPoint);
        if (!nativeHoverCaptured) { hoverError = "Could not locate the complete onscreen preview and all three control glyphs."; return; }
        Check(fullToolbarVisible, "The native floating preview includes all three controls");
        string firstCover = Field<string>("taskbarPreviewArtwork");
        long firstGeneration = Snapshot.Generation;
        int requests = nativeThumbnailRequests;
        int before = explorerClickCount;
        Stopwatch pauseClock = ClickExplorerButton(tray, pausePoint);
        Check(await Until(() => explorerClickCount > before && lastExplorerButton == PlayPause &&
            Snapshot.State == "Paused" && Field<string>("taskbarPreviewState") == "Paused", 4000),
            "Physical click on the middle Explorer button sent THBN_CLICKED and paused playback");
        double pauseMs = pauseClock.Elapsed.TotalMilliseconds;
        Check(Snapshot.Generation == firstGeneration && Field<string>("taskbarPreviewTitle") == "青绿回声" &&
            Field<string>("taskbarPreviewArtwork") == firstCover, "Pause keeps the song title and cover");
        bool pausedFrame = await CaptureUpdatedPreviewAsync(hover, requests, "02-paused.png", true);
        Check(pausedFrame, "The real Explorer thumbnail was captured after the pause update");
        actualClicks.Add(new { action = "Pause", explorerButtonId = lastExplorerButton, PlaybackState = Snapshot.State,
            title = Field<string>("taskbarPreviewTitle"), coverChanged = false, observedMs = Math.Round(pauseMs, 1) });

        Check(CaptureCompositedCard(hover, null, true, out pausePoint, out nextPoint),
            "The right Explorer button remains visible and enabled after pausing");
        requests = nativeThumbnailRequests;
        before = explorerClickCount;
        Stopwatch nextClock = ClickExplorerButton(tray, nextPoint);
        Check(await Until(() => explorerClickCount > before && lastExplorerButton == Next &&
            Field<string>("taskbarPreviewTitle") == "夜航微光" && Field<string>("taskbarPreviewArtwork") != firstCover &&
            Field<string>("taskbarPreviewState") == "Playing", 7000),
            "Physical click on the right Explorer button sends THBN_CLICKED and updates title, cover and playback state");
        double nextMs = nextClock.Elapsed.TotalMilliseconds;
        actualClicks.Add(new { action = "Next", explorerButtonId = lastExplorerButton, PlaybackState = Snapshot.State,
            title = Field<string>("taskbarPreviewTitle"), coverChanged = true, observedMs = Math.Round(nextMs, 1) });
        Check(await CaptureUpdatedPreviewAsync(hover, requests, "03-next.png", false),
            "The real Explorer thumbnail was captured after advancing to the next song");
        Check(IsIconic(form.Handle), "The window stays minimized through both physical clicks");
    }

    private static async Task<bool> CaptureUpdatedPreviewAsync(Point hover, int previousRequests, string file, bool enabled)
    {
        await Until(() => nativeThumbnailRequests > previousRequests, 1000);
        await Task.Delay(200);
        if (await Until(() => CaptureAtVerifiedScreenBounds(file), 1400)) return true;
        Point cursor;
        if (!GetCursorPos(out cursor) || cursor != ownedPointer || !SetCursorPos(hover.X - 1, hover.Y)) return false;
        SendPointerMove(hover);
        ownedPointer = hover;
        DwmInvalidateIconicBitmaps(form.Handle);
        await Task.Delay(700);
        Point middle, right;
        if (CaptureCompositedCard(hover, file, enabled, out middle, out right)) return true;
        return await Until(() => CaptureAtVerifiedScreenBounds(file), 1600);
    }

    private static bool CaptureAtVerifiedScreenBounds(string file)
    {
        if (verifiedScreenCrop.IsEmpty) return false;
        using (var frame = new Bitmap(verifiedScreenCrop.Width, verifiedScreenCrop.Height))
        using (var expected = (Bitmap)Call("RenderTaskbarPreview", verifiedScreenCard.Width + 1, verifiedScreenCard.Height + 1))
        {
            if (expected == null) return false;
            using (Graphics graphics = Graphics.FromImage(frame))
                graphics.CopyFromScreen(verifiedScreenCrop.Location, Point.Empty, verifiedScreenCrop.Size);
            int x = verifiedScreenCard.Left - verifiedScreenCrop.Left, y = verifiedScreenCard.Top - verifiedScreenCrop.Top;
            PointF[] samples ={ new PointF(.10f, .20f), new PointF(.17f, .31f), new PointF(.24f, .38f),
                new PointF(.11f, .63f), new PointF(.35f, .58f), new PointF(.07f, .70f),
                new PointF(.97f, .30f), new PointF(.92f, .88f) };
            int matches = 0;
            foreach (PointF point in samples)
            {
                Color live = frame.GetPixel(x + (int)(point.X * verifiedScreenCard.Width), y + (int)(point.Y * verifiedScreenCard.Height));
                Color native = expected.GetPixel((int)(point.X * expected.Width), (int)(point.Y * expected.Height));
                if (Similar(live, native, 18)) matches++;
            }
            if (matches < 7) return false;
            frame.Save(Path.Combine(evidence, file), ImageFormat.Png);
            return true;
        }
    }

    private static Stopwatch ClickExplorerButton(IntPtr tray, Point point)
    {
        Point cursor;
        uint shell, hovered;
        GetWindowThreadProcessId(tray, out shell);
        GetWindowThreadProcessId(WindowFromPoint(point), out hovered);
        Check(shell != 0 && shell == hovered && GetCursorPos(out cursor) &&
            Math.Abs(cursor.X - ownedPointer.X) <= 1 && cursor.Y == ownedPointer.Y,
            "The intended control belongs to Explorer and the pointer is still owned by the test");
        Check(SetCursorPos(point.X, point.Y), "The cursor moved to the verified Explorer button");
        ownedPointer = point;
        GetWindowThreadProcessId(WindowFromPoint(point), out hovered);
        Check(shell == hovered && GetCursorPos(out cursor) && cursor == point, "Explorer still owns the exact click point");
        Stopwatch clock = Stopwatch.StartNew();
        mouse_event(2, 0, 0, 0, IntPtr.Zero);
        mouse_event(4, 0, 0, 0, IntPtr.Zero);
        return clock;
    }

    private static bool CaptureCompositedCard(Point hover)
    {
        Point middle, right;
        return CaptureCompositedCard(hover, "Taskbar-hover-native.png", false, out middle, out right);
    }

    private static bool CaptureCompositedCard(Point hover, string filename, bool verifyControls, out Point middle, out Point right)
    {
        middle = right = Point.Empty;
        int requestedWidth = (nativeThumbnailBounds >> 16) & 0xffff;
        int requestedHeight = nativeThumbnailBounds & 0xffff;
        Rectangle monitor = Screen.FromPoint(hover).Bounds;
        Rectangle vicinity = Rectangle.Intersect(monitor, new Rectangle(hover.X - 350, hover.Y - 430, 700, captureControls ? 490 : 425));
        if (vicinity.IsEmpty) return false;
        using (var expected = (Bitmap)Call("RenderTaskbarPreview", requestedWidth, requestedHeight))
        using (var actual = new Bitmap(vicinity.Width, vicinity.Height, PixelFormat.Format32bppArgb))
        {
            if (expected == null) return false;
            using (Graphics graphics = Graphics.FromImage(actual))
                graphics.CopyFromScreen(vicinity.Location, Point.Empty, vicinity.Size);
            Rectangle pixels = new Rectangle(Point.Empty, actual.Size);
            BitmapData data = actual.LockBits(pixels, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] image = new byte[data.Stride * data.Height];
            try { Marshal.Copy(data.Scan0, image, 0, image.Length); }
            finally { actual.UnlockBits(data); }

            PointF[] samples = { new PointF(.11f, .18f), new PointF(.30f, .19f), new PointF(.20f, .34f),
                new PointF(.10f, .60f), new PointF(.31f, .53f), new PointF(.35f, .76f),
                new PointF(.48f, .82f), new PointF(.83f, .21f), new PointF(.89f, .83f), new PointF(.96f, .42f) };
            Color[] colors = samples.Select(sample => expected.GetPixel((int)(sample.X * expected.Width),
                (int)(sample.Y * expected.Height))).ToArray();
            int[] scales = { 100, 96, 104, 92, 108, 88, 112, 84, 116, 80, 120, 76, 72, 68, 64, 60, 56 };
            foreach (int scale in scales)
            {
                int width = expected.Width * scale / 100, height = expected.Height * scale / 100;
                int[] offsets = samples.Select(point => (int)(point.Y * height) * data.Stride + (int)(point.X * width) * 4).ToArray();
                for (int y = 0; y <= actual.Height - height; y++)
                for (int x = 0; x <= actual.Width - width; x++)
                {
                    int address = y * data.Stride + x * 4;
                    int k;
                    for (k = 0; k < colors.Length; k++)
                    {
                        int sample = address + offsets[k];
                        Color color = colors[k];
                        if (Math.Abs(image[sample] - color.B) > 15 || Math.Abs(image[sample + 1] - color.G) > 15 ||
                            Math.Abs(image[sample + 2] - color.R) > 15) break;
                    }
                    if (k != colors.Length) continue;
                    Rectangle crop;
                    if (!captureControls)
                        crop = Rectangle.Intersect(pixels, Rectangle.FromLTRB(x - 28, y - 50, x + width + 42, y + height + 89));
                    else
                    {
                        var seed = new Point(x + (int)(.96f * width), y + (int)(.42f * height));
                        var card = FindCardRectangle(actual, seed, colors[9], width);
                        if (card.IsEmpty) continue;
                        Point left;
                        FindButtonCenters(card, out left, out middle, out right);
                        if (verifyControls && (!HasButtonGlyph(actual, left) || !HasButtonGlyph(actual, middle) ||
                            !HasButtonGlyph(actual, right))) continue;
                        if (verifyControls) fullToolbarVisible = true;
                        float dpiScale = checkedDpi / 96f;
                        crop = Rectangle.FromLTRB(card.Left - (int)(12 * dpiScale), card.Top - (int)(34 * dpiScale),
                            card.Right + (int)(12 * dpiScale), card.Bottom + (int)(45 * dpiScale));
                        if (!pixels.Contains(crop)) continue;
                        verifiedScreenCard = card;
                        verifiedScreenCard.Offset(vicinity.Location);
                        verifiedScreenCrop = crop;
                        verifiedScreenCrop.Offset(vicinity.Location);
                        middle.Offset(vicinity.Location);
                        right.Offset(vicinity.Location);
                    }
                    if (filename != null)
                        using (Bitmap captured = actual.Clone(crop, PixelFormat.Format32bppArgb))
                            captured.Save(Path.Combine(evidence, filename), ImageFormat.Png);
                    return true;
                }
            }
        }
        return false;
    }

    private static Rectangle FindCardRectangle(Bitmap actual, Point seed, Color color, int scaleWidth)
    {
        // An empty strip at the right carries the same opaque surface color from top to bottom.
        int top = seed.Y, bottom = seed.Y;
        while (top > 0 && Similar(actual.GetPixel(seed.X, top - 1), color, 3)) top--;
        while (bottom + 1 < actual.Height && Similar(actual.GetPixel(seed.X, bottom + 1), color, 3)) bottom++;
        int row = top + 4, left = seed.X, right = seed.X;
        while (left > 0 && Similar(actual.GetPixel(left - 1, row), color, 3)) left--;
        while (right + 1 < actual.Width && Similar(actual.GetPixel(right + 1, row), color, 3)) right++;
        var result = Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        return result.Width >= scaleWidth * .83 && result.Width <= scaleWidth * 1.23 &&
            Math.Abs(result.Width / (double)result.Height - 326d / 158) < .09 ? result : Rectangle.Empty;
    }

    private static bool Similar(Color a, Color b, int tolerance)
    {
        return Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;
    }

    private static void FindButtonCenters(Rectangle card, out Point left, out Point middle, out Point right)
    {
        float scale = checkedDpi / 96f;
        middle = new Point(card.X + card.Width / 2, card.Bottom + (int)Math.Round(21 * scale));
        int step = (int)Math.Round(28 * scale);
        left = new Point(middle.X - step, middle.Y);
        right = new Point(middle.X + step, middle.Y);
    }

    private static bool HasButtonGlyph(Bitmap bitmap, Point point)
    {
        var rect = new Rectangle(point.X - 11, point.Y - 10, 23, 21);
        if (!new Rectangle(Point.Empty, bitmap.Size).Contains(rect)) return false;
        int dark = 0, pale = 0;
        for (int y = rect.Top; y < rect.Bottom; y++)
        for (int x = rect.Left; x < rect.Right; x++)
        {
            Color color = bitmap.GetPixel(x, y);
            if (color.R < 100 && color.G < 100 && color.B < 100) dark++;
            if (color.R > 205 && color.G > 205 && color.B > 205) pale++;
        }
        return dark >= 15 && pale >= 90;
    }

    private static IntPtr FindExplorerFlyout(IntPtr tray, string title, Point hover)
    {
        uint explorer;
        GetWindowThreadProcessId(tray, out explorer);
        var choices = new List<string>();
        IntPtr match = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
        {
            uint process;
            GetWindowThreadProcessId(hwnd, out process);
            if (process != explorer || hwnd == tray || !IsWindowVisible(hwnd)) return true;
            NativeBounds bounds;
            if (DwmGetWindowAttribute(hwnd, 9, out bounds, Marshal.SizeOf(typeof(NativeBounds))) != 0) return true;
            var rect = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            if (rect.Width < 80 || rect.Width > 700 || rect.Height < 65 || rect.Height > 620 ||
                hover.X < rect.Left - 12 || hover.X > rect.Right + 12 ||
                Math.Min(Math.Abs(hover.Y - rect.Top), Math.Abs(hover.Y - rect.Bottom)) > 110)
                return true;
            var name = new StringBuilder(128);
            GetClassName(hwnd, name, name.Capacity);
            choices.Add(name + " " + rect.Width + "x" + rect.Height);
            if (name.ToString() == "TaskListThumbnailWnd" || FindTaskbarFixture(hwnd, title) != null)
            { match = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        nearbyShellWindows = choices.ToArray();
        return match;
    }

    private static async Task TestPlaybackAsync()
    {
        await (Task)Field<object>("audioCacheInitialization");
        MusicItem[] tracks = { Fixture("First", 120), Fixture("Middle", 196), Fixture("Last", 275) };
        Call("QueueTracks", tracks, false);
        await (Task)Call("PlayQueueIndexAsync", 1);
        Check(await Until(() => Playing(1), 8000), "The real audio player starts the middle test song");
        SaveRenderedPreview("Playing-preview.png", 326, 158, "Middle", "Taskbar QA", "Playing");

        long generation = Snapshot.Generation;
        SendThumb(PlayPause, 0);
        SendThumb(0x76ff, ThumbClicked);
        await Task.Delay(120);
        Check(Playing(1) && Snapshot.Generation == generation, "Unrelated WM_COMMAND messages leave playback untouched");

        SendThumb(PlayPause, ThumbClicked);
        Check(await Until(() => Snapshot.State == "Paused", 3500) && Snapshot.Generation == generation,
            "The taskbar play/pause notification pauses the current song");
        SaveRenderedPreview("Paused-preview.png", 180, 100, "Middle", "Taskbar QA", "Paused");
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
        SaveRenderedPreview("Next-preview.png", 520, 340, "Last", "Taskbar QA", "Playing");
        VerifyButtonState(true, true, false, "Pause");
        ShowWindow(form.Handle, 9);
        Check(!IsIconic(form.Handle) && Playing(2), "Restoring the window keeps the selected song playing");
    }

    private static void SaveRenderedPreview(string file, int width, int height, string title, string artist, string status)
    {
        Check(Field<string>("taskbarPreviewTitle") == title && Field<string>("taskbarPreviewArtist") == artist &&
            (string)Call("TaskbarPreviewStatus") == status, "The preview tracks title, artist and state for " + file);
        Check(Field<Bitmap>("nowPlayingArtworkImage") != null, "The preview uses the player cover for " + file);
        using (var bitmap = (Bitmap)Call("RenderTaskbarPreview", width, height))
        {
            Check(bitmap != null && bitmap.Width <= width && bitmap.Height <= height,
                "The preview fits the requested maximum pixels for " + file);
            bitmap.Save(Path.Combine(evidence, file), ImageFormat.Png);
        }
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
