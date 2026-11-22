// YRT-GPT. Original repeat-one vector control. No bitmap or font-icon dependency.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class RepeatButton : Button
    {
        private readonly Timer animation = new Timer { Interval = 60 };
        private bool repeatOne, hostActive, systemAnimations = true;
        private float phase;
        private Color activeColor = Color.FromArgb(18, 107, 76);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);

        internal RepeatButton()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.CheckButton;
            UseMnemonic = false;
            Text = "";
            animation.Tick += delegate { phase = (phase + 14) % 360; Invalidate(); };
            RefreshMotionPreference();
        }

        internal bool RepeatOne
        {
            get { return repeatOne; }
            set
            {
                if (repeatOne == value) return;
                repeatOne = value;
                if (!repeatOne) phase = 0;
                UpdateAnimation();
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            }
        }

        internal Color ActiveColor
        {
            get { return activeColor; }
            set { if (activeColor != value) { activeColor = value; Invalidate(); } }
        }

        internal bool AnimationHostActive
        {
            get { return hostActive; }
            set { hostActive = value; UpdateAnimation(); }
        }

        internal bool AnimationRunning { get { return animation.Enabled; } }
        internal bool SystemAnimationsEnabled { get { return systemAnimations; } }

        internal void RefreshMotionPreference()
        {
            bool enabled;
            // SPI_GETCLIENTAREAANIMATION is a read-only Windows preference.
            if (SystemParametersInfo(0x1042, 0, out enabled, 0)) systemAnimations = enabled;
            UpdateAnimation();
        }

        private void UpdateAnimation()
        {
            if (IsDisposed || Disposing) return;
            bool run = repeatOne && hostActive && systemAnimations && Visible && Enabled;
            if (run) animation.Start(); else animation.Stop();
        }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateAnimation(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); UpdateAnimation(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float size = Math.Max(12, Math.Min(ClientSize.Width, ClientSize.Height) - 15);
            GraphicsState saved = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TranslateTransform((ClientSize.Width - size) / 2f, (ClientSize.Height - size) / 2f);
            e.Graphics.ScaleTransform(size / 32f, size / 32f);
            Color ink = Enabled ? repeatOne ? activeColor : ForeColor : SystemColors.GrayText;
            Color arrows = repeatOne && animation.Enabled ? Color.FromArgb(200, ink) : ink;
            using (Pen pen = new Pen(arrows, 2.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (GraphicsPath top = new GraphicsPath())
            using (GraphicsPath bottom = new GraphicsPath())
            {
                top.AddBezier(6, 14, 6, 10.1f, 9.1f, 7, 13, 7);
                top.AddLine(13, 7, 25, 7);
                bottom.AddBezier(26, 18, 26, 21.9f, 22.9f, 25, 19, 25);
                bottom.AddLine(19, 25, 7, 25);
                e.Graphics.DrawPath(pen, top); e.Graphics.DrawPath(pen, bottom);
                e.Graphics.DrawLines(pen, new[] { new PointF(21, 3), new PointF(25, 7), new PointF(21, 11) });
                e.Graphics.DrawLines(pen, new[] { new PointF(11, 21), new PointF(7, 25), new PointF(11, 29) });
            }
            using (Font one = new Font("Segoe UI", 10, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Brush brush = new SolidBrush(ink))
            using (StringFormat centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                e.Graphics.DrawString("1", one, brush, new RectangleF(10, 10, 12, 12), centered);
            if (!repeatOne)
            {
                using (Pen clear = new Pen(BackColor, 5) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    e.Graphics.DrawLine(clear, 5, 27, 27, 5);
                using (Pen slash = new Pen(ink, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    e.Graphics.DrawLine(slash, 5, 27, 27, 5);
            }
            else if (animation.Enabled)
            {
                double radians = phase * Math.PI / 180;
                float x = 16 + 10 * (float)Math.Cos(radians), y = 16 + 9 * (float)Math.Sin(radians);
                using (Brush dot = new SolidBrush(ink)) e.Graphics.FillEllipse(dot, x - 1.7f, y - 1.7f, 3.4f, 3.4f);
            }
            e.Graphics.Restore(saved);
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new RepeatAccessibleObject(this); }
        private sealed class RepeatAccessibleObject : Control.ControlAccessibleObject
        {
            private readonly RepeatButton button;
            internal RepeatAccessibleObject(RepeatButton owner) : base(owner) { button = owner; }
            public override AccessibleRole Role { get { return AccessibleRole.CheckButton; } }
            public override AccessibleStates State { get { return base.State | (button.RepeatOne ? AccessibleStates.Checked : 0); } }
            public override string Name { get { return button.AccessibleName; } set { button.AccessibleName = value; } }
            public override string DefaultAction { get { return button.AccessibleName; } }
            public override void DoDefaultAction() { button.PerformClick(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { animation.Stop(); animation.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
