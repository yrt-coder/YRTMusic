using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class TrayShellRegistrationAcceptance
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier
    {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconRectangle
    {
        public int Left, Top, Right, Bottom;
        public bool HasArea { get { return Right > Left && Bottom > Top; } }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon, out IconRectangle bounds);

    [STAThread]
    private static int Main(string[] args)
    {
        string application = typeof(MainForm).Assembly.Location;
        string digest = Hash(application);
        string evidence = Path.GetFullPath(args[0]);
        bool expectRegistration = args[1] == "registered";
        string data = Path.Combine(evidence, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), "{\"Language\":\"en\",\"MinimizeOnClose\":true}");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        object report = null;
        bool passed = false;
        using (var form = new MainForm(data, Path.Combine(evidence, "Downloads")))
        using (var settle = new System.Windows.Forms.Timer { Interval = 225 })
        {
            // Enable posted startup work on a real HWND without showing or focusing a test window.
            if (form.Handle == IntPtr.Zero) throw new InvalidOperationException("No native window for the startup event.");
            typeof(MainForm).GetField("homeRequest", Fields).SetValue(form, new CancellationTokenSource());
            typeof(Form).GetMethod("OnShown", Fields).Invoke(form, new object[] { EventArgs.Empty });
            settle.Tick += delegate
            {
                settle.Stop();
                try { report = Probe(form, application, digest, expectRegistration, out passed); }
                finally { Application.ExitThread(); }
            };
            settle.Start();
            Application.Run();
        }
        File.WriteAllText(Path.Combine(evidence, "TrayShellRegistrationAcceptance.json"),
            new JavaScriptSerializer().Serialize(report));
        return passed ? 0 : 1;
    }

    private static object Probe(MainForm form, string application, string digest, bool expectRegistration, out bool passed)
    {
        var tray = (NotifyIcon)typeof(MainForm).GetField("trayIcon", Fields).GetValue(form);
        var callback = (NativeWindow)typeof(NotifyIcon).GetField("window", Fields).GetValue(tray);
        bool requested = tray.Visible;
        var icon = new IconIdentifier
        {
            Size = (uint)Marshal.SizeOf(typeof(IconIdentifier)),
            Window = callback.Handle,
            Id = (uint)(int)typeof(NotifyIcon).GetField("id", Fields).GetValue(tray),
        };
        IconRectangle firstBounds, lastBounds;
        int registered = Shell_NotifyIconGetRect(ref icon, out firstBounds);
        form.Dispose();
        int removed = Shell_NotifyIconGetRect(ref icon, out lastBounds);
        string after = Hash(application);
        bool hasShellIcon = registered == 0 && firstBounds.HasArea;
        passed = digest == after && requested == expectRegistration && hasShellIcon == expectRegistration &&
            removed < 0 && !lastBounds.HasArea;
        return new
        {
            passed,
            applicationSha256 = digest,
            applicationSha256After = after,
            expectRegistration,
            requested,
            callbackWindowCreated = icon.Window != IntPtr.Zero,
            hasShellIcon,
            registrationReturn = registered.ToString("X8"),
            removalReturn = removed.ToString("X8"),
            scope = "Windows shell registration after dispatching the application's actual Shown event on a hidden window handle, and removal on disposal. Display placement is not inferred.",
        };
    }

    private static string Hash(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream bytes = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
    }
}
