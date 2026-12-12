// YRT-GPT. Official YouTube video playback in an independent app-hosted window.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        // The HTTPS origin reflects the application name in app.manifest.
        private const string YouTubeVideoOrigin = "https://yrtmusic.app";
        private YouTubeVideoDialog youtubeVideoWindow;
        private Action<ProcessStartInfo> youTubeVideoBrowserLauncher;

        private static bool CanOpenYouTubeVideo(MusicItem item)
        {
            string id;
            return item != null && String.Equals(item.ProviderId, "youtube", StringComparison.Ordinal) &&
                AudioSources.TryYouTubeId(item.SourcePage, out id) &&
                String.Equals(item.SourceId, id, StringComparison.Ordinal);
        }

        private void OpenYouTubeVideo(MusicItem item)
        {
            if (SettingsPageVisible || !CanWatchYouTubeVideo(item)) return;

            if (!desktop.UseBuiltInYouTubePlayer)
            {
                var startInfo = new ProcessStartInfo("https://www.youtube.com/watch?v=" + item.SourceId)
                    { UseShellExecute = true };
                try
                {
                    if (youTubeVideoBrowserLauncher != null) youTubeVideoBrowserLauncher(startInfo);
                    else Process.Start(startInfo);
                }
                catch (Win32Exception)
                {
                    SetStatus("Could not open the YouTube video in the Windows default browser.", true);
                }
                return;
            }

            var previous = youtubeVideoWindow;
            if (previous != null && previous.LocalPath == null && previous.VideoId == item.SourceId)
            {
                ActivateVideoWindow(previous);
                return;
            }
            string title = "YRT Music · " + I18n.T("Music video") + " · " + item.Title;
            var video = new YouTubeVideoDialog(title, item.SourceId, Path.Combine(dataDir, "video-profile"),
                Screen.FromControl(this).WorkingArea, palette);
            ShowVideoWindow(video);
        }

        private void OpenDownloadedVideo(DownloadedVideoRecord record)
        {
            string path = Path.GetFullPath(record.FilePath);
            if (!String.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(I18n.T("The downloaded video could not be played."));
            var previous = youtubeVideoWindow;
            if (previous != null && String.Equals(previous.LocalPath, path, StringComparison.OrdinalIgnoreCase))
            {
                ActivateVideoWindow(previous);
                return;
            }
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            CachePlaybackTicket playback;
            try
            {
                if (youtubeStreamingServer == null) youtubeStreamingServer = new CachePlaybackServer();
                playback = youtubeStreamingServer.RegisterVideoForBrowser(
                    () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), file.Length, file.Dispose);
            }
            catch { file.Dispose(); throw; }
            try
            {
                string title = "YRT Music · " + I18n.T("Music video") + " · " + record.Title;
                var video = new YouTubeVideoDialog(title, record.VideoId, Path.Combine(dataDir, "video-profile"),
                    Screen.FromControl(this).WorkingArea, palette, playback, path);
                ShowVideoWindow(video);
            }
            catch { playback.Dispose(); throw; }
        }

        private static void ActivateVideoWindow(YouTubeVideoDialog video)
        {
            if (video.WindowState == FormWindowState.Minimized) video.WindowState = FormWindowState.Normal;
            video.Activate();
        }

        private void ShowVideoWindow(YouTubeVideoDialog video)
        {
            var previous = youtubeVideoWindow;
            if (previous != null) previous.Close();
            else
            {
                if (openingPreview || sequentialOpening) StopPreview();
                else
                {
                    sequentialAdvancePending = false;
                    PlaybackSnapshot current = player.Current;
                    if (current != null && (current.State == "Playing" || current.State == "Buffering"))
                        player.Pause();
                }
            }
            youtubeVideoWindow = video;
            FormClosedEventHandler mainClosed = delegate { video.Close(); };
            EventHandler mainDisposed = delegate { video.Dispose(); };
            FormClosed += mainClosed;
            Disposed += mainDisposed;
            video.Disposed += delegate
            {
                FormClosed -= mainClosed;
                Disposed -= mainDisposed;
                if (ReferenceEquals(youtubeVideoWindow, video)) youtubeVideoWindow = null;
            };
            try { video.Show(); }
            catch { video.Dispose(); throw; }
        }

        private static bool IsYouTubeVideoNavigationAllowed(string destination, string expectedDocumentUrl)
        {
            return !String.IsNullOrEmpty(expectedDocumentUrl) &&
                String.Equals(destination, expectedDocumentUrl, StringComparison.Ordinal);
        }

        private sealed class YouTubeVideoDialog : Form
        {
            private readonly Panel browserHost;
            private readonly Label status;
            private readonly string videoId, documentUrl, profilePath;
            private readonly CachePlaybackTicket localPlayback;
            private readonly Rectangle startingWorkArea;
            private readonly Icon videoIcon;
            // Keep the native SDK type out of the dialog's fields so the UI can open
            // and report an initialization error even when the component is absent.
            private object controller;
            private ulong? navigationId;
            private bool ended;
            private Rectangle windowedBounds;
            private Size windowedMinimumSize;
            private FormWindowState windowedState;
            private bool fullScreen;

            internal string VideoId { get { return videoId; } }
            internal string LocalPath { get; private set; }

            internal YouTubeVideoDialog(string title, string videoId, string privateProfilePath, Rectangle workArea,
                ThemePalette theme, CachePlaybackTicket localPlayback = null, string localPath = null)
            {
                this.videoId = videoId;
                this.localPlayback = localPlayback;
                LocalPath = localPath;
                documentUrl = localPlayback == null
                    ? YouTubeVideoOrigin + "/player/" + Uri.EscapeDataString(videoId)
                    : new Uri(localPlayback.Url).GetLeftPart(UriPartial.Authority) + "/saved-player/" + Guid.NewGuid().ToString("N");
                profilePath = Path.GetFullPath(privateProfilePath);
                startingWorkArea = workArea;
                Name = "YouTubeVideoDialog";
                Text = title;
                videoIcon = ExtractApplicationIcon();
                if (videoIcon != null) Icon = videoIcon;
                ShowInTaskbar = true;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.Dpi;
                AutoScaleDimensions = new SizeF(96, 96);
                FormBorderStyle = FormBorderStyle.Sizable;
                ClientSize = new Size(1024, 648);

                browserHost = new Panel { Name = "YouTubeVideoHost", Dock = DockStyle.Fill, BackColor = Color.FromArgb(20, 20, 20), TabStop = true };
                status = new Label
                {
                    Name = "YouTubeVideoStatus",
                    Text = I18n.T(localPlayback == null ? "Loading YouTube video…" : "Loading downloaded video…"),
                    Dock = DockStyle.Fill, ForeColor = Color.White, Padding = new Padding(20),
                    TextAlign = ContentAlignment.MiddleCenter
                };
                browserHost.Controls.Add(status);
                browserHost.Resize += delegate { ResizeBrowser(); };
                Controls.Add(browserHost);
                HandleCreated += delegate { if (!ended) theme.ApplyTitleBar(this); };
            }

            protected override void OnLoad(EventArgs e)
            {
                base.OnLoad(e);
                UpdateMinimumVideoSize(startingWorkArea);
                Size = FitPlayerSize(new Size(1040, 670), startingWorkArea);
                Location = new Point(startingWorkArea.Left + (startingWorkArea.Width - Width) / 2,
                    startingWorkArea.Top + (startingWorkArea.Height - Height) / 2);
            }

            protected override void OnDpiChanged(DpiChangedEventArgs e)
            {
                base.OnDpiChanged(e);
                if (!fullScreen) UpdateMinimumVideoSize(Screen.FromControl(this).WorkingArea);
            }

            private void UpdateMinimumVideoSize(Rectangle workArea)
            {
                // Keep room for a 200 CSS pixel video plus the responsive transport at the monitor's DPI.
                MinimumSize = FitPlayerSize(new Size(500, 370), workArea);
            }

            private Size FitPlayerSize(Size logical, Rectangle workArea)
            {
                return new Size(Math.Min((int)Math.Round(logical.Width * DeviceDpi / 96d), workArea.Width),
                    Math.Min((int)Math.Round(logical.Height * DeviceDpi / 96d), workArea.Height));
            }

            protected override async void OnShown(EventArgs e)
            {
                base.OnShown(e);
                if (ended) return;
                try
                {
                    await Task.Run((Action)WebAudioDependencies.Initialize);
                    if (ended) return;
                    await InitializeBrowserAsync();
                }
                catch (Exception)
                {
                    ShowBrowserFailure();
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private async Task InitializeBrowserAsync()
            {
                string runtime = Path.Combine(Path.GetDirectoryName(typeof(MainForm).Assembly.Location),
                    "Components", "Browser", "Runtime", ArchitectureConfig.WebViewRuntimeDirectory);
                string executable = Path.Combine(runtime, "msedgewebview2.exe");
                if (!File.Exists(executable)) throw new FileNotFoundException();
                foreach (string variable in new[] { "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER",
                    "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER", "WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER" })
                    if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
                        throw new InvalidOperationException("An external WebView2 override is active.");

                var environment = await CoreWebView2Environment.CreateAsync(runtime, profilePath, WebMediaAcceleration.CreateOptions(null));
                if (ended) return;
                if (!String.Equals(Path.GetFullPath(environment.UserDataFolder), profilePath, StringComparison.OrdinalIgnoreCase) ||
                    !environment.BrowserVersionString.StartsWith("156.0.4314.58", StringComparison.Ordinal))
                    throw new InvalidOperationException("The fixed video runtime or its profile could not be verified.");

                var options = environment.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = true;
                var created = await environment.CreateCoreWebView2ControllerAsync(browserHost.Handle, options);
                if (ended) { created.Close(); return; }
                controller = created;
                created.IsVisible = false;
                var browser = created.CoreWebView2;
                if (!browser.Profile.IsInPrivateModeEnabled)
                    throw new InvalidOperationException("The video session is not private.");
                using (var process = Process.GetProcessById((int)browser.BrowserProcessId))
                    if (!String.Equals(Path.GetFullPath(process.MainModule.FileName), executable, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Installed WebView2 runtime fallback is not allowed.");

                browser.Settings.AreHostObjectsAllowed = false;
                browser.Settings.AreDefaultContextMenusEnabled = false;
                browser.Settings.AreDefaultScriptDialogsEnabled = false;
                browser.Settings.AreDevToolsEnabled = false;
                browser.Settings.IsWebMessageEnabled = false;
                browser.Settings.AreBrowserAcceleratorKeysEnabled = false;
                browser.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs args)
                {
                    args.Cancel = !IsYouTubeVideoNavigationAllowed(args.Uri, documentUrl);
                    if (!args.Cancel) navigationId = args.NavigationId;
                };
                browser.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs args)
                {
                    if (ended || args.NavigationId != navigationId) return;
                    if (args.IsSuccess)
                    {
                        status.Visible = false;
                        ResizeBrowser();
                        created.IsVisible = true;
                        return;
                    }
                    created.IsVisible = false;
                    status.Visible = true;
                    status.Text = I18n.T(localPlayback == null ? "The YouTube video could not be loaded in this window."
                        : "The downloaded video could not be played.");
                };
                browser.ProcessFailed += delegate(object sender, CoreWebView2ProcessFailedEventArgs args)
                {
                    if (ended || !IsHandleCreated) return;
                    if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                        BeginInvoke(new Action(ShowBrowserFailure));
                };
                browser.ContainsFullScreenElementChanged += delegate
                { if (!ended) SetFullScreen(browser.ContainsFullScreenElement); };
                browser.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs args) { args.Handled = true; };
                browser.LaunchingExternalUriScheme += delegate(object sender, CoreWebView2LaunchingExternalUriSchemeEventArgs args) { args.Cancel = true; };
                browser.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs args) { args.Cancel = true; args.Handled = true; };
                browser.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs args)
                {
                    args.SavesInProfile = false;
                    args.State = CoreWebView2PermissionState.Deny;
                };

                if (localPlayback == null) ServePlayerDocument(browser, environment);
                else ServeDownloadedVideoDocument(browser, environment, documentUrl, localPlayback.Url);
                ResizeBrowser();
                browser.Navigate(documentUrl);
            }

            private void ServePlayerDocument(CoreWebView2 browser, CoreWebView2Environment environment)
            {
                // The browser sends a real origin referrer to the official iframe.
                // Always fulfill this host locally without an HTTP connection to it.
                string nonce = Guid.NewGuid().ToString("N");
                byte[] document = Encoding.UTF8.GetBytes(BuildYouTubeVideoDocument(videoId, nonce));
                string headers = "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n" +
                    "Referrer-Policy: strict-origin-when-cross-origin\r\nX-Content-Type-Options: nosniff\r\n" +
                    "Content-Security-Policy: default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; " +
                    "frame-src https://www.youtube.com; style-src 'nonce-" + nonce + "'; " +
                    "script-src 'nonce-" + nonce + "' https://www.youtube.com https://s.ytimg.com";
                browser.AddWebResourceRequestedFilter(YouTubeVideoOrigin + "/*", CoreWebView2WebResourceContext.All,
                    CoreWebView2WebResourceRequestSourceKinds.All);
                browser.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs args)
                {
                    bool requestedDocument = String.Equals(args.Request.Uri, documentUrl, StringComparison.Ordinal) &&
                        args.ResourceContext == CoreWebView2WebResourceContext.Document &&
                        String.Equals(args.Request.Method, "GET", StringComparison.Ordinal);
                    args.Response = requestedDocument
                        ? environment.CreateWebResourceResponse(new MemoryStream(document, false), 200, "OK", headers)
                        : environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Cache-Control: no-store");
                };
            }

            private void ShowBrowserFailure()
            {
                if (ended) return;
                SetFullScreen(false);
                CloseBrowser();
                status.Text = I18n.T("The bundled browser could not open this video.");
                status.Visible = true;
            }

            private void SetFullScreen(bool enabled)
            {
                if (enabled == fullScreen || ended) return;
                fullScreen = enabled;
                SuspendLayout();
                try
                {
                    if (enabled)
                    {
                        var screenBounds = Screen.FromControl(this).Bounds;
                        windowedState = WindowState;
                        windowedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                        windowedMinimumSize = MinimumSize;
                        WindowState = FormWindowState.Normal;
                        MinimumSize = Size.Empty;
                        FormBorderStyle = FormBorderStyle.None;
                        Bounds = screenBounds;
                    }
                    else
                    {
                        FormBorderStyle = FormBorderStyle.Sizable;
                        MinimumSize = windowedMinimumSize;
                        Bounds = windowedBounds;
                        WindowState = windowedState;
                    }
                }
                finally { ResumeLayout(true); }
            }

            private void ResizeBrowser()
            {
                if (controller != null) SetBrowserBounds(controller, browserHost.ClientRectangle);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void SetBrowserBounds(object browser, Rectangle bounds)
            {
                ((CoreWebView2Controller)browser).Bounds = bounds;
            }

            private void CloseBrowser()
            {
                if (controller == null) return;
                var disposed = controller;
                controller = null;
                try { CloseBrowserController(disposed); }
                catch (InvalidOperationException) { }
                catch (COMException) { }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void CloseBrowserController(object browser)
            {
                ((CoreWebView2Controller)browser).Close();
            }

            protected override void Dispose(bool disposing)
            {
                bool disposeVideo = disposing && !ended;
                if (disposeVideo)
                {
                    ended = true;
                    CloseBrowser();
                    if (localPlayback != null) localPlayback.Dispose();
                }
                try { base.Dispose(disposing); }
                finally { if (disposeVideo && videoIcon != null) videoIcon.Dispose(); }
            }
        }
    }
}

