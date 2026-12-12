// YRT-GPT. Private WebView2 Fixed Version host; no installed browser is used.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("YRT Music Browser Host")]
[assembly: AssemblyDescription("YRT Music private WebView2 Fixed Version component")]
[assembly: AssemblyCompany("YRT-GPT")]
[assembly: AssemblyProduct("YRT Music")]
[assembly: AssemblyCopyright("Copyright 2026 YRT-GPT")]
[assembly: AssemblyVersion("1.4.0.0")]
[assembly: AssemblyFileVersion("1.4.0.0")]

internal sealed class YrtBrowserHost : Form
{
    private const string RuntimeVersion = "156.0.4314.58";
#if YRT_X86
    private const string RuntimeArchitecture = "x86";
#elif YRT_ARM64
    private const string RuntimeArchitecture = "arm64";
#else
    private const string RuntimeArchitecture = "x64";
#endif
    private readonly string profile;
    private readonly bool visibleMode;
    private readonly bool http11;
    private readonly int parentId;
    private readonly long parentStarted;
    private readonly EventWaitHandle shutdown;
    private readonly WebView2 view;
    private CoreWebView2Controller backgroundController;
    private readonly System.Windows.Forms.Timer lifetimeTimer;
    private bool closing;
    private Process parent;

    private YrtBrowserHost(string profilePath, bool visible, int parentProcessId, long parentStartTicks, string shutdownName, bool http11)
    {
        profile = Path.GetFullPath(profilePath);
        visibleMode = visible;
        this.http11 = http11;
        parentId = parentProcessId;
        parentStarted = parentStartTicks;
        if (!shutdownName.StartsWith("Local\\YRTMusicBrowser-", StringComparison.Ordinal) || shutdownName.Length != 54)
            throw new ArgumentException("Invalid private shutdown event.");
        shutdown = EventWaitHandle.OpenExisting(shutdownName);
        parent = Process.GetProcessById(parentId);
        if (parent.StartTime.ToUniversalTime().Ticks != parentStarted) throw new InvalidOperationException("Parent process identity changed.");
        Text = "YRT Music - Website verification";
        ClientSize = new Size(1440, 1000);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = visible;
        if (visible)
        {
            view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
            Controls.Add(view);
        }
        lifetimeTimer = new System.Windows.Forms.Timer { Interval = 250 };
        lifetimeTimer.Tick += delegate
        {
            bool parentEnded;
            try { parentEnded = parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != parentStarted; }
            catch { parentEnded = true; }
            if (shutdown.WaitOne(0) || parentEnded) CloseHost();
        };
        lifetimeTimer.Start();
        FormClosed += delegate { Application.ExitThread(); };
    }

