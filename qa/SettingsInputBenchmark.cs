using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class SettingsInputBenchmark
{
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr first, IntPtr second);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        string directory = args[0];
        var json = new JavaScriptSerializer();
        File.WriteAllText(Path.Combine(directory, "settings.json"),
            json.Serialize(new { Language = "zh-CN", ThemeMode = "Dark", ReadingPoints = 12,
                Volume = 0, AutoCheckUpdates = false, MinimizeOnClose = false }));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        object report = null;
        Exception failure = null;
        using (var form = new MainForm(directory, Path.Combine(directory, "Downloads")))
        {
            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MainForm).GetField("homeLiveLoaded", privateInstance).SetValue(form, true);
            form.Shown += async delegate
            {
                try
                {
                    form.Location = new Point(18, 18);
                    form.Size = form.MinimumSize;
                    await Task.Delay(100);
                    uint dpi = GetDpiForWindow(form.Handle);
                    var cold = await Measure(form);
                    Find<Button>(form, "SidebarHome").PerformClick();
                    await WaitFor(() => !Find<Control>(form, "SettingsPage").Visible, "leave Settings");
                    await Task.Delay(80);
                    var warm = await Measure(form);
                    report = new { dpi, cold, warm };
                }
                catch (Exception ex) { failure = ex; }
                finally { typeof(MainForm).GetMethod("RequestExit", privateInstance).Invoke(form, null); }
            };
            Application.Run(form);
        }
        File.WriteAllText(Path.Combine(directory, "measurement.json"),
            json.Serialize(new { passed = failure == null && report != null, measurement = report,
                error = failure == null ? null : failure.ToString() }));
        return failure == null && report != null ? 0 : 1;
    }

    private static async Task<object> Measure(Form form)
    {
        var page = Find<Control>(form, "SettingsPage");
        var viewport = Find<ScrollableControl>(form, "SettingsScroll");
        var button = Find<Button>(form, "SidebarSettings");
        Stopwatch clock = Stopwatch.StartNew();
        double firstPaintMs = -1;
        PaintEventHandler painted = delegate
        {
            if (firstPaintMs < 0 && page.Visible && GeneralVisible(page))
                firstPaintMs = clock.Elapsed.TotalMilliseconds;
        };
        viewport.Paint += painted;
        try
        {
            // Post a native button command and a real wheel message to the isolated desktop's message pump.
            if (!PostMessage(button.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero))
                throw new InvalidOperationException("Could not post Settings button command.");
            await WaitFor(() => page.Visible && GeneralVisible(page) && viewport.VerticalScroll.Visible, "Settings target section");
            double shownMs = clock.Elapsed.TotalMilliseconds;
            int before = viewport.AutoScrollPosition.Y;
            Point point = viewport.PointToScreen(new Point(viewport.ClientSize.Width / 2, viewport.ClientSize.Height / 2));
            var screen = new IntPtr(unchecked((ushort)point.X | ((int)(ushort)point.Y << 16)));
            if (!PostMessage(viewport.Handle, 0x020A, new IntPtr(unchecked((int)0xff880000)), screen))
                throw new InvalidOperationException("Could not post the Settings wheel input.");
            await WaitFor(() => viewport.AutoScrollPosition.Y < before, "observable Settings wheel response");
            return new { shownMs, firstPaintMs, inputMs = clock.Elapsed.TotalMilliseconds };
        }
        finally { viewport.Paint -= painted; }
    }

    private static bool GeneralVisible(Control root)
    {
        Control header = root.Controls.Find("SettingsSectionGeneral", true).FirstOrDefault();
        return header != null && header.Visible && header.Controls.Count > 0;
    }

    private static T Find<T>(Control root, string name) where T : Control
    {
        return (T)root.Controls.Find(name, true).Single();
    }

    private static async Task WaitFor(Func<bool> ready, string action)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (!ready())
        {
            if (timeout.ElapsedMilliseconds >= 4500) throw new TimeoutException(action);
            await Task.Delay(8);
        }
    }
}
