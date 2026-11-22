// YRT-GPT. Lyrics and cover artwork share the in-window now-playing page.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private LyricsCoverBackdrop lyricsPage;
        private TableLayoutPanel lyricsPageBody;
        private Panel lyricsStage;
        private Label lyricsTitle, lyricsArtist, lyricsStatus;
        private LyricsCloseButton lyricsClose;
        private Button lyricsRetry, lyricsSeekCue;
        private LyricsTextView lyricsText;
        private CoverMotionPictureBox lyricsCover;
        private Bitmap lyricsCoverSource, lyricsCoverImage;
        private string lyricsCoverFallbackKey;
        private bool lyricsDisplayOpen, lyricsNarrow, lyricsBaseSettings;
        private Font lyricsTitleFont;
        private string lyricsDisplayKey, lyricsStatusKey = "Nothing playing";
        private TaskCompletionSource<bool> lyricsFirstPaint;
        private CancellationTokenSource lyricsDisplayRequest;
        private ExperimentalLyricsClient lyricsDisplayClient;
        private LyricsTimeline lyricsTimeline;
        private int highlightedLyric = -1;
        private int browsedLyric = -1;
        private Label lyricsHoverTime;
        private Point? lyricsHoverPoint;
        private readonly System.Windows.Forms.Timer lyricsBrowseTimer = new System.Windows.Forms.Timer { Interval = 3600 };
        private PlaybackSnapshot lastLyricPlayback;
        private long lastLyricPlaybackTick;
        private double? lyricSeekTarget;
        private long lyricSeekDeadline;
        private Color lyricsForeground, lyricsMuted, lyricsActive;
        private Color[] lyricsCoverTones;
        private static readonly Color LyricsSceneBlack = Color.FromArgb(14, 13, 15);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendLyricsScrollMessage(IntPtr window, uint message, IntPtr unused, ref Point point);

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        private static extern bool ReadLyricsAnimationSetting(uint action, uint parameter, out int enabled, uint flags);

        // Some native controls erase immediately when moved or first shown. Their normal
        // paint can arrive later, so erase to the scene color while lyrics are visible.
        internal static bool EraseLyricsScene(Control control, ref Message message)
        {
            if (message.Msg != 0x0014 || message.WParam == IntPtr.Zero) return false; // WM_ERASEBKGND
            var form = control.FindForm() as MainForm;
            if (form == null || !form.lyricsDisplayOpen) return false;
            Rectangle bounds = control.ClientRectangle;
            Color surface = SystemInformation.HighContrast ? SystemColors.Window : LyricsSceneBlack;
            IntPtr brush = CreateSolidBrush(ColorTranslator.ToWin32(surface));
            if (brush == IntPtr.Zero) return false;
            try
            {
                if (FillRect(message.WParam, ref bounds, brush) == 0) return false;
                message.Result = new IntPtr(1);
                return true;
            }
            finally { DeleteObject(brush); }
        }

        [DllImport("user32.dll")]
        private static extern int FillRect(IntPtr dc, ref Rectangle bounds, IntPtr brush);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(int colorRef);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        private sealed class LyricsCloseButton : Control
        {
            internal LyricsCloseButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
                TabStop = true;
                Cursor = Cursors.Hand;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            { e.Graphics.Clear(BackColor); }

            protected override void WndProc(ref Message message)
            { if (!EraseLyricsScene(this, ref message)) base.WndProc(ref message); }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = e.Graphics.DpiX / 96f;
                float x = ClientSize.Width / 2f, y = ClientSize.Height / 2f;
                using (var pen = new Pen(ForeColor, 2.2f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    e.Graphics.DrawLines(pen, new[] { new PointF(x - 6 * scale, y - 3 * scale),
                        new PointF(x, y + 3 * scale), new PointF(x + 6 * scale, y - 3 * scale) });
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), ForeColor, BackColor);
            }

            protected override bool IsInputKey(Keys keyData)
            { return keyData == Keys.Space || keyData == Keys.Enter || base.IsInputKey(keyData); }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (e.KeyCode != Keys.Space && e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

            protected override AccessibleObject CreateAccessibilityInstance()
            { return new LyricsCloseAccessibleObject(this); }

            private sealed class LyricsCloseAccessibleObject : ControlAccessibleObject
            {
                private readonly LyricsCloseButton button;

                internal LyricsCloseAccessibleObject(LyricsCloseButton owner) : base(owner) { button = owner; }
                public override string DefaultAction { get { return I18n.T("Return to library"); } }

                public override void DoDefaultAction()
                { if (button.Enabled && button.Visible) button.OnClick(EventArgs.Empty); }
            }
        }

        private sealed class LyricsTextView : RichTextBox
        {
            private const int GetScrollPosition = 0x04DD, SetScrollPosition = 0x04DE;
            private const int SetParagraphFormat = 0x0447;
            private const uint ParagraphSpaceAfter = 0x80;
            internal const int TimedTextStart = 1;
            private const double FollowDurationMs = 240;
            private readonly System.Windows.Forms.Timer follow = new System.Windows.Forms.Timer { Interval = 16 };
            private readonly Stopwatch motion = new Stopwatch();
            private int startingOffset, targetOffset;
            private int wheelRemainder;
            private int pressedCue = -1;
            private int centeredSpace = -1;
            private Point cuePressLocation;
            internal event EventHandler Browsed;
            internal event EventHandler ViewportScrolled;
            internal Func<Point, int> SeekableCueAt { get; set; }
            internal Action<int> SeekCue { get; set; }
            internal bool FadeEdges { get; set; }
            internal bool Following { get { return follow.Enabled; } }

            [StructLayout(LayoutKind.Sequential)]
            private struct ParagraphFormat
            {
                internal uint Size, Mask;
                internal ushort Numbering, Effects;
                internal int StartIndent, RightIndent, Offset;
                internal ushort Alignment;
                internal short TabCount;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] internal int[] Tabs;
                internal int SpaceBefore, SpaceAfter, LineSpacing;
                internal short Style;
                internal byte LineSpacingRule, OutlineLevel;
                internal ushort ShadingWeight, ShadingStyle, NumberingStart, NumberingStyle, NumberingTab,
                    BorderSpace, BorderWidth, Borders;
            }

            [DllImport("user32.dll", EntryPoint = "SendMessageW")]
            private static extern IntPtr ApplyParagraphFormat(IntPtr window, int message, IntPtr unused, ref ParagraphFormat format);
            [DllImport("user32.dll")] private static extern bool DestroyCaret();

            internal LyricsTextView()
            {
                Cursor = Cursors.Default;
                follow.Tick += delegate { AdvanceFollow(); };
            }

            internal int ScrollOffset
            {
                get
                {
                    Point point = Point.Empty;
                    SendLyricsScrollMessage(Handle, GetScrollPosition, IntPtr.Zero, ref point);
                    return point.Y;
                }
                set
                {
                    Point point = new Point(0, Math.Max(0, value));
                    SendLyricsScrollMessage(Handle, SetScrollPosition, IntPtr.Zero, ref point);
                    if (FadeEdges) Invalidate();
                    EventHandler handler = ViewportScrolled;
                    if (handler != null) handler(this, EventArgs.Empty);
                }
            }

            internal void FollowCue(int offset, bool animate)
            {
                StopFollowing();
                int from = ScrollOffset;
                if (from == offset) return;
                if (!animate) { ScrollOffset = offset; return; }
                startingOffset = from;
                targetOffset = offset;
                motion.Restart();
                follow.Start();
            }

            internal void SetCenteredReadingSpace(bool timed, bool newText)
            {
                // A single display-only empty paragraph gives the first real line a
                // native text position near the viewport center, including for hit testing.
                int pixels = Math.Max(0, (ClientSize.Height - Font.Height) / 2 - Font.Height - 1);
                int twips = (int)Math.Round(pixels * 1440d / DeviceDpi);
                if (!newText && (!timed || twips == centeredSpace)) return;
                int start = SelectionStart, length = SelectionLength;
                int scroll = ScrollOffset;
                if (newText)
                {
                    SelectAll();
                    SetSpaceAfterParagraph(0);
                }
                centeredSpace = timed ? twips : -1;
                if (timed)
                {
                    Select(0, 0);
                    SetSpaceAfterParagraph(centeredSpace);
                }
                Select(start, length);
                if (ScrollOffset != scroll) ScrollOffset = scroll;
            }

            private void SetSpaceAfterParagraph(int twips)
            {
                var format = new ParagraphFormat
                {
                    Size = (uint)Marshal.SizeOf(typeof(ParagraphFormat)),
                    Mask = ParagraphSpaceAfter,
                    Tabs = new int[32],
                    SpaceAfter = twips
                };
                ApplyParagraphFormat(Handle, SetParagraphFormat, IntPtr.Zero, ref format);
            }

            internal void StopFollowing()
            {
                follow.Stop();
                motion.Reset();
            }

            private void AdvanceFollow()
            {
                double elapsed = Math.Min(1, motion.Elapsed.TotalMilliseconds / FollowDurationMs);
                double ease = elapsed * elapsed * (3 - 2 * elapsed);
                ScrollOffset = startingOffset + (int)Math.Round((targetOffset - startingOffset) * ease);
                if (elapsed >= 1) StopFollowing();
            }

            protected override void WndProc(ref Message message)
            {
                if (EraseLyricsScene(this, ref message)) return;
                if (HandleCuePointer(ref message)) return;
                const int MouseWheel = 0x020A;
                if (message.Msg != MouseWheel || (message.WParam.ToInt64() & 0x000C) != 0)
                {
                    const int Paint = 0x000F, Print = 0x0317, PrintClient = 0x0318;
                    bool paints = message.Msg == Paint || message.Msg == Print || message.Msg == PrintClient;
                    if (paints && Focused) DestroyCaret();
                    base.WndProc(ref message);
                    if (!paints && MayShowCaret(message.Msg) && Focused) DestroyCaret();
                    if (FadeEdges && message.Msg == Paint)
                        using (Graphics graphics = CreateGraphics()) PaintEdgeFades(graphics);
                    if (FadeEdges && message.Msg == PrintClient && message.WParam != IntPtr.Zero)
                        using (Graphics graphics = Graphics.FromHdc(message.WParam)) PaintEdgeFades(graphics);
                    return;
                }

                wheelRemainder += unchecked((short)(message.WParam.ToInt64() >> 16));
                int notches = wheelRemainder / 120;
                wheelRemainder %= 120;
                int lines = SystemInformation.MouseWheelScrollLines;
                if (notches != 0 && lines != 0)
                {
                    StopFollowing();
                    int step = lines < 0 ? ClientSize.Height : Font.Height * lines;
                    ScrollOffset -= notches * step;
                    EventHandler handler = Browsed;
                    if (handler != null) handler(this, EventArgs.Empty);
                }
                message.Result = IntPtr.Zero;
            }

            // RichEdit can recreate its OS insertion caret when it receives focus or
            // shifts the selection. Keep the selection itself usable in this read-only view.
            private static bool MayShowCaret(int message)
            {
                const int SizeChanged = 0x0005, SetFocus = 0x0007, SetSelection = 0x00B1, ExtendedSelection = 0x0437;
                const int KeyDown = 0x0100, LeftDown = 0x0201, LeftUp = 0x0202;
                return message == SizeChanged || message == SetFocus || message == SetSelection ||
                    message == ExtendedSelection || message == KeyDown || message == LeftDown || message == LeftUp;
            }

            private bool HandleCuePointer(ref Message message)
            {
                const int SetCursor = 0x0020, ClientArea = 1, CaptureChanged = 0x0215;
                const int LeftDown = 0x0201, LeftUp = 0x0202, SelectionModifiers = 0x000C;
                if (message.Msg == SetCursor && (message.LParam.ToInt64() & 0xffff) == ClientArea)
                {
                    Cursor.Current = Cursor;
                    message.Result = (IntPtr)1;
                    return true;
                }
                if (message.Msg == CaptureChanged) pressedCue = -1;
                if (SeekableCueAt == null) return false;
                if (message.Msg == LeftDown && (message.WParam.ToInt64() & SelectionModifiers) == 0)
                {
                    Point point = CuePointerPosition(message.LParam);
                    pressedCue = SeekableCueAt(point);
                    if (pressedCue < 0) return false;
                    cuePressLocation = point;
                    // Focusing RichEdit here would scroll its insertion caret into view.
                    Capture = true;
                }
                else if (message.Msg == LeftUp && pressedCue >= 0)
                {
                    int cue = pressedCue;
                    pressedCue = -1;
                    if (Capture) Capture = false;
                    Point point = CuePointerPosition(message.LParam);
                    Size drag = SystemInformation.DragSize;
                    if (Math.Abs(point.X - cuePressLocation.X) <= drag.Width / 2 &&
                        Math.Abs(point.Y - cuePressLocation.Y) <= drag.Height / 2 &&
                        SeekableCueAt(point) == cue && SeekCue != null) SeekCue(cue);
                }
                else return false;
                message.Result = IntPtr.Zero;
                return true;
            }

            private static Point CuePointerPosition(IntPtr packed)
            {
                long position = packed.ToInt64();
                return new Point(unchecked((short)position), unchecked((short)(position >> 16)));
            }

            protected override void OnTextChanged(EventArgs e)
            {
                if (pressedCue >= 0)
                {
                    pressedCue = -1;
                    if (Capture) Capture = false;
                }
                base.OnTextChanged(e);
            }

            private void PaintEdgeFades(Graphics graphics)
            {
                int depth = Math.Min(Font.Height * 3, ClientSize.Height / 5);
                if (depth < 2 || ClientSize.Width < 1) return;
                Color clear = Color.FromArgb(0, BackColor);
                // The leading fade suggests earlier content above the viewport. At the
                // document start it would only erase the first, fully visible lyric.
                int offset = ScrollOffset;
                if (offset > 0)
                {
                    Rectangle top = new Rectangle(0, 0, ClientSize.Width, depth);
                    Color leading = Color.FromArgb(255 * Math.Min(depth, offset) / depth, BackColor);
                    using (var topFade = new LinearGradientBrush(top, leading, clear, LinearGradientMode.Vertical))
                        graphics.FillRectangle(topFade, top);
                }
                Rectangle bottom = new Rectangle(0, ClientSize.Height - depth, ClientSize.Width, depth);
                using (var bottomFade = new LinearGradientBrush(bottom, clear, BackColor, LinearGradientMode.Vertical))
                    graphics.FillRectangle(bottomFade, bottom);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) follow.Dispose();
                base.Dispose(disposing);
            }
        }

        private void BuildLyricsDisplay(Panel workspaceContent)
        {
            lyricsPage = new LyricsCoverBackdrop { Name = "LyricsDisplayPage", Dock = DockStyle.Fill,
                BackColor = LyricsSceneBlack, Visible = false };
            lyricsPageBody = new LyricsDisplayTable("LyricsPageBody", 2, 1);
            lyricsPageBody.BackColor = Color.Transparent;
            lyricsPageBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
            lyricsPageBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
            lyricsPageBody.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lyricsPageBody.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            var coverHost = new LyricsDisplayPanel { Name = "LyricsArtworkHost", Dock = DockStyle.Fill };
            lyricsCover = new CoverMotionPictureBox { Name = "LyricsDisplayCover", SizeMode = PictureBoxSizeMode.Zoom, TabStop = false };
            coverHost.Controls.Add(lyricsCover);
            coverHost.SizeChanged += delegate { PositionLyricsCover(coverHost); UpdateLyricsArtworkGlow(); };
            lyricsPageBody.Controls.Add(coverHost, 0, 0);

            var song = new LyricsDisplayTable("LyricsSong", 1, 3);
            song.BackColor = Color.Transparent;
            song.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            song.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            song.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            song.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lyricsTitle = new LyricsDisplayLabel { Name = "LyricsDisplayTitle", Dock = DockStyle.Fill, AutoSize = true,
                AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
            lyricsArtist = new LyricsDisplayLabel { Name = "LyricsDisplayArtist", Dock = DockStyle.Fill, AutoSize = true,
                AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
            song.Controls.Add(lyricsTitle, 0, 0);
            song.Controls.Add(lyricsArtist, 0, 1);

            lyricsStage = new LyricsDisplayPanel { Dock = DockStyle.Fill, Name = "LyricsDisplayStage" };
            lyricsText = new LyricsTextView { Name = "LyricsDisplayText", Anchor = AnchorStyles.Top | AnchorStyles.Bottom |
                AnchorStyles.Left | AnchorStyles.Right, ReadOnly = true,
                BorderStyle = BorderStyle.None, DetectUrls = false, ScrollBars = RichTextBoxScrollBars.None,
                WordWrap = true, Visible = false };
            lyricsText.SeekableCueAt = point =>
            {
                int top;
                int cue = LyricCueAtPoint(point, out top);
                return CanSeekDisplayedLyric(cue) ? cue : -1;
            };
            lyricsText.SeekCue = SeekDisplayedLyric;
            lyricsText.Browsed += delegate { BrowseLyricsAtCenter(); };
            lyricsText.MouseMove += delegate(object sender, MouseEventArgs args)
            {
                if (lyricsHoverPoint == args.Location) return;
                lyricsHoverPoint = args.Location;
                RefreshLyricsHoverTime();
            };
            lyricsText.MouseLeave += delegate { ClearLyricsHover(); };
            lyricsText.TextChanged += delegate { ClearLyricsHover(); };
            lyricsText.VisibleChanged += delegate { if (!lyricsText.Visible) ClearLyricsHover(); };
            lyricsText.ViewportScrolled += delegate { if (lyricsHoverPoint.HasValue) RefreshLyricsHoverTime(); };
            EventHandler centerReadingArea = delegate
            {
                if (!lyricsText.Visible || lyricsTimeline == null || !lyricsTimeline.HasTiming) return;
                lyricsText.SetCenteredReadingSpace(true, false);
                if (browsedLyric >= 0) BrowseLyricsAtCenter();
                else MoveToHighlightedLyric(false);
            };
            lyricsText.SizeChanged += centerReadingArea;
            lyricsText.FontChanged += centerReadingArea;
            lyricsText.DpiChangedAfterParent += centerReadingArea;
            lyricsBrowseTimer.Tick += delegate { EndLyricsBrowsing(true); };
            lyricsSeekCue = ProductButton("Seek to lyric", "SeekToLyricsCue");
            lyricsSeekCue.Visible = false;
            lyricsSeekCue.Click += delegate { SeekToBrowsedLyric(); };
            lyricsHoverTime = new LyricsDisplayLabel { Name = "HoveredLyricTimestamp", UseMnemonic = false,
                BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleRight, Visible = false };
            var message = new LyricsDisplayTable("LyricsDisplayMessage", 1, 2);
            message.BackColor = Color.Transparent;
            message.Dock = DockStyle.Fill;
            message.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            message.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            message.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lyricsStatus = new LyricsDisplayLabel { Name = "LyricsDisplayStatus", Dock = DockStyle.Fill, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleCenter };
            lyricsRetry = ProductButton("Retry lyrics", "RetryDisplayedLyrics");
            lyricsRetry.Anchor = AnchorStyles.None;
            lyricsRetry.Click += delegate { BeginLyricsDisplayRequest(currentTrack); };
            message.Controls.Add(lyricsStatus, 0, 0);
            message.Controls.Add(lyricsRetry, 0, 1);
            lyricsStage.Controls.Add(message);
            lyricsStage.Controls.Add(lyricsText);
            lyricsStage.Controls.Add(lyricsSeekCue);
            lyricsStage.Controls.Add(lyricsHoverTime);
            lyricsStage.SizeChanged += delegate { LayoutLyricsText(); UpdateLyricsArtworkGlow(); };
            song.Controls.Add(lyricsStage, 0, 2);
            lyricsPageBody.Controls.Add(song, 1, 0);

            lyricsClose = new LyricsCloseButton { Name = "CloseLyricsDisplay", Dock = DockStyle.Right,
                BackColor = LyricsSceneBlack, AccessibleRole = AccessibleRole.PushButton };
            lyricsClose.Click += delegate { ReturnFromLyricsDisplay(); if (lyricsDisplayButton != null) lyricsDisplayButton.Focus(); };
            var header = new LyricsDisplayPanel { Dock = DockStyle.Top, Name = "LyricsDisplayHeader", BackColor = LyricsSceneBlack };
            header.Controls.Add(lyricsClose);
            lyricsPage.Controls.Add(lyricsPageBody);
            lyricsPage.Controls.Add(header);
            lyricsPage.SizeChanged += delegate { LayoutLyricsDisplay(); };
            lyricsPage.DpiChangedAfterParent += delegate { RefreshLyricsDisplayAppearance(); };
            workspaceContent.Controls.Add(lyricsPage);
        }

        private PlayerIconButton CreateLyricsDisplayButton()
        {
            lyricsDisplayButton = new PlayerIconButton { Name = "OpenLyricsDisplay", Glyph = PlayerGlyph.Lyrics,
                Anchor = AnchorStyles.None };
            lyricsDisplayButton.Click += delegate { ToggleLyricsDisplay(); };
            RefreshLyricsDisplayAppearance();
            return lyricsDisplayButton;
        }

        private void ToggleLyricsDisplay()
        {
            if (lyricsDisplayOpen) { ReturnFromLyricsDisplay(); return; }
            if (closing || lyricsPage == null || lyricsPage.IsDisposed) return;
            bool movingCover = BeginLyricsCoverMotion(playerCover, true);
            lyricsBaseSettings = SettingsPageVisible;
            lyricsDisplayOpen = true;
            lastLyricPlayback = null;
            lyricsFirstPaint = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lyricsPage.Paint += OnLyricsFirstPaint;
            Control content = lyricsPage.Parent;
            content.SuspendLayout();
            try
            {
                if (lyricsBaseSettings) settingsPage.Visible = false;
                if (homeView != null) homeView.Visible = false;
                layout.Visible = false;
                BeginLyricsDisplayRequest(currentTrack);
                if (movingCover && lyricsCoverTones == null && playerCover.Image is Bitmap &&
                    nowPlayingArtworkImageKey != null && (nowPlayingArtworkImageKey.StartsWith("artwork:", StringComparison.Ordinal) ||
                    nowPlayingArtworkImageKey.StartsWith("generated:", StringComparison.Ordinal)))
                    lyricsCoverTones = SampleLyricsCover((Bitmap)playerCover.Image);
                RefreshLyricsDisplayAppearance();
                UpdateLyricsWorkspaceLayout();
                if (movingCover) PaintLyricsMotionSurface(playerHost);
                lyricsPage.Visible = true;
                lyricsPage.BringToFront();
                if (playbackQueuePanel != null && playbackQueuePanel.Visible) playbackQueuePanel.BringToFront();
            }
            finally { content.ResumeLayout(true); }
            lyricsClose.Focus();
            if (movingCover) AimLyricsCoverMotion(lyricsCover);
        }

        private void HideLyricsDisplay()
        {
            StopLyricsCoverMotion();
            RestoreLyricsDisplayWorkspace();
        }

        private void ReturnFromLyricsDisplay()
        {
            bool movingCover = BeginLyricsCoverMotion(lyricsCover, false);
            RestoreLyricsDisplayWorkspace();
            if (movingCover) AimLyricsCoverMotion(playerCover);
        }

        private void RestoreLyricsDisplayWorkspace()
        {
            if (!lyricsDisplayOpen) return;
            lyricsDisplayOpen = false;
            CancelLyricsDisplayRequest();
            CompleteLyricsFirstPaint();
            EndLyricsBrowsing(false);
            lyricsText.StopFollowing();
            Control content = lyricsPage.Parent;
            content.SuspendLayout();
            try
            {
                lyricsPage.Visible = false;
                bool restoreHome = !lyricsBaseSettings && libraryPage == "Home";
                layout.Visible = !lyricsBaseSettings && !restoreHome;
                if (restoreHome && homeView != null)
                {
                    homeView.Visible = true;
                    homeView.BringToFront();
                    if (playbackQueuePanel != null && playbackQueuePanel.Visible) playbackQueuePanel.BringToFront();
                }
                if (lyricsBaseSettings)
                {
                    settingsPage.Visible = true;
                    settingsPage.BringToFront();
                }
                lyricsBaseSettings = false;
                UpdateLyricsWorkspaceLayout();
            }
            finally { content.ResumeLayout(true); }
            RefreshLyricsDisplayAppearance();
        }

        private void OnLyricsFirstPaint(object sender, PaintEventArgs e)
        {
            CompleteLyricsFirstPaint();
            // Let the native page paint complete before updating its cover and formatted lyrics.
            BeginInvoke((MethodInvoker)async delegate
            {
                await WaitForLyricsCoverMotion();
                if (!lyricsDisplayOpen || lyricsFirstPaint != null || closing) return;
                RefreshLyricsDisplayCover(currentTrack);
                if (playback != null && lastLyricPlayback == null)
                    HighlightLyricsAt(playback.PositionSeconds, false, true);
            });
        }

        private void CompleteLyricsFirstPaint()
        {
            TaskCompletionSource<bool> paint = lyricsFirstPaint;
            if (paint == null) return;
            lyricsFirstPaint = null;
            lyricsPage.Paint -= OnLyricsFirstPaint;
            paint.TrySetResult(true);
        }

        private void LayoutLyricsDisplay()
        {
            if (lyricsPageBody == null || lyricsClose == null) return;
            bool narrow = lyricsPage.ClientSize.Width < DesignPixels(640);
            if (lyricsNarrow != narrow)
            {
                lyricsNarrow = narrow;
                Control song = lyricsPageBody.Controls["LyricsSong"];
                lyricsPageBody.SuspendLayout();
                if (narrow)
                {
                    lyricsPageBody.SetCellPosition(song, new TableLayoutPanelCellPosition(0, 1));
                    lyricsPageBody.ColumnStyles[0].Width = 100;
                    lyricsPageBody.ColumnStyles[1].Width = 0;
                    lyricsPageBody.RowStyles[0].SizeType = SizeType.Absolute;
                    lyricsPageBody.RowStyles[1].SizeType = SizeType.Percent;
                    lyricsPageBody.RowStyles[1].Height = 100;
                }
                else
                {
                    lyricsPageBody.SetCellPosition(song, new TableLayoutPanelCellPosition(1, 0));
                    lyricsPageBody.ColumnStyles[0].Width = 47;
                    lyricsPageBody.ColumnStyles[1].Width = 53;
                    lyricsPageBody.RowStyles[0].SizeType = SizeType.Percent;
                    lyricsPageBody.RowStyles[0].Height = 100;
                    lyricsPageBody.RowStyles[1].SizeType = SizeType.Absolute;
                    lyricsPageBody.RowStyles[1].Height = 0;
                }
                lyricsPageBody.ResumeLayout(true);
            }
            if (narrow) lyricsPageBody.RowStyles[0].Height = Math.Min(DesignPixels(128), Math.Max(0, lyricsPageBody.Height / 4));
            LayoutLyricsText();
            UpdateLyricsArtworkGlow();
        }

        private void UpdateLyricsArtworkGlow()
        {
            if (!lyricsDisplayOpen || !lyricsCover.IsHandleCreated || !lyricsPage.IsHandleCreated) return;
            Point artwork = lyricsPage.PointToClient(lyricsCover.PointToScreen(Point.Empty));
            Control song = lyricsTitle.Parent;
            Point readable = lyricsPage.PointToClient(song.PointToScreen(Point.Empty));
            lyricsPage.SetArtworkGlow(new Rectangle(artwork, lyricsCover.Size), readable, lyricsNarrow);
        }

        private void LayoutLyricsText()
        {
            if (lyricsText == null || lyricsStage == null) return;
            int gutter = Math.Min(DesignPixels(112), lyricsStage.ClientSize.Width / 4);
            int right = DesignPixels(12);
            lyricsText.SetBounds(gutter, 0, Math.Max(0, lyricsStage.ClientSize.Width - gutter - right), lyricsStage.ClientSize.Height);
            lyricsTitle.Padding = lyricsArtist.Padding = new Padding(gutter + DesignPixels(2), 0, right, 0);
        }

        private void PositionLyricsCover(Control host)
        {
            int ideal = lyricsNarrow ? DesignPixels(128) : (int)Math.Round(lyricsPage.ClientSize.Width * .272);
            int edge = Math.Max(0, Math.Min(Math.Min(host.Width, host.Height) - DesignPixels(14), ideal));
            int left = lyricsNarrow ? (host.Width - edge) / 2 : Math.Max(0, Math.Min(host.Width - edge,
                (int)Math.Round(lyricsPage.ClientSize.Width * .197) - lyricsPageBody.Left - host.Left));
            lyricsCover.SetBounds(left, (host.Height - edge) / 2, edge, edge);
        }

        private void RefreshLyricsDisplayAppearance(bool updateText = true)
        {
            if (lyricsDisplayButton != null)
            {
                SetPlayerButtonName(lyricsDisplayButton, I18n.T(lyricsDisplayOpen ? "Hide lyrics" : "Show lyrics"));
                lyricsDisplayButton.Highlighted = lyricsDisplayOpen;
                lyricsDisplayButton.UsePalette(palette);
            }
            if (lyricsPage == null || lyricsPage.IsDisposed || !lyricsDisplayOpen) return;
            if (lyricsDisplayKey == null) lyricsTitle.Text = I18n.T("Lyrics");
            Font prior = lyricsTitleFont;
            if (prior == null || prior.SizeInPoints != readingPoints + 2)
            {
                lyricsTitleFont = new Font(Font.FontFamily, readingPoints + 2, FontStyle.Bold, GraphicsUnit.Point);
                lyricsTitle.Font = lyricsTitleFont;
                if (prior != null) prior.Dispose();
            }
            lyricsPage.Padding = new Padding(DesignPixels(18));
            lyricsPageBody.Padding = new Padding(DesignPixels(12), 0, DesignPixels(14), DesignPixels(12));
            lyricsClose.Parent.Height = Math.Max(DesignPixels(35), Font.Height + DesignPixels(14));
            lyricsClose.AccessibleName = I18n.T("Return to library");
            tips.SetToolTip(lyricsClose, lyricsClose.AccessibleName);
            lyricsClose.Width = DesignPixels(42);
            lyricsRetry.Text = I18n.T("Retry lyrics");
            lyricsText.AccessibleName = I18n.T("Lyrics");
            lyricsStatus.Text = I18n.T(lyricsStatusKey);
            bool highContrast = SystemInformation.HighContrast;
            Color text = highContrast ? SystemColors.WindowText : Color.FromArgb(242, 246, 246);
            Color muted = highContrast ? text : Color.FromArgb(177, 192, 194);
            Color active = LyricsPlaybackAccent;
            Color baseColor = highContrast ? SystemColors.Window : Color.FromArgb(29, 36, 39);
            Color endColor = highContrast ? SystemColors.Window : LyricsSceneBlack;
            lyricsPage.BackColor = endColor;
            lyricsPage.ApplyBackdrop(endColor, highContrast ? null : lyricsCoverTones);
            lyricsPageBody.BackColor = Color.Transparent;
            // The glow fades out before the lyrics column starts. Paint that column directly
            // so each label and text surface doesn't request a second copy of the backdrop.
            lyricsTitle.Parent.BackColor = lyricsStage.BackColor = lyricsStatus.Parent.BackColor = endColor;
            lyricsClose.Parent.BackColor = lyricsClose.BackColor = endColor;
            lyricsTitle.BackColor = lyricsArtist.BackColor = Color.Transparent;
            lyricsCover.Parent.BackColor = Color.Transparent;
            lyricsCover.BackColor = baseColor;
            lyricsTitle.ForeColor = text;
            lyricsArtist.ForeColor = lyricsStatus.ForeColor = muted;
            lyricsStatus.BackColor = Color.Transparent;
            lyricsText.BackColor = endColor;
            lyricsHoverTime.ForeColor = text;
            lyricsText.FadeEdges = !highContrast;
            lyricsClose.ForeColor = active;
            ApplyLyricsActionColors(lyricsRetry, text, endColor);
            ApplyLyricsActionColors(lyricsSeekCue, active, endColor);
            if (lyricsTimeline != null && !lyricsTimeline.HasTiming) muted = text;
            if (ThemePalette.ContrastRatio(active, endColor) < 4.5) active = text;
            bool resetByTheme = lyricsText.ForeColor != muted;
            if (resetByTheme) lyricsText.ForeColor = muted;
            if (resetByTheme || lyricsForeground != text || lyricsMuted != muted || lyricsActive != active)
            {
                lyricsForeground = text;
                lyricsMuted = muted;
                lyricsActive = active;
                if (updateText) RenderLyricsText();
            }
            LayoutLyricsDisplay();
        }

        private void ApplyLyricsActionColors(Button button, Color ink, Color surface)
        {
            button.ForeColor = ink;
            button.BackColor = surface;
            button.FlatAppearance.BorderColor = BlendLyricsColor(surface, ink, 0.45);
            button.FlatAppearance.MouseOverBackColor = BlendLyricsColor(surface, ink, 0.13);
            button.FlatAppearance.MouseDownBackColor = BlendLyricsColor(surface, ink, 0.21);
        }

        private static Color BlendLyricsColor(Color first, Color second, double amount)
        {
            return Color.FromArgb((int)(first.R * (1 - amount) + second.R * amount),
                (int)(first.G * (1 - amount) + second.G * amount), (int)(first.B * (1 - amount) + second.B * amount));
        }

        private static Color[] SampleLyricsCover(Bitmap cover)
        {
            const int half = 6;
            var tones = new Color[5];
            using (var sample = new Bitmap(half * 2, half * 2))
            {
                using (var graphics = Graphics.FromImage(sample))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    graphics.DrawImage(cover, new Rectangle(0, 0, sample.Width, sample.Height));
                }
                long warmRed = 0, warmGreen = 0, warmBlue = 0, warmTotal = 0;
                for (int index = 0; index < 4; index++)
                {
                    int left = (index % 2) * half, top = (index / 2) * half;
                    long red = 0, green = 0, blue = 0, total = 0;
                    for (int y = top; y < top + half; y++)
                        for (int x = left; x < left + half; x++)
                        {
                            Color pixel = sample.GetPixel(x, y);
                            int light = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                            int dark = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                            int weight = pixel.A * (24 + light + 2 * (light - dark));
                            red += pixel.R * weight;
                            green += pixel.G * weight;
                            blue += pixel.B * weight;
                            total += weight;
                            long warm = pixel.A * Math.Max(0, pixel.R - pixel.B - 22) * Math.Max(0, light - 72);
                            warmRed += pixel.R * warm;
                            warmGreen += pixel.G * warm;
                            warmBlue += pixel.B * warm;
                            warmTotal += warm;
                        }
                    tones[index] = total == 0 ? LyricsSceneBlack :
                        Color.FromArgb((int)(red / total), (int)(green / total), (int)(blue / total));
                }
                if (warmTotal > 0)
                    tones[4] = Color.FromArgb((int)(warmRed / warmTotal), (int)(warmGreen / warmTotal), (int)(warmBlue / warmTotal));
            }
            return tones;
        }

        private void RefreshLyricsDisplayCover(MusicItem track)
        {
            if (!lyricsDisplayOpen || lyricsFirstPaint != null || lyricsCoverMotion != null || track == null) return;
            Bitmap art = FindActiveTrackArtwork(track);
            string generated = art == null ? GeneratedTrackCoverKey(track) : null;
            if (ReferenceEquals(lyricsCoverSource, art) && lyricsCoverFallbackKey == generated && lyricsCoverImage != null) return;
            DisposeLyricsCoverImage();
            lyricsCoverSource = art;
            lyricsCoverFallbackKey = generated;
            if (art != null) lyricsCoverImage = new Bitmap(art);
            else if (generated != null) lyricsCoverImage = CreateGeneratedTrackCover(track);
            else
            {
                int edge = DesignPixels(220);
                lyricsCoverImage = new Bitmap(edge, edge);
                using (Graphics graphics = Graphics.FromImage(lyricsCoverImage))
                    PaintArtworkPlaceholder(graphics, new Rectangle(0, 0, edge, edge));
            }
            lyricsCoverTones = art != null || generated != null ? SampleLyricsCover(lyricsCoverImage) : null;
            lyricsCover.Image = lyricsCoverImage;
            bool highContrast = SystemInformation.HighContrast;
            lyricsPage.ApplyBackdrop(highContrast ? SystemColors.Window : LyricsSceneBlack,
                highContrast ? null : lyricsCoverTones);
        }

        private void DisposeLyricsCoverImage()
        {
            lyricsCoverSource = null;
            lyricsCoverFallbackKey = null;
            lyricsCoverTones = null;
            if (lyricsCover != null && !lyricsCover.IsDisposed) lyricsCover.Image = null;
            if (lyricsCoverImage != null) lyricsCoverImage.Dispose();
            lyricsCoverImage = null;
        }

        private static string LyricsDisplayTrackKey(MusicItem item)
        {
            return item == null ? null : (ExperimentalLyricsCache.Identity(item) ?? ItemKey(item)) + "\n" + item.FilePath;
        }

        private void RefreshLyricsDisplayPlayback(PlaybackSnapshot snapshot)
        {
            if (!lyricsDisplayOpen || snapshot == null || closing) return;
            if (!String.Equals(lyricsDisplayKey, LyricsDisplayTrackKey(currentTrack), StringComparison.Ordinal))
            {
                BeginLyricsDisplayRequest(currentTrack);
                return;
            }
            RefreshLyricsDisplayCover(currentTrack);
            long now = Stopwatch.GetTimestamp();
            double elapsed = (now - lastLyricPlaybackTick) / (double)Stopwatch.Frequency;
            PlaybackSnapshot previous = lastLyricPlayback;
            double delta = previous == null ? 0 : snapshot.PositionSeconds - previous.PositionSeconds;
            bool continuous = previous != null && snapshot.Generation == previous.Generation &&
                snapshot.LoopIteration == previous.LoopIteration && previous.State == "Playing" && snapshot.State == "Playing" &&
                delta >= 0 && delta <= Math.Max(0.65, elapsed + 0.45);
            bool explicitSeek = lyricSeekTarget.HasValue && now <= lyricSeekDeadline;
            if (explicitSeek && (previous == null || snapshot.Generation != previous.Generation ||
                Math.Abs(snapshot.PositionSeconds - lyricSeekTarget.Value) <= 0.3)) lyricSeekTarget = null;
            if (!explicitSeek) lyricSeekTarget = null;
            lastLyricPlayback = snapshot;
            lastLyricPlaybackTick = now;
            if (explicitSeek || delta < -0.05 || !continuous && delta > 0.65) EndLyricsBrowsing(false);
            HighlightLyricsAt(snapshot.PositionSeconds, continuous && !explicitSeek,
                explicitSeek || !continuous && lyricsText.Following);
            if (lyricsHoverPoint.HasValue && (previous == null || previous.CanSeek != snapshot.CanSeek))
                RefreshLyricsHoverTime();
        }

        private void PrepareLyricsSeek(double position)
        {
            if (!lyricsDisplayOpen) return;
            lyricSeekTarget = position;
            lyricSeekDeadline = Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency;
            EndLyricsBrowsing(false);
            lyricsText.StopFollowing();
        }

        private async void BeginLyricsDisplayRequest(MusicItem track)
        {
            if (!lyricsDisplayOpen || closing) return;
            CancelLyricsDisplayRequest();
            string key = LyricsDisplayTrackKey(track);
            bool sameTrack = String.Equals(lyricsDisplayKey, key, StringComparison.Ordinal);
            bool showReadyLyrics = lyricsFirstPaint != null && sameTrack && lyricsTimeline != null;
            if (!showReadyLyrics)
            {
                if (!sameTrack)
                {
                    DisposeLyricsCoverImage();
                    lyricsPage.ApplyBackdrop(SystemInformation.HighContrast ? SystemColors.Window : LyricsSceneBlack, null);
                }
                lyricsDisplayKey = key;
                lyricsTimeline = null;
                highlightedLyric = -1;
                lastLyricPlayback = null;
                lyricSeekTarget = null;
            }
            lyricsTitle.Text = track == null ? I18n.T("Lyrics") : track.Title;
            lyricsArtist.Text = track == null ? "" : track.Artist;
            if (!showReadyLyrics) SetLyricsDisplayStatus(track == null ? "Nothing playing" : "Loading lyrics…", false);
            if (track == null) return;
            var request = new CancellationTokenSource();
            lyricsDisplayRequest = request;
            string root = audioCacheRoot ?? Path.Combine(dataDir, "LyricsCache");
            try
            {
                TaskCompletionSource<bool> firstPaint = lyricsFirstPaint;
                LyricsTimeline resolved = await ResolveDisplayedLyricsAsync(track, root, request.Token);
                if (!IsCurrentLyricsDisplayRequest(request)) return;
                if (firstPaint != null)
                {
                    if (Visible && WindowState != FormWindowState.Minimized && Opacity > 0) await firstPaint.Task;
                    else await Task.WhenAny(firstPaint.Task, Task.Delay(100, request.Token));
                    if (!IsCurrentLyricsDisplayRequest(request)) return;
                    if (ReferenceEquals(firstPaint, lyricsFirstPaint)) CompleteLyricsFirstPaint();
                }
                await WaitForLyricsCoverMotion();
                if (!IsCurrentLyricsDisplayRequest(request)) return;
                RefreshLyricsDisplayCover(track);
                if (resolved == null) { SetLyricsDisplayStatus("Lyrics not found", true); return; }
                resolved = resolved.WithCompactCueSpacing();
                if (showReadyLyrics && resolved.HasSameContent(lyricsTimeline)) return;
                lyricsTimeline = resolved;
                lyricsText.Visible = true;
                lyricsText.BringToFront();
                lyricsStatus.Parent.Visible = false;
                RefreshLyricsDisplayAppearance(false);
                RenderLyricsText();
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (IsCurrentLyricsDisplayRequest(request)) SetLyricsDisplayStatus("Lyrics source is unavailable.", true);
            }
            finally
            {
                if (ReferenceEquals(lyricsDisplayRequest, request)) lyricsDisplayRequest = null;
                request.Dispose();
            }
        }

        private bool IsCurrentLyricsDisplayRequest(CancellationTokenSource request)
        {
            return !request.IsCancellationRequested && lyricsDisplayOpen && !closing && !IsDisposed &&
                ReferenceEquals(lyricsDisplayRequest, request);
        }

        private async Task<LyricsTimeline> ResolveDisplayedLyricsAsync(MusicItem track, string root, CancellationToken token)
        {
            string identity = ExperimentalLyricsCache.Identity(track);
            LyricsTimeline existing = await Task.Run(delegate
            {
                token.ThrowIfCancellationRequested();
                return ReadLocalSidecarLyrics(track) ?? ReadDisplayLyricsCache(root, identity);
            }, token);
            if (existing != null || identity == null) return existing;

            Task<ExperimentalLyricsResult> prefetched = GetActiveLyricsPrefetch(track);
            if (prefetched != null)
            {
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(() => cancelled.TrySetResult(true)))
                    await Task.WhenAny(prefetched, cancelled.Task);
                token.ThrowIfCancellationRequested();
                if (prefetched.Status == TaskStatus.RanToCompletion)
                {
                    if (prefetched.Result.Status == ExperimentalLyricsStatus.NotFound) return null;
                    if (prefetched.Result.Status == ExperimentalLyricsStatus.Found)
                    {
                        existing = await Task.Run(() => ReadDisplayLyricsCache(root, identity), token);
                        if (existing != null) return existing;
                    }
                }
            }

            if (lyricsDisplayClient == null) lyricsDisplayClient = service.CreateLyricsDownloadClient();
            ExperimentalLyricsResult result = await lyricsDisplayClient.FetchAsync(track, root, token);
            token.ThrowIfCancellationRequested();
            if (result.Status == ExperimentalLyricsStatus.NotFound) return null;
            if (result.Status == ExperimentalLyricsStatus.Unavailable) throw new IOException("Lyrics source unavailable.");
            return await Task.Run(() => ReadDisplayLyricsCache(root, identity), token);
        }

        private LyricsTimeline ReadLocalSidecarLyrics(MusicItem track)
        {
            string path = track.FilePath;
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) path = FindLibraryAudio(track);
            if (String.IsNullOrWhiteSpace(path)) return null;
            foreach (string format in new[] { "lrc", "txt" })
            {
                try
                {
                    string sidecar = Path.ChangeExtension(path, format);
                    if (!File.Exists(sidecar)) continue;
                    LyricsTimeline timeline = LyricsTimeline.Read(sidecar, format);
                    if (timeline != null) return timeline;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (DecoderFallbackException) { }
            }
            return null;
        }

        private static LyricsTimeline ReadDisplayLyricsCache(string root, string identity)
        {
            if (identity == null) return null;
            string text;
            ExperimentalLyricsResult cached = ExperimentalLyricsCache.TryRead(root, identity, out text);
            return cached == null ? null : LyricsTimeline.Parse(text, cached.Format);
        }

        private void SetLyricsDisplayStatus(string key, bool canRetry)
        {
            lyricsStatusKey = key;
            lyricsTimeline = null;
            lyricsStatus.Text = I18n.T(key);
            lyricsRetry.Visible = canRetry;
            EndLyricsBrowsing(false);
            lyricsText.StopFollowing();
            lyricsText.Visible = false;
            lyricsStatus.Parent.Visible = true;
            lyricsStatus.Parent.BringToFront();
        }

        private void RenderLyricsText()
        {
            if (lyricsText == null || lyricsTimeline == null) return;
            EndLyricsBrowsing(false);
            lyricsText.StopFollowing();
            lyricsText.Text = lyricsTimeline.HasTiming ? "\n" + lyricsTimeline.Text : lyricsTimeline.Text;
            lyricsText.SelectAll();
            lyricsText.SelectionAlignment = HorizontalAlignment.Left;
            lyricsText.SelectionColor = lyricsTimeline.HasTiming ? lyricsMuted : lyricsForeground;
            lyricsText.Select(0, 0);
            lyricsText.SetCenteredReadingSpace(lyricsTimeline.HasTiming, true);
            highlightedLyric = -1;
            if (playback != null) HighlightLyricsAt(playback.PositionSeconds, false, true);
        }

        private static bool CanAnimateLyrics()
        {
            int enabled;
            return !SystemInformation.HighContrast && ReadLyricsAnimationSetting(0x1042, 0, out enabled, 0) && enabled != 0;
        }

        private void HighlightLyricsAt(double position, bool animate, bool recenter)
        {
            if (lyricsTimeline == null || !lyricsTimeline.HasTiming || !lyricsText.Visible) return;
            int cue = lyricsTimeline.CueAt(position);
            if (cue == highlightedLyric)
            {
                if (recenter && browsedLyric < 0) MoveToHighlightedLyric(false);
                return;
            }
            int offset = lyricsText.ScrollOffset;
            int start = lyricsText.SelectionStart, length = lyricsText.SelectionLength;
            if (highlightedLyric >= 0) ColorLyric(highlightedLyric, lyricsMuted);
            bool follows = highlightedLyric >= 0 && cue > highlightedLyric;
            highlightedLyric = cue;
            if (cue >= 0) ColorLyric(cue, lyricsActive);
            lyricsText.Select(start, length);
            if (lyricsText.ScrollOffset != offset) lyricsText.ScrollOffset = offset;
            if (browsedLyric < 0) MoveToHighlightedLyric(animate && follows);
        }

        private void MoveToHighlightedLyric(bool animate)
        {
            int offset = 0;
            if (lyricsTimeline != null && lyricsTimeline.HasTiming)
            {
                int cue = Math.Max(0, highlightedLyric);
                int start = DisplayedLyricCueStart(cue);
                int last = start + lyricsTimeline.CueLength(cue) - 1;
                int top = lyricsText.GetPositionFromCharIndex(start).Y;
                int bottom = lyricsText.GetPositionFromCharIndex(last).Y + lyricsText.Font.Height;
                offset = Math.Max(0, lyricsText.ScrollOffset + (top + bottom) / 2 - lyricsText.ClientSize.Height / 2);
            }
            lyricsText.FollowCue(offset, animate && CanAnimateLyrics());
        }

        private int DisplayedLyricCueStart(int cue)
        { return lyricsTimeline.CueStart(cue) + LyricsTextView.TimedTextStart; }

        private void RefreshLyricsHoverTime()
        {
            int gutterRight = lyricsText.Left - DesignPixels(8);
            int lineHeight = lyricsText.Font.Height;
            int lineTop;
            int cue = LyricCueAtPoint(lyricsHoverPoint.GetValueOrDefault(), out lineTop);
            if (lyricsHoverPoint.HasValue && cue >= 0)
            {
                lyricsText.Cursor = CanSeekDisplayedLyric(cue) ? Cursors.Hand : Cursors.Default;
                if (gutterRight > 0)
                {
                    string time = FormatPlaybackTime(Math.Floor(lyricsTimeline.CueTime(cue)));
                    if (lyricsHoverTime.Text != time) lyricsHoverTime.Text = time;
                    int left = Math.Max(0, gutterRight - DesignPixels(76));
                    lyricsHoverTime.SetBounds(left, lyricsText.Top + lineTop, gutterRight - left, lineHeight);
                    lyricsHoverTime.Visible = true;
                    lyricsSeekCue.Visible = browsedLyric >= 0 && !lyricsHoverTime.Bounds.IntersectsWith(lyricsSeekCue.Bounds);
                    return;
                }
            }
            HideLyricsHoverTime();
        }

        private int LyricCueAtPoint(Point point, out int lineTop)
        {
            lineTop = 0;
            if (!lyricsDisplayOpen || !lyricsText.Visible || lyricsTimeline == null ||
                !lyricsTimeline.HasTiming || !lyricsText.ClientRectangle.Contains(point)) return -1;
            // Ask RichEdit for the visual row, including when a lyric wraps.
            int character = lyricsText.GetCharIndexFromPosition(new Point(0, point.Y));
            int cue = lyricsTimeline.CueAtCharacter(character - LyricsTextView.TimedTextStart);
            int start = DisplayedLyricCueStart(cue);
            lineTop = lyricsText.GetPositionFromCharIndex(character).Y;
            return character >= start && character < start + lyricsTimeline.CueLength(cue) &&
                point.Y >= lineTop && point.Y < lineTop + lyricsText.Font.Height ? cue : -1;
        }

        private void ClearLyricsHover()
        {
            lyricsHoverPoint = null;
            HideLyricsHoverTime();
        }

        private void HideLyricsHoverTime()
        {
            if (lyricsHoverTime == null) return;
            lyricsText.Cursor = Cursors.Default;
            lyricsHoverTime.Visible = false;
            lyricsSeekCue.Visible = browsedLyric >= 0;
        }

        private void BrowseLyricsAtCenter()
        {
            if (!lyricsDisplayOpen || lyricsTimeline == null || !lyricsTimeline.HasTiming) return;
            int index = lyricsText.GetCharIndexFromPosition(new Point(DesignPixels(8), lyricsText.ClientSize.Height / 2));
            browsedLyric = lyricsTimeline.CueAtCharacter(index - LyricsTextView.TimedTextStart);
            double seconds = lyricsTimeline.CueTime(browsedLyric);
            string label = TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");
            lyricsSeekCue.Text = (playback != null && playback.CanSeek ? "↦  " : "") + label;
            lyricsSeekCue.AccessibleName = I18n.T("Seek to lyric at {0}", label);
            lyricsSeekCue.Enabled = playback != null && playback.CanSeek;
            Size size = lyricsSeekCue.GetPreferredSize(Size.Empty);
            size.Width = Math.Min(Math.Max(size.Width, DesignPixels(72)), Math.Max(1, lyricsText.Left - DesignPixels(10)));
            size.Height = Math.Max(size.Height, DesignPixels(30));
            lyricsSeekCue.SetBounds(Math.Max(0, lyricsText.Left - size.Width - DesignPixels(8)),
                Math.Max(0, (lyricsStage.ClientSize.Height - size.Height) / 2), size.Width, size.Height);
            lyricsSeekCue.Visible = true;
            lyricsSeekCue.BringToFront();
            lyricsBrowseTimer.Stop();
            lyricsBrowseTimer.Start();
            if (lyricsHoverPoint.HasValue) RefreshLyricsHoverTime();
        }

        private void EndLyricsBrowsing(bool resume)
        {
            lyricsBrowseTimer.Stop();
            bool wasBrowsing = browsedLyric >= 0;
            browsedLyric = -1;
            if (lyricsSeekCue != null) lyricsSeekCue.Visible = false;
            if (resume && wasBrowsing && lyricsDisplayOpen && lyricsText.Visible && lyricsTimeline != null)
                MoveToHighlightedLyric(true);
        }

        private void SeekToBrowsedLyric()
        { SeekDisplayedLyric(browsedLyric); }

        private bool CanSeekDisplayedLyric(int cue)
        {
            return !closing && lyricsDisplayOpen && cue >= 0 && lyricsTimeline != null && playback != null &&
                playback.CanSeek && playback.DurationSeconds.HasValue;
        }

        private void SeekDisplayedLyric(int cue)
        {
            if (!CanSeekDisplayedLyric(cue)) return;
            double target = Math.Min(playback.DurationSeconds.Value, lyricsTimeline.CueTime(cue));
            long generation = playback.Generation;
            PrepareLyricsSeek(target);
            try { player.SeekForGeneration(target, generation); }
            catch (Exception error) { SetStatus("Playback failed: {0}", true, error.Message); }
        }

        private void ColorLyric(int cue, Color color)
        {
            lyricsText.Select(DisplayedLyricCueStart(cue), lyricsTimeline.CueLength(cue));
            lyricsText.SelectionColor = color;
        }

        private void CancelLyricsDisplayRequest()
        {
            CancellationTokenSource request = lyricsDisplayRequest;
            lyricsDisplayRequest = null;
            if (request != null) request.Cancel();
        }

        private void DisposeLyricsDisplay()
        {
            DisposeLyricsCoverMotion();
            lyricsDisplayOpen = false;
            EndLyricsBrowsing(false);
            lyricsBrowseTimer.Dispose();
            if (lyricsText != null) lyricsText.StopFollowing();
            CancelLyricsDisplayRequest();
            CompleteLyricsFirstPaint();
            if (lyricsDisplayClient != null) { lyricsDisplayClient.Dispose(); lyricsDisplayClient = null; }
            DisposeLyricsCoverImage();
            if (lyricsTitleFont != null) { lyricsTitleFont.Dispose(); lyricsTitleFont = null; }
        }

        private sealed class LyricsDisplayLabel : Label
        {
            protected override void WndProc(ref Message message)
            { if (!EraseLyricsScene(this, ref message)) base.WndProc(ref message); }
        }

        private sealed class LyricsDisplayPanel : Panel
        {
            internal LyricsDisplayPanel()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            }

            protected override void WndProc(ref Message message)
            { if (!EraseLyricsScene(this, ref message)) base.WndProc(ref message); }
        }

        private sealed class LyricsDisplayTable : TableLayoutPanel
        {
            internal LyricsDisplayTable(string name, int columns, int rows)
            {
                Name = name;
                Tag = "card";
                Dock = DockStyle.Fill;
                ColumnCount = columns;
                RowCount = rows;
                Margin = Padding.Empty;
                Padding = Padding.Empty;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            }

            protected override void WndProc(ref Message message)
            { if (!EraseLyricsScene(this, ref message)) base.WndProc(ref message); }
        }

        private sealed partial class LyricsCoverBackdrop : Panel
        {
            private const int GradientWidth = 128, GradientHeight = 80;
            private const long MaximumFramePixels = 16000000;
            private Color sceneBase = LyricsSceneBlack;
            private Color[] tones;
            private Rectangle gradientCover;
            private int readableStart;
            private bool stacked;
            private Bitmap gradient, gradientFrame;
            private LyricsFrameCopy gradientCopy;
            private readonly ImageAttributes gradientSampling = new ImageAttributes();

            internal void SetArtworkGlow(Rectangle artwork, Point readable, bool narrow)
            {
                if (Width <= 0 || Height <= 0) return;
                var nextCover = new Rectangle(GradientCoordinate(artwork.X, Width, GradientWidth),
                    GradientCoordinate(artwork.Y, Height, GradientHeight),
                    GradientCoordinate(artwork.Width, Width, GradientWidth),
                    GradientCoordinate(artwork.Height, Height, GradientHeight));
                int nextReadableStart = narrow ? GradientCoordinate(readable.Y, Height, GradientHeight) :
                    GradientCoordinate(readable.X, Width, GradientWidth);
                if (gradientCover == nextCover && readableStart == nextReadableStart && stacked == narrow) return;
                gradientCover = nextCover;
                readableStart = nextReadableStart;
                stacked = narrow;
                RefreshGradient();
            }

            internal LyricsCoverBackdrop()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                gradientSampling.SetWrapMode(WrapMode.TileFlipXY);
                DpiChangedAfterParent += delegate { ClearGradientFrame(); };
            }

            protected override void WndProc(ref Message message)
            { if (!EraseLyricsScene(this, ref message)) base.WndProc(ref message); }

            internal void ApplyBackdrop(Color background, Color[] artworkTones)
            {
                if (sceneBase == background && tones == artworkTones) return;
                sceneBase = background;
                tones = artworkTones;
                RefreshGradient();
            }

            private void RefreshGradient()
            {
                Bitmap next = tones == null || gradientCover.Width <= 0 || gradientCover.Height <= 0 || readableStart <= 0
                    ? null : CreateGradient();
                if (gradient != null) gradient.Dispose();
                ClearGradientFrame();
                gradient = next;
                Invalidate(true);
            }

            private void ClearGradientFrame()
            {
                if (gradientCopy != null) gradientCopy.Dispose();
                gradientCopy = null;
                if (gradientFrame == null) return;
                gradientFrame.Dispose();
                gradientFrame = null;
            }

            private Bitmap CreateGradient()
            {
                var pixels = new int[GradientWidth * GradientHeight];
                // Four broad lobes keep the main colors of the cover spatially distinct.
                var weightsX = new double[tones.Length, GradientWidth];
                var weightsY = new double[tones.Length, GradientHeight];
                double width = Math.Max(GradientWidth * .11, gradientCover.Width * .56);
                double height = Math.Max(GradientHeight * .13, gradientCover.Height * .45);
                for (int index = 0; index < tones.Length; index++)
                {
                    if (tones[index].IsEmpty) continue;
                    bool warmth = index == 4;
                    double xCenter = gradientCover.Left + gradientCover.Width * (warmth ? .98 : index % 2 == 0 ? .03 : 1.05);
                    double yCenter = gradientCover.Top + gradientCover.Height * (warmth ? 1.09 : index < 2 ? .07 : 1.04);
                    for (int x = 0; x < GradientWidth; x++) weightsX[index, x] = GlowWeight((x - xCenter) / width);
                    for (int y = 0; y < GradientHeight; y++)
                        weightsY[index, y] = (warmth ? 1.6 : 1) * GlowWeight((y - yCenter) / (height * (warmth ? .67 : 1)));
                }

                double feather = stacked ? GradientHeight * .23 : GradientWidth * .20;
                for (int y = 0; y < GradientHeight; y++)
                {
                    double vertical = Fade(y / (GradientHeight * .25)) *
                        Fade((GradientHeight - 1 - y) / (GradientHeight * .22));
                    for (int x = 0; x < GradientWidth; x++)
                    {
                        // Match the native lyric editor's opaque background before its edge.
                        double readableFade = Fade((readableStart - 2 - (stacked ? y : x)) / feather);
                        double edge = vertical * Fade(x / (GradientWidth * .18)) * readableFade;
                        double red = 0, green = 0, blue = 0, total = 0;
                        for (int index = 0; index < tones.Length; index++)
                        {
                            double weight = weightsX[index, x] * weightsY[index, y];
                            Color tone = tones[index];
                            red += Math.Max(0, tone.R - sceneBase.R) * weight;
                            green += Math.Max(0, tone.G - sceneBase.G) * weight;
                            blue += Math.Max(0, tone.B - sceneBase.B) * weight;
                            total += weight;
                        }
                        double intensity = .43 * edge / Math.Max(1, total * 1.25);
                        int r = sceneBase.R + (int)(red * intensity);
                        int g = sceneBase.G + (int)(green * intensity);
                        int b = sceneBase.B + (int)(blue * intensity);
                        pixels[y * GradientWidth + x] = Color.FromArgb(r, g, b).ToArgb();
                    }
                }
                var bitmap = new Bitmap(GradientWidth, GradientHeight, PixelFormat.Format32bppArgb);
                try
                {
                    BitmapData data = bitmap.LockBits(new Rectangle(0, 0, GradientWidth, GradientHeight),
                        ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
                    finally { bitmap.UnlockBits(data); }
                    return bitmap;
                }
                catch { bitmap.Dispose(); throw; }
            }

            private static int GradientCoordinate(int coordinate, int extent, int samples)
            { return Math.Max(0, Math.Min(samples, (int)Math.Round(coordinate * (double)samples / extent))); }

            private static double GlowWeight(double distance)
            { return Math.Exp(-.5 * distance * distance); }

            private static double Fade(double fraction)
            {
                double t = Math.Max(0, Math.Min(1, fraction));
                return t * t * (3 - 2 * t);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                Rectangle clip = Rectangle.Intersect(ClientRectangle, e.ClipRectangle);
                if (clip.Width <= 0 || clip.Height <= 0) return;
                if (gradient == null)
                {
                    e.Graphics.Clear(sceneBase);
                    PaintCoverColorMotion(e.Graphics, clip);
                    return;
                }
                Size size = ClientSize;
                if ((long)size.Width * size.Height > MaximumFramePixels)
                {
                    PaintGradient(e.Graphics);
                    PaintCoverColorMotion(e.Graphics, clip);
                    return;
                }
                // Transparent child controls ask WinForms to repaint this parent.
                // Prepare the scaled image once and copy only the affected pixels for each child.
                if (gradientFrame == null)
                {
                    var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                    try
                    {
                        using (Graphics graphics = Graphics.FromImage(frame)) PaintGradient(graphics);
                        gradientFrame = frame;
                        gradientCopy = new LyricsFrameCopy(frame);
                    }
                    catch { frame.Dispose(); throw; }
                }
                gradientCopy.Draw(e.Graphics, clip, clip);
                PaintCoverColorMotion(e.Graphics, clip);
            }

            private void PaintGradient(Graphics graphics)
            {
                GraphicsState state = graphics.Save();
                try
                {
                    graphics.InterpolationMode = InterpolationMode.Bilinear;
                    graphics.DrawImage(gradient, ClientRectangle, 0, 0, gradient.Width, gradient.Height,
                        GraphicsUnit.Pixel, gradientSampling);
                }
                finally { graphics.Restore(state); }
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                ClearGradientFrame();
                base.OnSizeChanged(e);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    DisposeCoverColorMotion();
                    ClearGradientFrame();
                    if (gradient != null) { gradient.Dispose(); gradient = null; }
                    gradientSampling.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }

    internal static class LyricsDisplayTexts
    {
        internal static void Register()
        {
            I18n.Add("Show lyrics", "显示歌词", "顯示歌詞");
            I18n.Add("Hide lyrics", "隐藏歌词", "隱藏歌詞");
            I18n.Add("Return to library", "返回列表", "返回清單");
            I18n.Add("Retry lyrics", "重试歌词", "重試歌詞");
            I18n.Add("Loading lyrics…", "正在加载歌词…", "正在載入歌詞…");
            I18n.Add("Seek to lyric", "跳转到歌词", "跳轉到歌詞");
            I18n.Add("Seek to lyric at {0}", "跳转到 {0} 的歌词", "跳轉到 {0} 的歌詞");
        }
    }
}