    private async Task InitializeAsync()
    {
        try
        {
            string component = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string runtime = Path.Combine(component, "Runtime", "Microsoft.WebView2.FixedVersionRuntime." + RuntimeVersion + "." + RuntimeArchitecture);
            if (!File.Exists(Path.Combine(runtime, "msedgewebview2.exe"))) throw new FileNotFoundException("The packaged WebView2 runtime is missing.");
            Directory.CreateDirectory(profile);
            var selector = new TcpListener(IPAddress.Loopback, 0);
            selector.Start();
            int port = ((IPEndPoint)selector.LocalEndpoint).Port;
            selector.Stop();
            var options = new CoreWebView2EnvironmentOptions();
            options.AdditionalBrowserArguments = "--remote-debugging-address=127.0.0.1 --remote-debugging-port=" + port +
                " --no-first-run --no-default-browser-check --disable-background-networking --disable-component-update --disable-sync";
            if (http11) options.AdditionalBrowserArguments += " --disable-http2 --disable-quic";
            options.ExclusiveUserDataFolderAccess = true;
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(runtime, profile, options);
            CoreWebView2 web;
            if (visibleMode)
            {
                await view.EnsureCoreWebView2Async(environment);
                web = view.CoreWebView2;
            }
            else
            {
                // Keep the parent HWND hidden. A directly owned controller still renders
                // and routes ordinary browser input, unlike the hidden WinForms wrapper.
                backgroundController = await environment.CreateCoreWebView2ControllerAsync(Handle);
                backgroundController.Bounds = ClientRectangle;
                backgroundController.IsVisible = true;
                web = backgroundController.CoreWebView2;
            }
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsPasswordAutosaveEnabled = false;
            web.Settings.IsGeneralAutofillEnabled = false;
            web.Settings.IsStatusBarEnabled = visibleMode;
            web.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) { e.Handled = true; };
            web.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e)
            {
                // Popups stay within this explicitly requested app-owned verification window.
                e.Handled = true;
                Uri uri;
                if (visibleMode && Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
                    web.Navigate(uri.AbsoluteUri);
            };
            web.ProcessFailed += delegate(object sender, CoreWebView2ProcessFailedEventArgs e)
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) CloseHost();
            };
            string actualBrowser;
            using (var browser = Process.GetProcessById((int)web.BrowserProcessId)) actualBrowser = Path.GetFullPath(browser.MainModule.FileName);
            if (!String.Equals(actualBrowser, Path.Combine(runtime, "msedgewebview2.exe"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("WebView2 did not use the packaged runtime. Installed-runtime fallback is not allowed.");
            web.Navigate("about:blank");
            string websocket = await ReadEndpointAsync(port);
            Uri endpoint = new Uri(websocket);
            if (!endpoint.IsLoopback || endpoint.Port != port || endpoint.Scheme != "ws" || !endpoint.AbsolutePath.StartsWith("/devtools/browser/", StringComparison.Ordinal))
                throw new InvalidDataException("The private debugging endpoint is not the expected local browser endpoint.");
            foreach (IPEndPoint listener in System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                if (listener.Port == port && !IPAddress.IsLoopback(listener.Address))
                    throw new InvalidOperationException("The private browser debugging listener is not limited to loopback.");
            string tempPort = Path.Combine(profile, "DevToolsActivePort.yrt-pending");
            File.WriteAllText(tempPort, port + "\n" + endpoint.AbsolutePath + "\n", new UTF8Encoding(false));
            string portFile = Path.Combine(profile, "DevToolsActivePort");
            if (File.Exists(portFile)) File.Delete(portFile);
            File.Move(tempPort, portFile);
            var ready = new Dictionary<string, object> {
                { "hostProcessId", Process.GetCurrentProcess().Id }, { "browserProcessId", web.BrowserProcessId },
                { "runtimeVersion", environment.BrowserVersionString }, { "runtimeExecutable", actualBrowser },
                { "profileDirectory", profile }, { "visible", visibleMode }, { "http11", http11 }, { "installedRuntimeFallback", false }
            };
            File.WriteAllText(Path.Combine(profile, "YrtBrowserHost.ready.json"), new JavaScriptSerializer().Serialize(ready), new UTF8Encoding(false));
        }
        catch (Exception error)
        {
            try { File.WriteAllText(Path.Combine(profile, "YrtBrowserHost.error.txt"), error.ToString(), new UTF8Encoding(false)); } catch { }
            Environment.ExitCode = 2;
            CloseHost();
        }
    }

    private static async Task<string> ReadEndpointAsync(int port)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        Exception last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/json/version");
                request.Proxy = null;
                request.Timeout = 1500;
                using (var response = await request.GetResponseAsync())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(await reader.ReadToEndAsync());
                    object value;
                    if (data.TryGetValue("webSocketDebuggerUrl", out value)) return Convert.ToString(value);
                }
            }
            catch (Exception error) { last = error; }
            await Task.Delay(100);
        }
        throw new TimeoutException("The packaged WebView2 runtime did not expose its private endpoint.", last);
    }

    private void CloseHost()
    {
        if (closing) return;
        closing = true;
        lifetimeTimer.Stop();
        ReleaseWebView();
        Close();
        Application.ExitThread();
    }

    private void ReleaseWebView()
    {
        CoreWebView2Controller current = backgroundController;
        backgroundController = null;
        try
        {
            if (current != null) current.Close();
            else if (view != null && !view.IsDisposed) view.Dispose();
        }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseWebView();
            if (lifetimeTimer != null) lifetimeTimer.Dispose();
            if (shutdown != null) shutdown.Dispose();
            if (parent != null) parent.Dispose();
        }
        base.Dispose(disposing);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 5 && (args.Length != 6 || args[5] != "http11")) return 64;
            string profile = args[0];
            bool visible = args[1] == "visible";
            if (!visible && args[1] != "hidden") return 64;
            int parentId = Int32.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
            long started = Int64.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new YrtBrowserHost(profile, visible, parentId, started, args[4], args.Length == 6))
            {
                // Creating handles does not show a window. Normal operation never calls Show().
                IntPtr formHandle = form.Handle;
                if (visible) form.Show();
                form.BeginInvoke(new Action(async delegate { await form.InitializeAsync(); }));
                Application.Run();
            }
            return Environment.ExitCode;
        }
        catch { return 70; }
    }
}
