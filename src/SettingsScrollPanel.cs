using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class SettingsScrollPanel : Panel, IMessageFilter
    {
        private const int VerticalScrollObject = -5;
        private const int NativeInvisibleOrOffscreen = 0x18000;
        private const int WheelAnimationMilliseconds = 145;
        private readonly ScrollRail rail;
        private readonly bool customWheelInput;
        private readonly Timer wheelTimer;
        private ThemePalette theme;
        private long wheelStart;
        private int wheelOrigin, wheelTarget, lastWheelPosition;
        private double wheelRemainder;
        private bool wheelFilterInstalled;
        private int reportedOffset;
        internal event EventHandler ViewportMoved;

        internal Panel Host { get; private set; }

        internal SettingsScrollPanel() : this("SettingsScroll", true) { }

        internal SettingsScrollPanel(string name, bool customWheelInput)
        {
            Name = name;
            this.customWheelInput = customWheelInput;
            AutoScroll = true;
            Dock = DockStyle.Fill;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            if (customWheelInput) SetStyle(ControlStyles.Selectable, true);
            TabStop = customWheelInput;
            if (customWheelInput) AccessibleName = I18n.T("Settings");

            Host = customWheelInput ? new SettingsViewportHost() : new Panel();
            Host.Name = name + "Host";
            Host.Dock = DockStyle.Fill;
            rail = new ScrollRail { Name = name + "Rail", Visible = false };
            Host.Controls.Add(this);
            Host.Controls.Add(rail);
            rail.BringToFront();

            if (customWheelInput)
            {
                wheelTimer = new Timer { Interval = 15 };
                wheelTimer.Tick += AdvanceWheel;
            }
        }

        private sealed class SettingsViewportHost : Panel
        {
            protected override CreateParams CreateParams
            {
                get
                {
                    var parameters = base.CreateParams;
                    // Present the scroll surface and its native child controls together.
                    parameters.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                    return parameters;
                }
            }
        }
        internal void ApplyPalette(ThemePalette palette)
        {
            theme = palette;
            rail.ApplyPalette(palette);
            RefreshRail();
        }

        internal bool WheelScrollActive { get { return wheelTimer != null && wheelTimer.Enabled; } }

        internal void StopWheelScroll()
        {
            if (wheelTimer != null) wheelTimer.Stop();
            wheelRemainder = 0;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (e.AffectedProperty == "Visible" || e.AffectedProperty == "Parent") StopWheelScroll();
            RefreshRail();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) StopWheelScroll();
            RefreshRail();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (customWheelInput)
            {
                Application.AddMessageFilter(this);
                wheelFilterInstalled = true;
            }
            RefreshRail();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (wheelFilterInstalled)
            {
                Application.RemoveMessageFilter(this);
                wheelFilterInstalled = false;
            }
            StopWheelScroll();
            if (rail != null && !rail.IsDisposed) rail.Hide();
            base.OnHandleDestroyed(e);
        }

        protected override void OnScroll(ScrollEventArgs e)
        {
            if (e.ScrollOrientation == ScrollOrientation.VerticalScroll) StopWheelScroll();
            base.OnScroll(e);
            RefreshRail();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!customWheelInput || !VerticalScroll.Visible || (ModifierKeys & (Keys.Control | Keys.Shift)) != Keys.None)
            {
                base.OnMouseWheel(e);
                return;
            }

            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            ScrollFromWheel(e.Delta);
        }

        bool IMessageFilter.PreFilterMessage(ref Message message)
        {
            const int mouseWheel = 0x020A, controlOrShift = 0x000C;
            if (message.Msg != mouseWheel || !Visible || !Enabled || !IsHandleCreated || !VerticalScroll.Visible) return false;
            long keysAndDelta = message.WParam.ToInt64();
            if ((keysAndDelta & controlOrShift) != 0) return false;
            Control target = Control.FromChildHandle(message.HWnd);
            Form owner = FindForm();
            if (owner == null || target == null || target.FindForm() != owner) return false;

            long coordinates = message.LParam.ToInt64();
            var screen = new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16)));
            if (!ClientRectangle.Contains(PointToClient(screen))) return false;
            // A dropped list keeps its own wheel input. Closed settings fields must not change
            // unexpectedly when the user scrolls the page with the pointer above them.
            for (Control current = target; current != null && current != this; current = current.Parent)
            {
                var choice = current as ComboBox;
                if (choice != null && choice.DroppedDown) return false;
            }
            ScrollFromWheel(unchecked((short)(keysAndDelta >> 16)));
            return true;
        }

        private void ScrollFromWheel(int delta)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines == 0 || delta == 0) return;

            int step = lines < 0 ? ClientSize.Height :
                Math.Max(Font.Height, (int)Math.Round(20 * DeviceDpi / 96d)) * lines;
            double requested = wheelRemainder - delta * step / 120d;
            int pixels = (int)requested;
            wheelRemainder = requested - pixels;
            if (pixels == 0) return;

            int current = -AutoScrollPosition.Y;
            if (wheelTimer.Enabled && current != lastWheelPosition)
            {
                StopWheelScroll();
                wheelRemainder = requested - pixels;
            }
            int target = (wheelTimer.Enabled ? wheelTarget : current) + pixels;
            wheelTarget = ClampOffset(target);
            if (wheelTarget != target) wheelRemainder = 0;
            if (wheelTarget == current)
            {
                wheelTimer.Stop();
                return;
            }
            if (SystemInformation.HighContrast || !SystemInformation.UIEffectsEnabled)
            {
                wheelTimer.Stop();
                SetOffset(wheelTarget);
                return;
            }
            wheelOrigin = lastWheelPosition = current;
            wheelStart = Stopwatch.GetTimestamp();
            wheelTimer.Start();
        }

        private void AdvanceWheel(object sender, EventArgs e)
        {
            // WinForms can move the viewport for a focused control, a new page or native thumb drag.
            if (!Visible || !VerticalScroll.Visible || -AutoScrollPosition.Y != lastWheelPosition)
            {
                StopWheelScroll();
                return;
            }
            double elapsed = (Stopwatch.GetTimestamp() - wheelStart) * 1000d / Stopwatch.Frequency;
            double progress = Math.Min(1, elapsed / WheelAnimationMilliseconds);
            double remaining = 1 - progress;
            int next = ClampOffset((int)Math.Round(wheelTarget - (wheelTarget - wheelOrigin) * remaining * remaining * remaining));
            if (next != lastWheelPosition) SetOffset(next);
            lastWheelPosition = -AutoScrollPosition.Y;
            if (progress >= 1 || lastWheelPosition == wheelTarget) wheelTimer.Stop();
        }

        private int ClampOffset(int offset)
        {
            return Math.Max(0, Math.Min(offset, VerticalScroll.Maximum - VerticalScroll.LargeChange + 1));
        }

        private void SetOffset(int offset)
        {
            AutoScrollPosition = new Point(-AutoScrollPosition.X, offset);
            RefreshRail();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (customWheelInput && e.Button == MouseButtons.Left && CanFocus) Focus();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return customWheelInput && Focused && IsScrollKey(keyData) || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!customWheelInput || e.Handled || !Focused || !VerticalScroll.Visible || !IsScrollKey(e.KeyData)) return;
            int current = -AutoScrollPosition.Y;
            int step = Math.Max(Font.Height, VerticalScroll.SmallChange);
            int offset;
            switch (e.KeyCode)
            {
                case Keys.Up: offset = current - step; break;
                case Keys.Down: offset = current + step; break;
                case Keys.PageUp: offset = current - ClientSize.Height; break;
                case Keys.PageDown: offset = current + ClientSize.Height; break;
                case Keys.Home: offset = 0; break;
                default: offset = VerticalScroll.Maximum; break;
            }
            StopWheelScroll();
            SetOffset(ClampOffset(offset));
            e.Handled = true;
        }

        private static bool IsScrollKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.PageUp ||
                key == Keys.PageDown || key == Keys.Home || key == Keys.End;
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            const int nonClientPaint = 0x0085, verticalScroll = 0x0115, settingChange = 0x001A,
                windowPositionChanged = 0x0047, dpiChangedAfterParent = 0x02E3, themeChanged = 0x031A;
            if (message.Msg == nonClientPaint || message.Msg == verticalScroll || message.Msg == settingChange ||
                message.Msg == windowPositionChanged || message.Msg == dpiChangedAfterParent || message.Msg == themeChanged)
                RefreshRail();
        }

        private void RefreshRail()
        {
            int offset = -AutoScrollPosition.Y;
            if (offset != reportedOffset)
            {
                reportedOffset = offset;
                if (ViewportMoved != null) ViewportMoved(this, EventArgs.Empty);
            }
            if (rail == null || rail.IsDisposed || Host == null || !Host.IsHandleCreated) return;
            NativeScrollbar bar = new NativeScrollbar { Size = Marshal.SizeOf(typeof(NativeScrollbar)) };
            if (theme == null || !IsHandleCreated || !Visible || !VerticalScroll.Visible || SystemInformation.HighContrast ||
                !GetScrollBarInfo(Handle, VerticalScrollObject, ref bar) || (bar.State & NativeInvisibleOrOffscreen) != 0 ||
                bar.Right <= bar.Left || bar.Bottom <= bar.Top)
            {
                rail.Hide();
                return;
            }
            Point origin = Host.PointToClient(new Point(bar.Left, bar.Top));
            Rectangle bounds = new Rectangle(origin.X, origin.Y, bar.Right - bar.Left, bar.Bottom - bar.Top);
            if (rail.Bounds != bounds) rail.Bounds = bounds;
            rail.SetScrollbar(bar.ArrowHeight, bar.ThumbTop, bar.ThumbBottom, bar.UpState, bar.ThumbState, bar.DownState);
            if (!rail.Visible)
            {
                rail.BringToFront();
                rail.Show();
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && wheelTimer != null) wheelTimer.Dispose();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetScrollBarInfo(IntPtr window, int id, ref NativeScrollbar info);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeScrollbar
        {
            internal int Size, Left, Top, Right, Bottom, ArrowHeight, ThumbTop, ThumbBottom, Reserved;
            internal int State, UpState, PageUpState, ThumbState, PageDownState, DownState;
        }

        private sealed class ScrollRail : Control
        {
            private const int UnavailableState = 1, PressedState = 8, HotState = 128;
            private ThemePalette theme;
            private int arrowHeight, thumbTop, thumbBottom, upState, thumbState, downState;

            internal ScrollRail()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                AccessibleRole = AccessibleRole.None;
            }

            internal void ApplyPalette(ThemePalette palette)
            {
                if (theme == palette) return;
                theme = palette;
                Invalidate();
            }

            internal void SetScrollbar(int arrow, int top, int bottom, int up, int thumb, int down)
            {
                if (arrowHeight == arrow && thumbTop == top && thumbBottom == bottom &&
                    upState == up && thumbState == thumb && downState == down) return;
                arrowHeight = arrow;
                thumbTop = top;
                thumbBottom = bottom;
                upState = up;
                thumbState = thumb;
                downState = down;
                Invalidate();
            }

            protected override void WndProc(ref Message message)
            {
                // Keep the native scrollbar's pointer capture, thumb tracking and accessibility.
                if (message.Msg == 0x0084)
                {
                    message.Result = new IntPtr(-1);
                    return;
                }
                base.WndProc(ref message);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (theme == null) return;
                e.Graphics.Clear(theme.Background);
                int inset = Math.Max(2, Width / 4);
                if (thumbBottom > thumbTop && (thumbState & UnavailableState) == 0 &&
                    Width > 2 * inset && Height > arrowHeight * 2)
                {
                    Rectangle thumb = Rectangle.Intersect(new Rectangle(inset, thumbTop,
                        Width - 2 * inset, thumbBottom - thumbTop), ClientRectangle);
                    if (!thumb.IsEmpty)
                    {
                        bool active = (thumbState & (PressedState | HotState)) != 0;
                        Color fill = active && ThemePalette.ContrastRatio(theme.Accent, theme.Background) >= 3 ? theme.Accent : theme.Muted;
                        RoundedControlShape.Paint(e.Graphics, thumb, thumb.Width / 2f, fill, Color.Empty);
                    }
                }
                if (arrowHeight <= 0) return;
                DrawArrow(e.Graphics, arrowHeight / 2, -1, upState);
                DrawArrow(e.Graphics, Height - arrowHeight / 2, 1, downState);
            }

            private void DrawArrow(Graphics graphics, int centerY, int direction, int state)
            {
                if ((state & UnavailableState) != 0) return;
                int centerX = Width / 2;
                int size = Math.Max(2, Width / 6);
                using (var brush = new SolidBrush(theme.Muted))
                    graphics.FillPolygon(brush, new[]
                    {
                        new Point(centerX - size, centerY - direction * size / 2),
                        new Point(centerX + size, centerY - direction * size / 2),
                        new Point(centerX, centerY + direction * size / 2)
                    });
            }
        }
    }
}
