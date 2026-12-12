// YRT-GPT. Private app-shipped WebView2 Fixed Version host. No installed browser or user cookies are required.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed class ChromeDownload
    {
        public string FullPath { get; internal set; }
        public string SuggestedFilename { get; internal set; }
        public string Url { get; internal set; }
        public long Bytes { get; internal set; }
    }

    /// <summary>A browser-reported snapshot. TotalBytes == 0 means the total is unknown.</summary>
    public sealed class ChromeDownloadProgress
    {
        public long ReceivedBytes { get; internal set; }
        public long TotalBytes { get; internal set; }
        public string State { get; internal set; }
        public string Url { get; internal set; }
    }

    internal sealed class ChromeNavigationException : InvalidOperationException
    {
        internal readonly string NetError;

        internal ChromeNavigationException(string error, string url)
            : base(I18n.T("Chrome could not open the page: {0}. URL: {1}", error, url))
        { NetError = error; }
    }

    public sealed class ChromeSession : IDisposable
    {
        private const int MaximumMessageBytes = 8 * 1024 * 1024;
        private readonly object sync = new object();
        private readonly Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending = new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
        private readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim downloadLock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private ClientWebSocket socket;
        private Process browserProcess;
        private EventWaitHandle browserShutdown;
        private FileStream profileLock;
        private Task receiveTask;
        private int nextId;
        private bool disposed;
        private bool started;
        private bool backgroundMode;
        private string pageSession;
        private string pageTarget;
        private string pageUrl = "about:blank";
        private DownloadState activeDownload;

        // Notifications are delivered in order on a worker, never on the CDP receive loop.
        // Intermediate snapshots can be coalesced if a subscriber is slower than Chrome.
        public event Action<ChromeDownloadProgress> DownloadProgress;

        private sealed class DownloadState
        {
            public string SessionId;
            public string ReturnPageUrl;
            public string FrameId;
            public string Directory;
            public string Guid;
            public string DocumentRequestId;
            public readonly HashSet<string> ExpectedUrls = new HashSet<string>(StringComparer.Ordinal);
            public string SuggestedFilename;
            public string Url;
            public long Bytes;
            public bool Closing;
            public CancellationToken CallerCancellation;
            public readonly object ProgressSync = new object();
            public ChromeDownloadProgress PendingProgress;
            public Task ProgressWorker;
            public bool ProgressWorkerRunning;
            public bool ProgressClosed;
            public volatile bool ProgressCanceled;
            public readonly TaskCompletionSource<bool> Complete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public string PageUrl { get { lock (sync) return pageUrl; } }
        public bool IsBackground { get { lock (sync) return backgroundMode; } }
        /// <summary>The app-owned component directory, never a registry or PATH lookup.</summary>
        public static string BrowserComponentDirectory
        {
            get { return Path.Combine(Path.GetDirectoryName(typeof(ChromeSession).Assembly.Location), "Components", "Browser"); }
        }
        /// <summary>Validates that the packaged browser component is present without starting it.</summary>
        public static string BrowserExecutablePath { get { return FindChrome(); } }
        public bool IsRunning
        {
            get { lock (sync) return started && !disposed && socket != null && socket.State == WebSocketState.Open; }
        }

        public Task StartAsync(string profileDir, CancellationToken cancellationToken)
        {
            return StartAsync(profileDir, false, cancellationToken);
        }

        public Task StartAsync(string profileDir, bool background, CancellationToken cancellationToken)
        {
            return StartAsync(profileDir, background, false, cancellationToken);
        }

        internal async Task StartAsync(string profileDir, bool background, bool http11, CancellationToken cancellationToken)
        {
            if (String.IsNullOrWhiteSpace(profileDir)) throw new ArgumentException(I18n.T("An independent Chrome profile folder is required for this app."), "profileDir");
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException("ChromeSession");
                if (started || browserProcess != null) throw new InvalidOperationException(I18n.T("The Chrome session has already started. Reuse the current session."));
                backgroundMode = background;
            }
            cancellationToken.ThrowIfCancellationRequested();
            string fullProfile = Path.GetFullPath(profileDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string standardProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data").TrimEnd(Path.DirectorySeparatorChar);
            if (fullProfile.Equals(standardProfile, StringComparison.OrdinalIgnoreCase) || fullProfile.StartsWith(standardProfile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(I18n.T("Use an independent Chrome profile for this app. Your normal Chrome profile cannot be used."));
            string chrome = FindChrome();
            Directory.CreateDirectory(fullProfile);
            try
            {
                profileLock = new FileStream(Path.Combine(fullProfile, ".yrt-music-session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException(I18n.T("This app's browser profile is in use. Close the other music downloader, then retry."), ex);
            }
            try
            {
                string portFile = Path.Combine(fullProfile, "DevToolsActivePort");
                if (File.Exists(portFile)) File.Delete(portFile);
                string shutdownName = "Local\\YRTMusicBrowser-" + Guid.NewGuid().ToString("N");
                browserShutdown = new EventWaitHandle(false, EventResetMode.ManualReset, shutdownName);
                int ownerId;
                long ownerStarted;
                using (var owner = Process.GetCurrentProcess())
                {
                    ownerId = owner.Id;
                    ownerStarted = owner.StartTime.ToUniversalTime().Ticks;
                }
                var info = new ProcessStartInfo(chrome, QuoteArgument(fullProfile) + " " + (background ? "hidden" : "visible") + " " +
                    ownerId.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " +
                    ownerStarted.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + QuoteArgument(shutdownName) +
                    (http11 ? " http11" : ""));
                info.UseShellExecute = false;
                info.CreateNoWindow = background;
                info.WorkingDirectory = BrowserComponentDirectory;
                // WebView2 environment overrides cannot redirect this child to an installed
                // browser, a normal user profile, remote debugging or unsupported flags.
                foreach (string variable in new[] { "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER", "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "WEBVIEW2_RELEASE_CHANNEL_PREFERENCE", "WEBVIEW2_CHANNEL_SEARCH_KIND", "WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER", "WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER" })
                    info.EnvironmentVariables.Remove(variable);
                if (background) info.WindowStyle = ProcessWindowStyle.Hidden;
                browserProcess = Process.Start(info);
                if (browserProcess == null) throw new InvalidOperationException(I18n.T("The bundled browser could not be started. Reinstall the full YRT Music package."));
                string endpoint = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(25);
                while (DateTime.UtcNow < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (browserProcess.HasExited) throw new InvalidOperationException(I18n.T("The bundled browser could not be started. Reinstall the full YRT Music package."));
                    if (File.Exists(portFile))
                    {
                        try
                        {
                            string[] lines = File.ReadAllLines(portFile);
                            int port;
                            if (lines.Length >= 2 && Int32.TryParse(lines[0], out port) && port > 0 && port < 65536 && lines[1].StartsWith("/devtools/browser/", StringComparison.Ordinal))
                            {
                                endpoint = "ws://127.0.0.1:" + port + lines[1];
                                break;
                            }
                        }
                        catch (IOException) { }
                    }
                    await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                }
                if (endpoint == null) throw new TimeoutException(I18n.T("Chrome did not provide its local connection within 25 seconds. Check the independent browser and retry."));
                socket = new ClientWebSocket();
                socket.Options.Proxy = null;
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token))
                {
                    linked.CancelAfter(TimeSpan.FromSeconds(15));
                    await socket.ConnectAsync(new Uri(endpoint), linked.Token).ConfigureAwait(false);
                }
                receiveTask = ReceiveLoopAsync();
                var targets = await CommandAsync("Target.getTargets", null, null, cancellationToken).ConfigureAwait(false);
                object[] targetInfos = AsArray(Get(targets, "targetInfos"));
                foreach (object item in targetInfos)
                {
                    var target = AsDictionary(item);
                    if (Text(target, "type") == "page") { pageTarget = Text(target, "targetId"); break; }
                }
                if (String.IsNullOrEmpty(pageTarget))
                    pageTarget = Text(await CommandAsync("Target.createTarget", Dict("url", "about:blank"), null, cancellationToken).ConfigureAwait(false), "targetId");
                var attachment = await CommandAsync("Target.attachToTarget", Dict("targetId", pageTarget, "flatten", true), null, cancellationToken).ConfigureAwait(false);
                pageSession = Text(attachment, "sessionId");
                await CommandAsync("Page.enable", null, pageSession, cancellationToken).ConfigureAwait(false);
                await CommandAsync("Runtime.enable", null, pageSession, cancellationToken).ConfigureAwait(false);
                if (background) await SetDesktopViewportAsync(pageSession, cancellationToken).ConfigureAwait(false);
                await CommandAsync("Browser.setDownloadBehavior", Dict("behavior", "deny", "eventsEnabled", true), null, cancellationToken).ConfigureAwait(false);
                lock (sync) started = true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public async Task NavigateAsync(string url, CancellationToken cancellationToken)
        {
            RequireRunning();
            ValidateHttpUrl(url);
            lock (sync) pageUrl = url;
            var result = await CommandAsync("Page.navigate", Dict("url", url), pageSession, cancellationToken).ConfigureAwait(false);
            string error = Text(result, "errorText");
            if (!String.IsNullOrEmpty(error)) throw new ChromeNavigationException(error, url);
        }

        internal async Task DisablePageCacheAsync(CancellationToken token)
        {
            RequireRunning();
            await CommandAsync("Network.enable", null, pageSession, token).ConfigureAwait(false);
            await CommandAsync("Network.setCacheDisabled", Dict("cacheDisabled", true), pageSession, token).ConfigureAwait(false);
        }

        public Task<object> EvaluateAsync(string javascript, CancellationToken cancellationToken)
        {
            RequireRunning();
            return EvaluateOnSessionAsync(javascript, pageSession, cancellationToken);
        }

        internal async Task MovePagePointerAsync(double x, double y, CancellationToken cancellationToken)
        {
            RequireRunning();
            ValidatePagePoint(x, y);
            cancellationToken.ThrowIfCancellationRequested();
            await CommandAsync("Input.dispatchMouseEvent",
                Dict("type", "mouseMoved", "x", x, "y", y, "button", "none", "buttons", 0),
                pageSession, cancellationToken, 2000).ConfigureAwait(false);
        }

        private static void ValidatePagePoint(double x, double y)
        {
            if (Double.IsNaN(x) || Double.IsInfinity(x) || x < 0 || Double.IsNaN(y) || Double.IsInfinity(y) || y < 0)
                throw new ArgumentOutOfRangeException("x", "The page control is outside the viewport.");
        }

        internal async Task ClickPagePointAsync(double x, double y, CancellationToken cancellationToken)
        {
            RequireRunning();
            ValidatePagePoint(x, y);
            cancellationToken.ThrowIfCancellationRequested();
            System.Runtime.ExceptionServices.ExceptionDispatchInfo failure;
            try
            {
                await DispatchLeftMouseAsync("mousePressed", x, y, cancellationToken).ConfigureAwait(false);
                await DispatchLeftMouseAsync("mouseReleased", x, y, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception error) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error); }
            // A cancelled command may already have reached the browser. Release away from the control.
            using (var cleanup = new CancellationTokenSource(TimeSpan.FromMilliseconds(400)))
            {
                try { await DispatchLeftMouseAsync("mouseReleased", -1, -1, cleanup.Token).ConfigureAwait(false); }
                catch (Exception) { }
            }
            failure.Throw();
        }

        private Task<Dictionary<string, object>> DispatchLeftMouseAsync(string type, double x, double y, CancellationToken token)
        {
            return CommandAsync("Input.dispatchMouseEvent",
                Dict("type", type, "x", x, "y", y, "button", "left", "buttons", type == "mousePressed" ? 1 : 0, "clickCount", 1),
                pageSession, token, 2000);
        }

        private async Task<object> EvaluateOnSessionAsync(string javascript, string session, CancellationToken cancellationToken)
        {
            var result = await CommandAsync("Runtime.evaluate", Dict("expression", javascript, "returnByValue", true, "awaitPromise", true, "userGesture", true), session, cancellationToken, 45000).ConfigureAwait(false);
            var exception = Get(result, "exceptionDetails") as Dictionary<string, object>;
            if (exception != null)
            {
                var details = Get(exception, "exception") as Dictionary<string, object>;
                string description = details == null ? Text(exception, "text") : Text(details, "description");
                throw new InvalidOperationException(I18n.T("The page operation failed: {0}", description));
            }
            var remote = AsDictionary(Get(result, "result"));
            return Get(remote, "value");
        }

        public async Task BringToFrontAsync(CancellationToken cancellationToken)
        {
            RequireRunning();
            cancellationToken.ThrowIfCancellationRequested();
            if (IsBackground) return;
            await CommandAsync("Page.bringToFront", null, pageSession, cancellationToken).ConfigureAwait(false);
        }

        private Task<Dictionary<string, object>> SetDesktopViewportAsync(string session, CancellationToken cancellationToken)
        {
            // Desktop layout only. The real Chrome user agent and normal request headers are unchanged.
            return CommandAsync("Emulation.setDeviceMetricsOverride", Dict("width", 1440, "height", 1000,
                "deviceScaleFactor", 1, "mobile", false, "screenWidth", 1440, "screenHeight", 1000), session, cancellationToken);
        }

        public async Task<ChromeDownload> DownloadAsync(string url, string destinationDirectory, CancellationToken cancellationToken)
        {
            RequireRunning();
            ValidateHttpUrl(url);
            if (String.IsNullOrWhiteSpace(destinationDirectory)) throw new ArgumentException(I18n.T("The download folder cannot be empty."), "destinationDirectory");
            await downloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            DownloadState state = null;
            CancellationTokenRegistration progressCancellation = default(CancellationTokenRegistration);
            ChromeDownload completed = null;
            Exception failure = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                string destination = Path.GetFullPath(destinationDirectory);
                Directory.CreateDirectory(destination);
                state = new DownloadState();
                state.CallerCancellation = cancellationToken;
                progressCancellation = cancellationToken.Register(delegate { CancelProgressNotifications(state); });
                state.Directory = Path.Combine(destination, ".yrt-chrome-" + System.Guid.NewGuid().ToString("N"));
                state.Url = url;
                state.ExpectedUrls.Add(NormalizeDownloadUrl(url));
                Directory.CreateDirectory(state.Directory);
                // WebView2 owns its page/controller. Reuse this isolated page rather than
                // asking the browser to create a standalone tab/window outside the host.
                state.SessionId = pageSession;
                state.ReturnPageUrl = PageUrl;
                await CommandAsync("Page.enable", null, state.SessionId, cancellationToken).ConfigureAwait(false);
                await CommandAsync("Runtime.enable", null, state.SessionId, cancellationToken).ConfigureAwait(false);
                if (IsBackground) await SetDesktopViewportAsync(state.SessionId, cancellationToken).ConfigureAwait(false);
                await CommandAsync("Network.enable", null, state.SessionId, cancellationToken).ConfigureAwait(false);
                var tree = await CommandAsync("Page.getFrameTree", null, state.SessionId, cancellationToken).ConfigureAwait(false);
                state.FrameId = Text(AsDictionary(Get(AsDictionary(Get(tree, "frameTree")), "frame")), "id");
                if (String.IsNullOrEmpty(state.FrameId)) throw new InvalidOperationException(I18n.T("Chrome did not return a download-page ID. The download cannot be associated safely."));
                lock (sync) activeDownload = state;
                await CommandAsync("Browser.setDownloadBehavior", Dict("behavior", "allowAndName", "downloadPath", state.Directory, "eventsEnabled", true), null, cancellationToken).ConfigureAwait(false);
                var navigation = await CommandAsync("Page.navigate", Dict("url", url), state.SessionId, cancellationToken).ConfigureAwait(false);
                bool isDownload = Get(navigation, "isDownload") is bool && (bool)Get(navigation, "isDownload");
                string navigationError = Text(navigation, "errorText");
                if (!String.IsNullOrEmpty(navigationError) && navigationError != "net::ERR_ABORTED")
                    throw new InvalidOperationException(I18n.T("Chrome could not access the download link: {0}", navigationError));
                if (!isDownload)
                {
                    // Chrome opens inline audio in its normal media viewer. A same-origin download link
                    // in that document is a normal browser operation; no response interception or CORS bypass.
                    await TriggerInlineDownloadAsync(state, cancellationToken).ConfigureAwait(false);
                }
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(5));
                    using (timeout.Token.Register(delegate { state.Complete.TrySetCanceled(); }))
                    {
                        try { await state.Complete.Task.ConfigureAwait(false); }
                        catch (OperationCanceledException)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (lifetime.IsCancellationRequested) throw new InvalidOperationException(I18n.T("The Chrome session closed during the download."));
                            throw new TimeoutException(I18n.T("Chrome did not finish the download within 5 minutes. The link may support streaming only, require confirmation, or have expired."));
                        }
                    }
                }
                string source = Path.Combine(state.Directory, state.Guid);
                DateTime fileDeadline = DateTime.UtcNow.AddSeconds(5);
                while (!File.Exists(source) && DateTime.UtcNow < fileDeadline)
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                if (!File.Exists(source)) throw new IOException(I18n.T("Chrome reported completion, but this download file does not exist."));
                var file = new FileInfo(source);
                if (file.Length == 0) throw new IOException(I18n.T("The downloaded file is empty and was not saved as a successful download."));
                string safeName = SafeFilename(state.SuggestedFilename);
                string resultPath = MoveWithoutOverwrite(source, destination, safeName);
                completed = new ChromeDownload { FullPath = resultPath, SuggestedFilename = state.SuggestedFilename, Url = state.Url, Bytes = new FileInfo(resultPath).Length };
            }
            catch (Exception ex) { failure = ex; }
            try
            {
                if (state != null)
                {
                    lock (sync) state.Closing = true;
                    await CloseProgressNotificationsAsync(state, failure != null || cancellationToken.IsCancellationRequested).ConfigureAwait(false);
                    if (!String.IsNullOrEmpty(state.Guid) && !state.Complete.Task.IsCompleted)
                        await BestEffortCommandAsync("Browser.cancelDownload", Dict("guid", state.Guid), null).ConfigureAwait(false);
                    // Cancellation also marks Complete canceled, so ask Chrome to stop unless it really completed.
                    if (!String.IsNullOrEmpty(state.Guid) && (state.Complete.Task.IsCanceled || state.Complete.Task.IsFaulted))
                        await BestEffortCommandAsync("Browser.cancelDownload", Dict("guid", state.Guid), null).ConfigureAwait(false);
                    await BestEffortCommandAsync("Browser.setDownloadBehavior", Dict("behavior", "deny", "eventsEnabled", true), null).ConfigureAwait(false);
                    await BestEffortCommandAsync("Network.disable", null, pageSession).ConfigureAwait(false);
                    if (!String.IsNullOrEmpty(state.ReturnPageUrl) && !String.Equals(PageUrl, state.ReturnPageUrl, StringComparison.Ordinal))
                        await BestEffortCommandAsync("Page.navigate", Dict("url", state.ReturnPageUrl), pageSession).ConfigureAwait(false);
                    lock (sync) { if (Object.ReferenceEquals(activeDownload, state)) activeDownload = null; }
                    await CleanupDownloadAsync(state).ConfigureAwait(false);
                }
            }
            finally { progressCancellation.Dispose(); downloadLock.Release(); }
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return completed;
        }

        private async Task TriggerInlineDownloadAsync(DownloadState state, CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            Exception last = null;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (sync) { if (!String.IsNullOrEmpty(state.Guid)) return; }
                try
                {
                    object ready = await EvaluateOnSessionAsync("(function(){if(document.readyState==='loading'||location.protocol!=='http:'&&location.protocol!=='https:')return false;var a=document.createElement('a');a.href=location.href;a.download='';document.body.appendChild(a);a.click();a.remove();return true;})()", state.SessionId, cancellationToken).ConfigureAwait(false);
                    if (ready is bool && (bool)ready) return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { last = ex; }
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
            throw new InvalidOperationException(I18n.T("The link did not open a downloadable page. Check it in the verification browser. {0}", last == null ? "" : last.Message), last);
        }

        private async Task CleanupDownloadAsync(DownloadState state)
        {
            // Never recursively delete a destination directory or remove any unrelated files.
            for (int attempt = 0; attempt < 12; attempt++)
            {
                bool retry = false;
                if (!String.IsNullOrEmpty(state.Guid))
                {
                    foreach (string suffix in new[] { "", ".crdownload" })
                    {
                        string path = Path.Combine(state.Directory, state.Guid + suffix);
                        try { if (File.Exists(path)) File.Delete(path); }
                        catch (IOException) { retry = true; }
                        catch (UnauthorizedAccessException) { retry = true; }
                    }
                }
                try { if (Directory.Exists(state.Directory) && Directory.GetFileSystemEntries(state.Directory).Length == 0) Directory.Delete(state.Directory, false); }
                catch (IOException) { retry = true; }
                catch (UnauthorizedAccessException) { retry = true; }
                if (!retry) return;
                await Task.Delay(150).ConfigureAwait(false);
            }
        }

        private async Task<Dictionary<string, object>> CommandAsync(string method, Dictionary<string, object> parameters, string session, CancellationToken cancellationToken, int timeoutMilliseconds = 20000)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (socket == null || socket.State != WebSocketState.Open) throw new InvalidOperationException(I18n.T("The independent Chrome connection is disconnected. Reopen the app's browser."));
            int id = Interlocked.Increment(ref nextId);
            var completion = new TaskCompletionSource<Dictionary<string, object>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var command = Dict("id", id, "method", method);
            if (parameters != null) command["params"] = parameters;
            if (!String.IsNullOrEmpty(session)) command["sessionId"] = session;
            byte[] data = Encoding.UTF8.GetBytes(NewSerializer().Serialize(command));
            lock (sync) pending.Add(id, completion);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token))
            {
                timeout.CancelAfter(timeoutMilliseconds);
                using (timeout.Token.Register(delegate { completion.TrySetCanceled(); }))
                {
                    try
                    {
                        await sendLock.WaitAsync(timeout.Token).ConfigureAwait(false);
                        try
                        {
                            timeout.Token.ThrowIfCancellationRequested();
                            // Cancel a caller's pending command, not the shared websocket transport.
                            // Interrupting ClientWebSocket.SendAsync can abort all unrelated commands.
                            using (var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                            {
                                sendTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                                await socket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, sendTimeout.Token).ConfigureAwait(false);
                            }
                        }
                        finally { sendLock.Release(); }
                        var response = await completion.Task.ConfigureAwait(false);
                        var error = Get(response, "error") as Dictionary<string, object>;
                        if (error != null) throw new InvalidOperationException(I18n.T("Chrome {0}: {1}", method, Text(error, "message")));
                        return AsDictionary(Get(response, "result"));
                    }
                    catch (OperationCanceledException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (lifetime.IsCancellationRequested) throw new InvalidOperationException(I18n.T("The independent Chrome session is already closed."));
                        throw new TimeoutException(I18n.T("The Chrome operation timed out: {0}", method));
                    }
                    finally { lock (sync) pending.Remove(id); }
                }
            }
        }

        private async Task ReceiveLoopAsync()
        {
            Exception failure = null;
            try
            {
                byte[] buffer = new byte[16384];
                while (!lifetime.IsCancellationRequested)
                {
                    using (var message = new MemoryStream())
                    {
                        WebSocketReceiveResult part;
                        do
                        {
                            part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), lifetime.Token).ConfigureAwait(false);
                            if (part.MessageType == WebSocketMessageType.Close) throw new IOException(I18n.T("The independent Chrome window has closed."));
                            if (part.MessageType != WebSocketMessageType.Text) throw new IOException(I18n.T("Chrome returned an unsupported message format."));
                            if (message.Length + part.Count > MaximumMessageBytes) throw new IOException(I18n.T("Chrome returned more than the 8 MB limit. Reduce the amount of page data requested."));
                            message.Write(buffer, 0, part.Count);
                        } while (!part.EndOfMessage);
                        string json = new UTF8Encoding(false, true).GetString(message.ToArray());
                        var content = AsDictionary(NewSerializer().DeserializeObject(json));
                        object idValue = Get(content, "id");
                        if (idValue != null)
                        {
                            TaskCompletionSource<Dictionary<string, object>> completion;
                            lock (sync) pending.TryGetValue(Convert.ToInt32(idValue), out completion);
                            if (completion != null) completion.TrySetResult(content);
                        }
                        else DispatchEvent(content);
                    }
                }
            }
            catch (OperationCanceledException) { failure = new IOException(I18n.T("The independent Chrome session has closed.")); }
            catch (Exception ex) { failure = new IOException(I18n.T("The independent Chrome connection was interrupted: {0}", ex.Message), ex); }
            finally
            {
                lock (sync)
                {
                    started = false;
                    foreach (var item in pending.Values) item.TrySetException(failure ?? new IOException(I18n.T("The independent Chrome connection ended.")));
                    if (activeDownload != null) activeDownload.Complete.TrySetException(failure ?? new IOException(I18n.T("The independent Chrome connection ended during the download.")));
                }
            }
        }

        private void DispatchEvent(Dictionary<string, object> content)
        {
            string method = Text(content, "method");
            var parameters = AsDictionary(Get(content, "params"));
            if (method == "Page.frameNavigated" && Text(content, "sessionId") == pageSession)
            {
                var frame = AsDictionary(Get(parameters, "frame"));
                if (String.IsNullOrEmpty(Text(frame, "parentId"))) lock (sync) pageUrl = Text(frame, "url");
            }
            else if (method == "Network.requestWillBeSent")
            {
                lock (sync)
                {
                    if (activeDownload != null && Text(content, "sessionId") == activeDownload.SessionId && Text(parameters, "frameId") == activeDownload.FrameId && Text(parameters, "type") == "Document")
                    {
                        string requestId = Text(parameters, "requestId");
                        string requestUrl = NormalizeDownloadUrl(Text(AsDictionary(Get(parameters, "request")), "url"));
                        if (String.IsNullOrEmpty(activeDownload.DocumentRequestId) && activeDownload.ExpectedUrls.Contains(requestUrl))
                            activeDownload.DocumentRequestId = requestId;
                        if (!String.IsNullOrEmpty(requestId) && requestId == activeDownload.DocumentRequestId)
                            activeDownload.ExpectedUrls.Add(requestUrl);
                    }
                }
            }
            else if (method == "Browser.downloadWillBegin")
            {
                string guid = Text(parameters, "guid");
                bool accept = false;
                lock (sync)
                {
                    if (activeDownload != null && !activeDownload.Closing && !activeDownload.Complete.Task.IsCompleted && String.IsNullOrEmpty(activeDownload.Guid) && Text(parameters, "frameId") == activeDownload.FrameId && activeDownload.ExpectedUrls.Contains(NormalizeDownloadUrl(Text(parameters, "url"))))
                    {
                        activeDownload.Guid = guid;
                        activeDownload.SuggestedFilename = Text(parameters, "suggestedFilename");
                        activeDownload.Url = Text(parameters, "url");
                        accept = true;
                    }
                }
                if (!accept && !String.IsNullOrEmpty(guid))
                {
                    // Keep only the explicitly requested download in this program's isolated browser.
                    Task ignored = BestEffortCommandAsync("Browser.cancelDownload", Dict("guid", guid), null);
                }
            }
            else if (method == "Browser.downloadProgress")
            {
                DownloadState current;
                ChromeDownloadProgress progress;
                string status = Text(parameters, "state");
                lock (sync)
                {
                    current = activeDownload;
                    if (current == null || current.Closing || current.Complete.Task.IsCompleted || String.IsNullOrEmpty(current.Guid) || Text(parameters, "guid") != current.Guid) return;
                    if (status != "inProgress" && status != "completed" && status != "canceled") return;
                    current.Bytes = NonNegativeByteCount(Get(parameters, "receivedBytes"));
                    progress = new ChromeDownloadProgress {
                        ReceivedBytes = current.Bytes,
                        TotalBytes = NonNegativeByteCount(Get(parameters, "totalBytes")),
                        State = status,
                        Url = current.Url
                    };
                }
                // Publish before releasing the completion waiter, so the actual browser completion
                // snapshot is drained before a successful DownloadAsync returns.
                QueueProgressNotification(current, progress);
                if (status == "completed") current.Complete.TrySetResult(true);
                else if (status == "canceled") current.Complete.TrySetException(new IOException(I18n.T("Chrome cancelled this download. The link may have expired, a browser safety check may have intervened, or the user may have cancelled. Check the verification browser's download message.")));
            }
        }

        private static long NonNegativeByteCount(object value)
        {
            if (value == null) return 0;
            try { return Math.Max(0, Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)); }
            catch (FormatException) { return 0; }
            catch (InvalidCastException) { return 0; }
            catch (OverflowException) { return 0; }
        }

        private void QueueProgressNotification(DownloadState state, ChromeDownloadProgress progress)
        {
            if (DownloadProgress == null || state.CallerCancellation.IsCancellationRequested || lifetime.IsCancellationRequested) return;
            lock (state.ProgressSync)
            {
                if (state.ProgressClosed || state.ProgressCanceled) return;
                state.PendingProgress = progress;
                if (state.ProgressWorkerRunning) return;
                state.ProgressWorkerRunning = true;
                state.ProgressWorker = Task.Run(delegate { DrainProgressNotifications(state); });
            }
        }

        private void DrainProgressNotifications(DownloadState state)
        {
            while (true)
            {
                ChromeDownloadProgress progress;
                lock (state.ProgressSync)
                {
                    if (state.ProgressCanceled || state.CallerCancellation.IsCancellationRequested || lifetime.IsCancellationRequested)
                        state.PendingProgress = null;
                    progress = state.PendingProgress;
                    state.PendingProgress = null;
                    if (progress == null) { state.ProgressWorkerRunning = false; return; }
                }
                Action<ChromeDownloadProgress> handler = DownloadProgress;
                if (handler == null) continue;
                foreach (Action<ChromeDownloadProgress> subscriber in handler.GetInvocationList())
                {
                    if (state.ProgressCanceled || state.CallerCancellation.IsCancellationRequested || lifetime.IsCancellationRequested) break;
                    // A subscriber must not break transport processing or other subscribers.
                    // No global/progress lock is held while user code executes.
                    try { subscriber(progress); } catch { }
                }
            }
        }

        private static void CancelProgressNotifications(DownloadState state)
        {
            if (state == null) return;
            lock (state.ProgressSync)
            {
                state.ProgressCanceled = true;
                state.PendingProgress = null;
            }
        }

        private async Task CloseProgressNotificationsAsync(DownloadState state, bool cancel)
        {
            Task worker;
            lock (state.ProgressSync)
            {
                state.ProgressClosed = true;
                if (cancel) { state.ProgressCanceled = true; state.PendingProgress = null; }
                worker = state.ProgressWorker;
            }
            if (worker != null)
            {
                // Normal subscribers are short notifications. Keep browser cleanup bounded even
                // if an external subscriber blocks; a stopped state can dispatch no later snapshot.
                Task finished = await Task.WhenAny(worker, Task.Delay(2000)).ConfigureAwait(false);
                if (finished != worker) CancelProgressNotifications(state);
            }
        }

        private async Task BestEffortCommandAsync(string method, Dictionary<string, object> parameters, string session)
        {
            try { await CommandAsync(method, parameters, session, CancellationToken.None, 2500).ConfigureAwait(false); }
            catch { }
        }

        private void RequireRunning()
        {
            if (disposed) throw new ObjectDisposedException("ChromeSession");
            if (!IsRunning) throw new InvalidOperationException(I18n.T("Start the app's independent Chrome browser first."));
        }

        public void Dispose()
        {
            DownloadState stoppingDownload;
            lock (sync) { if (disposed) return; disposed = true; stoppingDownload = activeDownload; }
            CancelProgressNotifications(stoppingDownload);
            try { if (browserShutdown != null) browserShutdown.Set(); } catch { }
            try
            {
                if (socket != null && socket.State == WebSocketState.Open)
                    BestEffortCommandAsync("Browser.close", null, null).GetAwaiter().GetResult();
            }
            catch { }
            lifetime.Cancel();
            try { if (socket != null) socket.Abort(); } catch { }
            try { if (socket != null) socket.Dispose(); } catch { }
            if (browserProcess != null)
            {
                try
                {
                    if (!browserProcess.HasExited && !browserProcess.WaitForExit(4000))
                    {
                        browserProcess.Kill();
                        browserProcess.WaitForExit(2000);
                    }
                }
                catch { }
                browserProcess.Dispose();
            }
            if (browserShutdown != null) browserShutdown.Dispose();
            if (profileLock != null) profileLock.Dispose();
        }

        private static string FindChrome()
        {
            string component = Path.GetFullPath(BrowserComponentDirectory);
            string directory = Path.Combine(component, "Runtime", ArchitectureConfig.WebViewRuntimeDirectory);
            string executable = Path.Combine(component, "YrtBrowserHost.exe");
            // A damaged component never falls back to an installed Chrome/Edge or PATH binary.
            foreach (string required in new[] { "msedgewebview2.exe", "msedge.dll", "icudtl.dat", "resources.pak", "locales\\en-US.pak" })
                if (!File.Exists(Path.Combine(directory, required)))
                    throw new FileNotFoundException(I18n.T("The bundled browser component is missing or incomplete. Reinstall the full YRT Music package."));
            foreach (string required in new[] { "YrtBrowserHost.exe", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll", "Component.json", "Licenses\\Runtime-EULA.txt", "Licenses\\SDK-LICENSE.txt" })
                if (!File.Exists(Path.Combine(component, required)))
                    throw new FileNotFoundException(I18n.T("The bundled browser component is missing or incomplete. Reinstall the full YRT Music package."));
            string current = directory;
            while (current != null && current.Length >= component.Length)
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(I18n.T("The bundled browser component cannot be a linked folder. Reinstall the full YRT Music package."));
                if (String.Equals(current, component, StringComparison.OrdinalIgnoreCase)) break;
                current = Path.GetDirectoryName(current);
            }
            if ((File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(I18n.T("The bundled browser component cannot be a linked file. Reinstall the full YRT Music package."));
            return executable;
        }

        private static string NormalizeDownloadUrl(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) return value ?? "";
            var builder = new UriBuilder(uri);
            builder.Fragment = "";
            return builder.Uri.AbsoluteUri;
        }

        private static void ValidateHttpUrl(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || (uri.Scheme != "https" && uri.Scheme != "http") || !String.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException(I18n.T("Only normal HTTP/HTTPS page or download links without embedded credentials are supported."), "value");
        }

        private static string QuoteArgument(string value)
        {
            // Directory paths cannot contain quotes on Windows; no shell is involved.
            if (value.IndexOf('"') >= 0) throw new ArgumentException(I18n.T("The browser profile folder contains an invalid character."));
            return "\"" + value.TrimEnd('\\') + "\"";
        }

        private static string SafeFilename(string suggested)
        {
            if (String.IsNullOrWhiteSpace(suggested)) suggested = "Download.bin";
            suggested = suggested.Replace('/', '_').Replace('\\', '_');
            foreach (char invalid in Path.GetInvalidFileNameChars()) suggested = suggested.Replace(invalid, '_');
            suggested = suggested.Trim().TrimEnd('.', ' ');
            if (suggested.Length == 0) suggested = "Download.bin";
            if (suggested.Length > 150)
            {
                string extension = Path.GetExtension(suggested);
                if (extension.Length > 16) extension = ".bin";
                suggested = suggested.Substring(0, 130) + extension;
            }
            string stem = suggested.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || stem.StartsWith("COM", StringComparison.Ordinal) && stem.Length == 4 && Char.IsDigit(stem[3]) || stem.StartsWith("LPT", StringComparison.Ordinal) && stem.Length == 4 && Char.IsDigit(stem[3])) suggested = "_" + suggested;
            return suggested;
        }

        private static string MoveWithoutOverwrite(string source, string destination, string filename)
        {
            string extension = Path.GetExtension(filename);
            string stem = Path.GetFileNameWithoutExtension(filename);
            for (int suffix = 0; suffix < 10000; suffix++)
            {
                string target = Path.Combine(destination, suffix == 0 ? filename : stem + " (" + suffix + ")" + extension);
                try { File.Move(source, target); return target; }
                catch (IOException) { if (!File.Exists(target)) throw; }
            }
            throw new IOException(I18n.T("Too many files have this name in the download folder. Organize the folder and retry."));
        }

        private static JavaScriptSerializer NewSerializer() { return new JavaScriptSerializer { MaxJsonLength = MaximumMessageBytes, RecursionLimit = 100 }; }
        private static Dictionary<string, object> Dict(params object[] pairs)
        {
            var result = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2) result.Add((string)pairs[i], pairs[i + 1]);
            return result;
        }
        private static Dictionary<string, object> AsDictionary(object value) { return value as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        private static object Get(Dictionary<string, object> value, string key) { object result; return value != null && value.TryGetValue(key, out result) ? result : null; }
        private static string Text(Dictionary<string, object> value, string key) { object result = Get(value, key); return result == null ? "" : Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture); }
        private static object[] AsArray(object value)
        {
            var array = value as object[];
            if (array != null) return array;
            var list = value as ArrayList;
            return list == null ? new object[0] : list.ToArray();
        }
    }
}
