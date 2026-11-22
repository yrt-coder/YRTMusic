using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

namespace YrtMusic
{
    // Editor: YRT-GPT. Reads the user's preference only; never writes system settings.
    internal sealed class ThemePalette
    {
        public Color Background { get; private set; }
        public Color Surface { get; private set; }
        public Color Alternate { get; private set; }
        public Color Text { get; private set; }
        public Color Muted { get; private set; }
        public Color Accent { get; private set; }
        public Color AccentText { get; private set; }
        public Color AccentHover { get { return primaryHover; } }
        public Color Border { get; private set; }
        public Color Selection { get; private set; }
        public Color SelectionText { get; private set; }
        public Color Success { get; private set; }
        public Color Error { get; private set; }
        public bool IsDark { get; private set; }

        private Color brandText;
        private Color primaryHover;
        private ToolStripRenderer renderer;
        private const double MinimumTextContrast = 4.5;

        private ThemePalette(Color background, Color accent, bool dark, bool custom)
        {
            Background = background;
            Accent = accent;
            IsDark = dark;
            Color preferredText = dark ? Color.FromArgb(242, 243, 245) : Color.FromArgb(23, 23, 23);
            Text = ContrastRatio(preferredText, background) >= MinimumTextContrast ? preferredText : BestBlackOrWhite(background);
            Surface = !dark && !custom ? Color.FromArgb(245, 245, 245) : KeepTextReadable(Blend(background, Color.White, dark ? 0.075 : 0.5), background, Text);
            Alternate = !dark && !custom ? Color.FromArgb(234, 234, 234) : KeepTextReadable(Blend(background, dark ? Color.White : Color.Black, dark ? 0.12 : 0.052), background, Text);
            Selection = KeepTextReadable(Blend(Surface, custom ? accent : Text, dark ? 0.17 : 0.12), Surface, Text);
            SelectionText = Text;
            Color[] textSurfaces = new Color[] { Background, Surface, Alternate, Selection };
            Muted = ReadableAcross(Blend(Text, Background, 0.35), Text, textSurfaces);
            brandText = ReadableAcross(accent, Text, textSurfaces);
            Success = ReadableAcross(dark ? Color.FromArgb(114, 224, 175) : Color.FromArgb(8, 112, 70), Text, textSurfaces);
            Error = ReadableAcross(dark ? Color.FromArgb(255, 180, 171) : Color.FromArgb(179, 38, 30), Text, textSurfaces);
            AccentText = BestBlackOrWhite(accent);
            primaryHover = KeepTextReadable(Blend(accent, AccentText, 0.09), accent, AccentText);
            Border = Blend(Background, Text, dark ? 0.26 : 0.23);
            renderer = new PaletteRenderer(this);
        }

        public static ThemePalette Create(string mode, string customBackground, string customAccent)
        {
            string selected = (mode ?? "System").Trim();
            bool custom = string.Equals(selected, "Custom", StringComparison.OrdinalIgnoreCase);
            bool dark = string.Equals(selected, "Dark", StringComparison.OrdinalIgnoreCase);
            if (!custom && !dark && !string.Equals(selected, "Light", StringComparison.OrdinalIgnoreCase)) dark = ReadSystemDarkPreference();
            Color background = dark ? Color.FromArgb(25, 26, 27) : Color.FromArgb(240, 240, 240);
            if (custom)
            {
                Color parsed;
                if (TryHex(customBackground, out parsed)) background = parsed;
                dark = Luminance(background) < 0.179;
            }
            Color accent = dark ? Color.FromArgb(76, 232, 150) : Color.FromArgb(0, 143, 79);
            if (custom)
            {
                Color parsed;
                if (TryHex(customAccent, out parsed)) accent = parsed;
            }
            return new ThemePalette(background, accent, dark, custom);
        }

