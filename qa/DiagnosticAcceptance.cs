// YRT-GPT. Exercise the compiled Windows diagnostic UI with synthetic data and no outgoing requests.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class DiagnosticAcceptance
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string HiddenTitle = "Private Fixture Song 0714";
    private const string HiddenUrl = "https://private.example.invalid/path?token=temporary_secret_19483";
    private const string HiddenPath = @"Z:\Private\Fixture Account\tracks";
    private static readonly string SecretMessage = HiddenTitle + " " + HiddenUrl + " " + HiddenPath;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static readonly List<object> Checks = new List<object>();
    private static string evidence;
    private static MainForm form;
    private static Exception failure;
    private static uint dpi;

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr device, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        evidence = Path.GetFullPath(args[0]);
        string application = typeof(MainForm).Assembly.Location;
        string before = Sha(application);
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                if (failure == null) failure = e.Exception;
                if (form != null && !form.IsDisposed) Invoke(form, "RequestExit");
            };
            string publicData = Path.Combine(evidence, "PublicData");
            PrepareData(publicData);
            RunForm(publicData, false, TestPublicFirstRunAsync);
            RunForm(publicData, false, TestPublicRestartAsync);
            RunForm(publicData, true, TestBetaAsync);
            Check("Graceful shutdown persists an event recorded just before exit",
                SafeContains(Path.Combine(publicData, "BetaDiagnostics", "events.tsv"), "\tApplication\tFailed\tFile\t0\t0"));
            RunForm(publicData, true, TestBetaRestartAsync);
            RunForm(publicData, false, TestPublicIsolatedFromBetaAsync);
        }
        catch (Exception error)
        {
            if (failure == null) failure = Unwrap(error);
        }
        string after = Sha(application);
        bool passed = failure == null && before == after;
        File.WriteAllText(Path.Combine(evidence, "DiagnosticAcceptance.json"), Json.Serialize(new
        {
            schemaVersion = 1,
            applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            applicationSha256 = before,
            applicationSha256After = after,
            executionScope = "WindowsHostOffscreen",
            actualNetwork = false,
            fixtureOnly = true,
            productionSourceCompiledIntoHarness = false,
            windowDpi = dpi,
            passed = passed,
            error = failure == null ? null : failure.ToString(),
            checks = Checks,
            checkedAtUtc = DateTime.UtcNow.ToString("o")
        }));
        Console.WriteLine("Local diagnostics and public preview: " + Checks.Count + " checks, passed: " + passed);
        if (failure != null) Console.Error.WriteLine(failure);
        return passed ? 0 : 1;
    }

    private static void PrepareData(string data)
    {
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), Json.Serialize(new
        {
            Language = "en", ReadingPoints = 14, ThemeMode = "Light",
            CacheDirectory = Path.Combine(data, "Cache"), Volume = 0
        }));
    }

    private static void RunForm(string data, bool beta, Func<string, Task> test)
    {
        if (failure != null) return;
        using (form = new MainForm(data, Path.Combine(data, "Downloads")))
        {
            Invoke(form, "SetDiagnosticsEdition", beta);
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Shown += async delegate
            {
                try
                {
                    dpi = GetDpiForWindow(form.Handle);
                    await test(data);
                }
                catch (Exception error) { if (failure == null) failure = Unwrap(error); }
                finally { if (!form.IsDisposed) Invoke(form, "RequestExit"); }
            };
            try { Application.Run(form); }
            finally { Invoke(form, "FlushDiagnostics"); }
        }
    }

    private static async Task TestPublicFirstRunAsync(string data)
    {
        ComboBox choice = OpenGeneralSettings();
        var navigation = new List<string>();
        SetField("githubPageOpener", new Action<string>(navigation.Add));
        object journal = Field("diagnostics");
        string localFile = Path.Combine(data, "Diagnostics", "events.tsv");
        Check("Fresh public settings have diagnostics disabled", choice.SelectedIndex == 0 && !IsEnabled(journal));
        Check("General settings offers preview and clear with the opt-in explanation",
            Find<Button>(form, "PreviewDiagnosticReport") != null && Find<Button>(form, "ClearDiagnosticRecords") != null &&
            AllControls(form).OfType<Label>().Any(label => label.Visible && label.Text.IndexOf("device", StringComparison.OrdinalIgnoreCase) >= 0));
        Invoke(form, "RecordApplicationError", new TimeoutException(SecretMessage));
        Check("Disabled diagnostics do not create a journal or navigate",
            !Directory.Exists(Path.Combine(data, "Diagnostics")) && navigation.Count == 0 && !Preview(journal).Contains("\tFailed\t"));

        CommitChoice(choice, 1);
        Check("Changing the visible setting enables local diagnostics",
            IsEnabled(journal) && choice.SelectedIndex == 1);
        SaveCapture(form, "DiagnosticSettings.png");
        Invoke(form, "RecordApplicationError", new UnauthorizedAccessException(SecretMessage));
        Invoke(form, "RecordApplicationError", new AudioSourceHttpException(429));
        long playbackStart = (long)Invoke(form, "StartDiagnosticTiming");
        await Task.Delay(35);
        Invoke(form, "FinishDiagnostic", EnumValue("DiagnosticArea", "Playback"), EnumValue("DiagnosticOutcome", "Completed"), playbackStart, null);
        Check("Enabled diagnostics flush categorized events to the app data folder",
            await UntilAsync(() => SafeContains(localFile, "\tPlayback\tCompleted\tNone\t")));
        string report = Preview(journal);
        Check("Technical data records error category, numeric status and measured duration",
            report.Contains("\tApplication\tFailed\tAccess\t0\t0") &&
            report.Contains("\tApplication\tFailed\tNetwork\t0\t429") &&
            PlaybackTime(report) >= 20);
        RecordTransport("ResolveAddress", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound));
        RecordTransport("ProxyTunnel", new IOException(SecretMessage));
        RecordTransport("ConnectSource", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));
        RecordTransport("NegotiateSourceTls", new System.Security.Authentication.AuthenticationException(SecretMessage));
        RecordTransport("ReadAudioPrefix", new EndOfStreamException(SecretMessage));
        report = Preview(journal);
        Check("Audio transport reports DNS, proxy, connection, TLS and receiving failures by stage",
            report.Contains("\tApplication\tFailed\tDns\t") && report.Contains("\tApplication\tFailed\tProxy\t") &&
            report.Contains("\tApplication\tFailed\tConnection\t") && report.Contains("\tApplication\tFailed\tTls\t") &&
            report.Contains("\tApplication\tFailed\tStream\t"));
        Invoke(form, "RecordApplicationError", new AudioSourceHttpException(407));
        Invoke(form, "RecordApplicationError", new YouTubeSourceException("Unavailable", SecretMessage));
        Type decoder = typeof(MainForm).Assembly.GetType("YrtMusic.AudioDecoderOpeningException", true);
        var decodeFailure = (Exception)Activator.CreateInstance(decoder, Instance, null, new object[] { SecretMessage, true }, null);
        Type fallback = typeof(MainForm).GetNestedType("AuditionPlaybackOpeningException", BindingFlags.NonPublic);
        var wrappedDecoder = (Exception)Activator.CreateInstance(fallback, Instance, null, new object[] { decodeFailure }, null);
        Invoke(form, "RecordApplicationError", wrappedDecoder);
        Invoke(form, "RecordApplicationError", new IOException(SecretMessage, new AudioSourceHttpException(407)));
        Invoke(form, "RecordApplicationError", new OperationCanceledException(SecretMessage));
        report = Preview(journal);
        Check("Diagnostics distinguish proxy-auth status, absent sources, decoded errors and local I/O",
            report.Contains("\tApplication\tFailed\tProxy\t0\t407") && report.Contains("\tApplication\tFailed\tNoSource\t") &&
            report.Contains("\tApplication\tFailed\tDecoder\t") && report.Contains("\tApplication\tFailed\tFile\t0\t0"));
        Check("Cancellation is categorized as cancelled with no failure reason",
            report.Contains("\tApplication\tCancelled\tNone\t0\t0"));
        lock (journal.GetType().GetField("fileLock", Instance).GetValue(journal))
        {
            Check("Raw query, credential, path and title are absent from report and persisted journal",
                !ContainsPrivateMarkers(report) && !ContainsPrivateMarkers(File.ReadAllText(localFile)));
            File.AppendAllText(localFile, SecretMessage + Environment.NewLine);
        }
        report = Preview(journal);
        Check("Preview excludes arbitrary lines even if an existing journal was modified", !ContainsPrivateMarkers(report));

        Func<CancellationToken, Task> failedOperation = async delegate(CancellationToken token)
        {
            await Task.Delay(30, token);
            throw new InvalidDataException(SecretMessage);
        };
        await (Task)Invoke(form, "RunOperationAsync", "Diagnostic acceptance operation", failedOperation, false, new object[0]);
        Check("A real workspace operation automatically records its elapsed failure",
            await UntilAsync(() => SafeContains(localFile, "\tLibrary\tFailed\tInvalidData\t")));
        report = Preview(journal);
        Check("Automatically recorded operation results omit runtime exception text", !ContainsPrivateMarkers(report));

        using (Form preview = CreatePreview(report))
        {
            preview.Show(form);
            var text = Find<TextBox>(preview, "DiagnosticPreviewText");
            var github = Find<Button>(preview, "OpenDiagnosticIssues");
            Check("Public preview is read-only and exposes export and explicit clipboard actions",
                text != null && text.ReadOnly && NormalizedLines(text.Text).SequenceEqual(NormalizedLines(report)) &&
                Find<Button>(preview, "ExportDiagnosticReport") != null &&
                Find<Button>(preview, "CopyDiagnosticReport") != null);
            Check("Opening public preview does not contact GitHub",
                github != null && github.Visible && navigation.Count == 0);
            Check("The visible report uses aligned monospace text without selecting the report",
                text.Font.FontFamily.Name == "Consolas" && text.SelectionLength == 0);
            SaveCapture(preview, "DiagnosticPreview.png");
            VerifyExportSnapshot(report, "Public-report.txt");
            github.PerformClick();
            Check("Public GitHub action opens only the fixed new-issue page and includes no report data",
                navigation.SequenceEqual(new[] { "https://github.com/yrt-coder/YRTMusic/issues/new" }));
        }
    }

    private static void RecordTransport(string phase, Exception cause)
    {
        Type transport = typeof(MainForm).Assembly.GetType("YrtMusic.AudioTransportException", true);
        var error = (Exception)Activator.CreateInstance(transport, Instance, null, new object[] { phase, cause }, null);
        Invoke(form, "RecordApplicationError", error);
    }

    private static async Task TestPublicRestartAsync(string data)
    {
        var choice = OpenGeneralSettings();
        object journal = Field("diagnostics");
        string folder = Path.Combine(data, "Diagnostics");
        string file = Path.Combine(folder, "events.tsv");
        Check("Opt-in and previous reports survive reopening the program",
            choice.SelectedIndex == 1 && IsEnabled(journal) && Preview(journal).Contains("\tPlayback\tCompleted\t"));
        await UntilAsync(() => SafeContains(file, "\tSession\tStarted\t"));
        Invoke(journal, "Clear");
        Check("Clearing the journal removes saved and queued events",
            Preview(journal).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length == 2 &&
            Directory.GetFiles(folder).Length == 0);
        CommitChoice(choice, 0);
        Invoke(form, "RecordApplicationError", new InvalidDataException(SecretMessage));
        await Task.Delay(150);
        Check("Opting out immediately stops further app diagnostic records",
            !IsEnabled(journal) && !File.Exists(file) && !Preview(journal).Contains("\tFailed\t"));
    }

    private static async Task TestBetaAsync(string data)
    {
        var choice = OpenGeneralSettings();
        object journal = Field("diagnostics");
        var navigation = new List<string>();
        SetField("githubPageOpener", new Action<string>(navigation.Add));
        Check("Beta starts with its own diagnostics disabled even in the shared profile",
            choice.SelectedIndex == 0 && !IsEnabled(journal));
        CommitChoice(choice, 1);
        Invoke(form, "RecordApplicationError", new TimeoutException(SecretMessage));
        string path = Path.Combine(data, "BetaDiagnostics", "events.tsv");
        Check("Beta writes locally to its own diagnostic folder",
            await UntilAsync(() => SafeContains(path, "\tApplication\tFailed\tTimeout\t")) &&
            !File.Exists(Path.Combine(data, "Diagnostics", "events.tsv")));
        string report = Preview(journal);
        using (Form preview = CreatePreview(report))
        {
            preview.Show(form);
            Check("Beta preview offers local export with no GitHub or clipboard button",
                Find<Button>(preview, "ExportDiagnosticReport") != null &&
                Find<Button>(preview, "OpenDiagnosticIssues") == null &&
                Find<Button>(preview, "CopyDiagnosticReport") == null &&
                navigation.Count == 0);
        }
        VerifyExportSnapshot(report, "Beta-report.txt");
        Check("Beta preview omits the raw error contents", !ContainsPrivateMarkers(report));
        CheckLocalizedSettings();
        Invoke(form, "RecordApplicationError", new FileNotFoundException(SecretMessage));
    }

    private static void CheckLocalizedSettings()
    {
        CheckLocalizedChoice("zh-CN", "用户体验改进计划", "关闭诊断记录", "在本机记录诊断", "Beta 诊断仅保存在本机");
        CheckLocalizedChoice("zh-TW", "使用者體驗改進計畫", "關閉診斷記錄", "在本機記錄診斷", "Beta 診斷僅儲存在本機");
        Invoke(form, "ChangeLanguage", "en");
    }

    private static void CheckLocalizedChoice(string language, string label, string off, string local, string description)
    {
        Invoke(form, "ChangeLanguage", language);
        ComboBox choice = OpenGeneralSettings();
        Check("Diagnostic settings in " + language + " preserve consent and display localized controls",
            choice.AccessibleName == label && choice.Items[0].ToString() == off && choice.Items[1].ToString() == local &&
            choice.SelectedIndex == 1 && AllControls(form).OfType<Label>().Any(control => control.Visible && control.Text.Contains(description)));
        SaveCapture(form, "DiagnosticSettings-" + language + ".png");
    }

    private static Task TestBetaRestartAsync(string data)
    {
        Check("Beta preference and local records survive a restart",
            OpenGeneralSettings().SelectedIndex == 1 && Preview(Field("diagnostics")).Contains("\tApplication\tFailed\tTimeout\t"));
        return Task.FromResult(true);
    }

    private static Task TestPublicIsolatedFromBetaAsync(string data)
    {
        Check("Enabling Beta in the shared profile does not enable public diagnostics or expose Beta events",
            OpenGeneralSettings().SelectedIndex == 0 && !IsEnabled(Field("diagnostics")) &&
            !Preview(Field("diagnostics")).Contains("\tApplication\tFailed\tTimeout\t"));
        return Task.FromResult(true);
    }

    private static void VerifyExportSnapshot(string report, string filename)
    {
        string path = Path.Combine(evidence, filename);
        MethodInfo save = typeof(MainForm).GetMethod("SaveDiagnosticReport", BindingFlags.Static | BindingFlags.NonPublic);
        save.Invoke(null, new object[] { path, report });
        byte[] exported = File.ReadAllBytes(path);
        Check("Export saves exactly the preview snapshot (" + filename + ")",
            exported.SequenceEqual(new UTF8Encoding(false).GetBytes(report)) && !ContainsPrivateMarkers(File.ReadAllText(path)));
    }

    private static ComboBox OpenGeneralSettings()
    {
        Type section = typeof(MainForm).GetNestedType("SettingsSection", BindingFlags.NonPublic);
        Invoke(form, "ShowSettingsPage", Enum.Parse(section, "General"));
        var settings = Find<ComboBox>(form, "DiagnosticsChoice");
        if (settings == null || !settings.Visible) throw new InvalidOperationException("The diagnostics setting is not visible in General.");
        return settings;
    }

    private static void CommitChoice(ComboBox choice, int index)
    {
        choice.SelectedIndex = index;
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", Instance).Invoke(choice, new object[] { EventArgs.Empty });
    }

    private static Form CreatePreview(string report)
    {
        Form dialog = (Form)Invoke(form, "CreateDiagnosticPreview", report);
        dialog.Opacity = 0;
        dialog.ShowInTaskbar = false;
        return dialog;
    }

    private static string Preview(object journal) { return (string)Invoke(journal, "Preview"); }
    private static bool IsEnabled(object journal) { return (bool)journal.GetType().GetProperty("Enabled", Instance).GetValue(journal, null); }
    private static object Field(string name) { return typeof(MainForm).GetField(name, Instance).GetValue(form); }
    private static void SetField(string name, object value) { typeof(MainForm).GetField(name, Instance).SetValue(form, value); }

    private static object EnumValue(string type, string value)
    {
        return Enum.Parse(typeof(MainForm).Assembly.GetType("YrtMusic." + type, true), value);
    }

    private static T Find<T>(Control root, string name) where T : Control
    {
        return root.Controls.Find(name, true).OfType<T>().SingleOrDefault();
    }

    private static IEnumerable<Control> AllControls(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control descendant in AllControls(child)) yield return descendant;
        }
    }

    private static object Invoke(object target, string name, params object[] args)
    {
        MethodInfo method = target.GetType().GetMethod(name, Instance);
        if (method == null) throw new MissingMethodException(target.GetType().FullName, name);
        return method.Invoke(target, args);
    }

    private static bool ContainsPrivateMarkers(string text)
    {
        return text.Contains(HiddenTitle) || text.Contains(HiddenUrl) || text.Contains(HiddenPath) || text.Contains("temporary_secret_19483");
    }

    private static int PlaybackTime(string report)
    {
        string row = report.Split('\n').FirstOrDefault(line => line.Contains("\tPlayback\tCompleted\tNone\t"));
        int elapsed;
        return row != null && Int32.TryParse(row.Split('\t')[4], out elapsed) ? elapsed : 0;
    }

    private static IEnumerable<string> NormalizedLines(string content)
    {
        return content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Regex.Replace(line.Trim(), @"\s+", " "));
    }

    private static bool SafeContains(string file, string expected)
    {
        try { return File.Exists(file) && File.ReadAllText(file).Contains(expected); }
        catch (IOException) { return false; }
    }

    private static async Task<bool> UntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 80; i++)
        {
            if (predicate()) return true;
            await Task.Delay(25);
        }
        return predicate();
    }

    private static string Sha(string path)
    {
        using (var stream = File.OpenRead(path))
        using (SHA256 digest = SHA256.Create())
            return BitConverter.ToString(digest.ComputeHash(stream)).Replace("-", "");
    }

    private static Exception Unwrap(Exception error)
    {
        while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
        return error;
    }

    private static void Check(string name, bool passed)
    {
        Checks.Add(new { name = name, passed = passed });
        if (!passed) throw new InvalidOperationException("Diagnostic acceptance failed at " + name + ".");
    }

    private static void SaveCapture(Form window, string filename)
    {
        try
        {
            using (var image = new Bitmap(window.Width, window.Height))
            using (Graphics graphics = Graphics.FromImage(image))
            {
                IntPtr device = graphics.GetHdc();
                bool captured;
                try { captured = PrintWindow(window.Handle, device, 2); }
                finally { graphics.ReleaseHdc(device); }
                if (captured) image.Save(Path.Combine(evidence, filename), ImageFormat.Png);
            }
        }
        catch (Exception error) { Console.Error.WriteLine("Screenshot unavailable: " + error.Message); }
    }
}