        private static bool ReadSystemDarkPreference()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    object value = key == null ? null : key.GetValue("AppsUseLightTheme", null);
                    return value != null && Convert.ToInt32(value, CultureInfo.InvariantCulture) == 0;
                }
            }
            catch (SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.IO.IOException) { return false; }
            catch (FormatException) { return false; }
            catch (InvalidCastException) { return false; }
            catch (OverflowException) { return false; }
        }

        public static string ColorToHex(Color color)
        {
            return "#" + color.R.ToString("X2", CultureInfo.InvariantCulture) + color.G.ToString("X2", CultureInfo.InvariantCulture) + color.B.ToString("X2", CultureInfo.InvariantCulture);
        }

        private static bool TryHex(string value, out Color color)
        {
            color = Color.Empty;
            string text = (value ?? "").Trim();
            int rgb;
            if (text.Length != 7 || text[0] != '#' || !int.TryParse(text.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb)) return false;
            color = Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            return true;
        }

        public static double ContrastRatio(Color first, Color second)
        {
            double a = Luminance(first), b = Luminance(second);
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        private static double Luminance(Color color)
        {
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }

        private static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        private static Color BestBlackOrWhite(Color background)
        {
            return ContrastRatio(Color.White, background) > ContrastRatio(Color.Black, background) ? Color.White : Color.Black;
        }

        private static Color Blend(Color first, Color second, double secondPart)
        {
            return Color.FromArgb((int)Math.Round(first.R * (1 - secondPart) + second.R * secondPart),
                (int)Math.Round(first.G * (1 - secondPart) + second.G * secondPart),
                (int)Math.Round(first.B * (1 - secondPart) + second.B * secondPart));
        }

        private static Color KeepTextReadable(Color desiredBackground, Color fallbackBackground, Color text)
        {
            for (int step = 0; step <= 20; step++)
            {
                Color candidate = Blend(desiredBackground, fallbackBackground, step / 20.0);
                if (ContrastRatio(text, candidate) >= MinimumTextContrast) return candidate;
            }
            return fallbackBackground;
        }

        private static Color ReadableAcross(Color desired, Color fallbackText, Color[] backgrounds)
        {
            for (int step = 0; step <= 20; step++)
            {
                Color candidate = Blend(desired, fallbackText, step / 20.0);
                bool readable = true;
                foreach (Color background in backgrounds) if (ContrastRatio(candidate, background) < MinimumTextContrast) readable = false;
                if (readable) return candidate;
            }
            return fallbackText;
        }

        public void Apply(Control root)
        {
            if (root == null || root.IsDisposed) return;
            ApplyControl(root, new HashSet<Control>());
        }

        private void ApplyControl(Control control, HashSet<Control> seen)
        {
            if (control == null || control.IsDisposed || !seen.Add(control)) return;
            string tag = TagOf(control.Tag);
            Color semanticText = SemanticText(tag);
            Form form = control as Form;
            Button button = control as Button;
            DataGridView grid = control as DataGridView;
            ToolStrip strip = control as ToolStrip;
            TextBoxBase textBox = control as TextBoxBase;
            LinkLabel link = control as LinkLabel;
            Label label = control as Label;
            ComboBox combo = control as ComboBox;
            ListBox list = control as ListBox;
            PictureBox picture = control as PictureBox;

            if (form != null)
            {
                form.BackColor = Background;
                form.ForeColor = Text;
                ApplyTitleBar(form);
            }
            else if (control is RoundedFieldHost) ((RoundedFieldHost)control).UsePalette(this);
            else if (grid != null) ApplyGrid(grid);
            else if (strip != null)
            {
                strip.BackColor = Surface;
                strip.ForeColor = Text;
                strip.Renderer = renderer;
                var dropDown = strip as ToolStripDropDown;
                if (dropDown != null) RoundedControlShape.RoundDropDown(dropDown);
                foreach (ToolStripItem item in strip.Items) ApplyItem(item, seen);
            }
            else if (button != null)
            {
                bool primary = tag == "primary";
                button.UseVisualStyleBackColor = false;
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = primary ? (button.Enabled ? Accent : Selection) : Surface;
                button.ForeColor = primary ? (button.Enabled ? AccentText : Muted) : (button.Enabled ? Text : Muted);
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = primary ? brandText : Border;
                button.FlatAppearance.MouseOverBackColor = primary ? primaryHover : Alternate;
                button.FlatAppearance.MouseDownBackColor = primary ? Accent : Selection;
                // Native Flat buttons ignore ForeColor while disabled. Paint only that
                // text-only state so the assigned accessible colours are actually visible.
                if (!(button is RoundedWorkspaceButton) && !(button is PlayerIconButton))
                {
                    button.Paint -= PaintDisabledButton;
                    button.Paint += PaintDisabledButton;
                }
            }
            else if (textBox != null)
            {
                // ReadOnly is still readable; it is not represented as disabled grey text.
                textBox.BackColor = Surface;
                textBox.ForeColor = Text;
            }
            else if (combo != null || list != null || control is UpDownBase || control is ListView)
            {
                control.BackColor = Surface;
                control.ForeColor = Text;
                var roundedCombo = combo as RoundedComboBox;
                if (roundedCombo != null) roundedCombo.UsePalette(this);
            }
            else if (picture != null)
            {
                picture.BackColor = Color.Transparent;
                picture.ForeColor = semanticText;
            }
            else if (link != null)
            {
                link.BackColor = Color.Transparent;
                link.ForeColor = semanticText;
                link.LinkColor = brandText;
                link.ActiveLinkColor = brandText;
                link.VisitedLinkColor = Muted;
                link.DisabledLinkColor = Muted;
            }
            else if (label != null)
            {
                label.BackColor = Color.Transparent;
                label.ForeColor = semanticText;
            }
            else if (!(control is ProgressBar) && !(control is ScrollBar))
            {
                control.BackColor = (tag == "card" || tag == "secondary" || control is TabPage) ? Surface : Background;
                control.ForeColor = semanticText;
                DateTimePicker date = control as DateTimePicker;
                if (date != null)
                {
                    date.CalendarMonthBackground = Surface;
                    date.CalendarForeColor = Text;
                    date.CalendarTitleBackColor = Selection;
                    date.CalendarTitleForeColor = SelectionText;
                }
            }

            if (control.ContextMenuStrip != null) ApplyControl(control.ContextMenuStrip, seen);
            foreach (Control child in control.Controls) ApplyControl(child, seen);
        }

        private void ApplyGrid(DataGridView grid)
        {
            grid.EnableHeadersVisualStyles = false;
            grid.BackgroundColor = Surface;
            grid.BackColor = Surface;
            grid.ForeColor = Text;
            grid.GridColor = Border;
            CellColors(grid.DefaultCellStyle, Surface, Text);
            CellColors(grid.RowsDefaultCellStyle, Surface, Text);
            CellColors(grid.AlternatingRowsDefaultCellStyle, Alternate, Text);
            CellColors(grid.ColumnHeadersDefaultCellStyle, Alternate, Text);
            CellColors(grid.RowHeadersDefaultCellStyle, Alternate, Text);
            foreach (DataGridViewColumn column in grid.Columns)
            {
                CellColors(column.HeaderCell.Style, Alternate, Text);
                DataGridViewCheckBoxColumn check = column as DataGridViewCheckBoxColumn;
                if (check != null) check.FlatStyle = FlatStyle.Standard;
            }
        }

        private static void PaintDisabledButton(object sender, PaintEventArgs e)
        {
            Button button = sender as Button;
            if (button == null || button.Enabled || button.FlatStyle != FlatStyle.Flat || button.Image != null || button.ImageList != null) return;
            Rectangle bounds = button.ClientRectangle;
            using (Brush brush = new SolidBrush(button.BackColor)) e.Graphics.FillRectangle(brush, bounds);
            int border = Math.Max(0, button.FlatAppearance.BorderSize);
            for (int line = 0; line < border && bounds.Width > 0 && bounds.Height > 0; line++)
            {
                ControlPaint.DrawBorder(e.Graphics, bounds, button.FlatAppearance.BorderColor, ButtonBorderStyle.Solid);
                bounds.Inflate(-1, -1);
            }
            Rectangle textBounds = new Rectangle(button.Padding.Left + border, button.Padding.Top + border,
                button.ClientSize.Width - button.Padding.Horizontal - border * 2,
                button.ClientSize.Height - button.Padding.Vertical - border * 2);
            if (textBounds.Width <= 0 || textBounds.Height <= 0) return;
            TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.PreserveGraphicsClipping;
            ContentAlignment alignment = button.TextAlign;
            if (alignment == ContentAlignment.TopRight || alignment == ContentAlignment.MiddleRight || alignment == ContentAlignment.BottomRight) flags |= TextFormatFlags.Right;
            else if (alignment != ContentAlignment.TopLeft && alignment != ContentAlignment.MiddleLeft && alignment != ContentAlignment.BottomLeft) flags |= TextFormatFlags.HorizontalCenter;
            if (alignment == ContentAlignment.BottomLeft || alignment == ContentAlignment.BottomCenter || alignment == ContentAlignment.BottomRight) flags |= TextFormatFlags.Bottom;
            else if (alignment != ContentAlignment.TopLeft && alignment != ContentAlignment.TopCenter && alignment != ContentAlignment.TopRight) flags |= TextFormatFlags.VerticalCenter;
            flags |= button.UseMnemonic ? TextFormatFlags.HidePrefix : TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(e.Graphics, button.Text, button.Font, textBounds, button.ForeColor, flags);
        }

        private void CellColors(DataGridViewCellStyle style, Color background, Color foreground)
        {
            style.BackColor = background;
            style.ForeColor = foreground;
            style.SelectionBackColor = Selection;
            style.SelectionForeColor = SelectionText;
        }

        private void ApplyItem(ToolStripItem item, HashSet<Control> seen)
        {
            if (item == null || item.IsDisposed) return;
            item.BackColor = Surface;
            item.ForeColor = item.Enabled ? SemanticText(TagOf(item.Tag)) : Muted;
            ToolStripControlHost host = item as ToolStripControlHost;
            if (host != null) ApplyControl(host.Control, seen);
            ToolStripDropDownItem dropdown = item as ToolStripDropDownItem;
            if (dropdown != null && dropdown.HasDropDownItems) ApplyControl(dropdown.DropDown, seen);
        }

        private static string TagOf(object tag) { return (tag as string ?? "").Trim().ToLowerInvariant(); }
        private Color SemanticText(string tag)
        {
            if (tag == "muted") return Muted;
            if (tag == "brand") return brandText;
            if (tag == "statuserror") return Error;
            if (tag == "status") return Success;
            return Text;
        }

        internal void ApplyTitleBar(Form form)
        {
            if (!form.IsHandleCreated) return;
            try
            {
                int dark = IsDark ? 1 : 0;
                int result = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
                if (result != 0) DwmSetWindowAttribute(form.Handle, 19, ref dark, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private sealed class PaletteRenderer : ToolStripProfessionalRenderer
        {
            private readonly ThemePalette palette;
            public PaletteRenderer(ThemePalette value) : base(new PaletteColorTable(value)) { palette = value; RoundedEdges = false; }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Enabled || (!e.Item.Selected && !e.Item.Pressed)) return;
                float scale = e.Graphics.DpiX / 96f;
                var shape = RectangleF.Inflate(new Rectangle(Point.Empty, e.Item.Size), -2 * scale, -scale);
                RoundedControlShape.Paint(e.Graphics, shape, 5 * scale, palette.Selection, Color.Empty);
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (!e.ToolStrip.IsDropDown) { base.OnRenderToolStripBorder(e); return; }
                float scale = e.Graphics.DpiX / 96f;
                var shape = RectangleF.Inflate(e.ToolStrip.ClientRectangle, -scale, -scale);
                RoundedControlShape.Paint(e.Graphics, shape, 7 * scale, Color.Transparent, palette.Border);
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = !e.Item.Enabled ? palette.Muted : (e.Item.Selected || e.Item.Pressed ? palette.SelectionText : palette.SemanticText(TagOf(e.Item.Tag)));
                base.OnRenderItemText(e);
            }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = !e.Item.Enabled ? palette.Muted : (e.Item.Selected ? palette.SelectionText : palette.Text);
                base.OnRenderArrow(e);
            }
            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
            {
                using (Brush brush = new SolidBrush(palette.Surface)) e.Graphics.FillRectangle(brush, e.AffectedBounds);
            }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                Rectangle bounds = new Rectangle(Point.Empty, e.Item.Size);
                using (Brush brush = new SolidBrush(palette.Surface)) e.Graphics.FillRectangle(brush, bounds);
                using (Pen pen = new Pen(palette.Border))
                {
                    if (e.Vertical) e.Graphics.DrawLine(pen, bounds.Width / 2, 3, bounds.Width / 2, bounds.Height - 4);
                    else e.Graphics.DrawLine(pen, 5, bounds.Height / 2, bounds.Width - 6, bounds.Height / 2);
                }
            }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Rectangle r = e.ImageRectangle;
                using (Brush brush = new SolidBrush(palette.Selection)) e.Graphics.FillRectangle(brush, r);
                using (Pen pen = new Pen(e.Item.Enabled ? palette.SelectionText : palette.Muted, 2))
                {
                    e.Graphics.DrawLines(pen, new Point[] {
                        new Point(r.Left + r.Width / 5, r.Top + r.Height / 2),
                        new Point(r.Left + r.Width * 2 / 5, r.Top + r.Height * 3 / 4),
                        new Point(r.Left + r.Width * 4 / 5, r.Top + r.Height / 4) });
                }
            }
        }

        private sealed class PaletteColorTable : ProfessionalColorTable
        {
            private readonly ThemePalette p;
            public PaletteColorTable(ThemePalette palette) { p = palette; UseSystemColors = false; }
            public override Color MenuBorder { get { return p.Border; } }
            public override Color ToolStripBorder { get { return p.Border; } }
            public override Color MenuItemBorder { get { return p.Border; } }
            public override Color MenuItemSelected { get { return p.Selection; } }
            public override Color MenuItemSelectedGradientBegin { get { return p.Selection; } }
            public override Color MenuItemSelectedGradientEnd { get { return p.Selection; } }
            public override Color MenuItemPressedGradientBegin { get { return p.Selection; } }
            public override Color MenuItemPressedGradientMiddle { get { return p.Selection; } }
            public override Color MenuItemPressedGradientEnd { get { return p.Selection; } }
            public override Color MenuStripGradientBegin { get { return p.Surface; } }
            public override Color MenuStripGradientEnd { get { return p.Surface; } }
            public override Color ToolStripDropDownBackground { get { return p.Surface; } }
            public override Color ToolStripGradientBegin { get { return p.Surface; } }
            public override Color ToolStripGradientMiddle { get { return p.Surface; } }
            public override Color ToolStripGradientEnd { get { return p.Surface; } }
            public override Color ImageMarginGradientBegin { get { return p.Surface; } }
            public override Color ImageMarginGradientMiddle { get { return p.Surface; } }
            public override Color ImageMarginGradientEnd { get { return p.Surface; } }
            public override Color ImageMarginRevealedGradientBegin { get { return p.Surface; } }
            public override Color ImageMarginRevealedGradientMiddle { get { return p.Surface; } }
            public override Color ImageMarginRevealedGradientEnd { get { return p.Surface; } }
            public override Color SeparatorDark { get { return p.Border; } }
            public override Color SeparatorLight { get { return p.Border; } }
            public override Color GripDark { get { return p.Border; } }
            public override Color GripLight { get { return p.Surface; } }
            public override Color CheckBackground { get { return p.Selection; } }
            public override Color CheckPressedBackground { get { return p.Selection; } }
            public override Color CheckSelectedBackground { get { return p.Selection; } }
            public override Color ButtonSelectedBorder { get { return p.Border; } }
            public override Color ButtonPressedBorder { get { return p.Border; } }
            public override Color ButtonSelectedGradientBegin { get { return p.Selection; } }
            public override Color ButtonSelectedGradientMiddle { get { return p.Selection; } }
            public override Color ButtonSelectedGradientEnd { get { return p.Selection; } }
            public override Color ButtonPressedGradientBegin { get { return p.Selection; } }
            public override Color ButtonPressedGradientMiddle { get { return p.Selection; } }
            public override Color ButtonPressedGradientEnd { get { return p.Selection; } }
            public override Color ButtonCheckedGradientBegin { get { return p.Selection; } }
            public override Color ButtonCheckedGradientMiddle { get { return p.Selection; } }
            public override Color ButtonCheckedGradientEnd { get { return p.Selection; } }
            public override Color StatusStripGradientBegin { get { return p.Surface; } }
            public override Color StatusStripGradientEnd { get { return p.Surface; } }
            public override Color ToolStripContentPanelGradientBegin { get { return p.Surface; } }
            public override Color ToolStripContentPanelGradientEnd { get { return p.Surface; } }
            public override Color ToolStripPanelGradientBegin { get { return p.Surface; } }
            public override Color ToolStripPanelGradientEnd { get { return p.Surface; } }
            public override Color OverflowButtonGradientBegin { get { return p.Selection; } }
            public override Color OverflowButtonGradientMiddle { get { return p.Selection; } }
            public override Color OverflowButtonGradientEnd { get { return p.Selection; } }
        }
    }
}
