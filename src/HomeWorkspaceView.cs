using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class HomeWorkspaceView : Panel, IMessageFilter
    {
        private readonly Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Name = "HomeScroll" };
        private readonly HomeBanner banner = new HomeBanner();
        private readonly Label heading = new Label { Name = "HomeSourceHeading",
            AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label status = new Label { Name = "HomeStatus", AutoEllipsis = true,
            UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        private readonly HomeButton rankings = new HomeButton { Name = "HomeRankings", HasChevron = true };
        private readonly HomeButton more = new HomeButton { Name = "HomeMore", HasChevron = true };
        private readonly ContextMenuStrip rankingsMenu = new ContextMenuStrip { ShowImageMargin = false };
        private readonly ContextMenuStrip moreMenu = new ContextMenuStrip { ShowImageMargin = false };
        private readonly HomeGroup latest = new HomeGroup("HomeLatestSearches", "Latest searches", PlayerGlyph.Recent,
            Color.FromArgb(7, 94, 79), Color.FromArgb(114, 232, 198), true);
        private readonly HomeGroup popular = new HomeGroup("HomePopularSearches", "Popular searches", PlayerGlyph.Search,
            Color.FromArgb(128, 62, 22), Color.FromArgb(255, 187, 131), false);
        private readonly HomeGroup artists = new HomeGroup("HomeHotArtists", "Hot rankings", PlayerGlyph.Order,
            Color.FromArgb(90, 67, 151), Color.FromArgb(199, 181, 255), false);
        private readonly Dictionary<ToolStripItem, string> menuLabels = new Dictionary<ToolStripItem, string>();
        private readonly List<ToolStripItem> siteRankings = new List<ToolStripItem>();
        private readonly ToolTip tips = new ToolTip();
        private readonly Action<GequhaiHomeLink> openChart;
        private ThemePalette palette;
        private Font headingFont, sectionFont, detailFont;
        private string statusKey;
        private bool layingOut, ready, wheelFilterInstalled;
        private double remainingWheelPixels;
        private GequhaiHomeSnapshot homeSnapshot;

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        internal HomeWorkspaceView(Action<string> search, Action refresh, Action<GequhaiHomeLink> chart)
        {
            openChart = chart;
            Name = "HomeWorkspace";
            Visible = false;
            Dock = DockStyle.Fill;
            banner.Controls.AddRange(new Control[] { heading, rankings, more });
            Controls.Add(scroll);
            scroll.Controls.AddRange(new Control[] { banner, status, latest, popular, artists });
            scroll.SizeChanged += delegate { LayoutHome(); };
            AddMenu(rankingsMenu, "HomeRankPopular", "Popular searches", delegate { ShowSection(popular); });
            AddMenu(rankingsMenu, "HomeRankArtists", "Hot artists", delegate
            {
                if (homeSnapshot != null && artists.CustomTitle != null)
                {
                    RestoreArtists();
                    artists.RefreshAppearance(palette, sectionFont, detailFont);
                    LayoutHome();
                }
                ShowSection(artists);
            });
            AddMenu(moreMenu, "HomeMoreLatest", "Latest searches", delegate { ShowSection(latest); });
            AddMenu(moreMenu, "HomeMoreRefresh", "Refresh home", refresh);
            AttachMenu(rankings, rankingsMenu);
            AttachMenu(more, moreMenu);
            foreach (HomeGroup group in new[] { latest, popular, artists }) group.Search = search;
            ready = true;
            SetStatus("Loading");
        }

        private void AddMenu(ContextMenuStrip menu, string name, string label, Action action)
        {
            var item = new ToolStripMenuItem { Name = name };
            item.Click += delegate { action(); };
            menu.Items.Add(item);
            menuLabels.Add(item, label);
        }

        private static void AttachMenu(HomeButton button, ContextMenuStrip menu)
        {
            button.ContextMenuStrip = menu;
            button.Click += delegate { menu.Show(button, new Point(button.Width, button.Height), ToolStripDropDownDirection.BelowLeft); };
        }

        private void ShowSection(HomeGroup group)
        {
            if (group.FirstEntry != null) group.FirstEntry.Focus();
            scroll.ScrollControlIntoView(group);
        }

        internal void SetStatus(string key)
        {
            if (statusKey == key) return;
            UpdateStatus(key);
            LayoutHome();
        }

        private void UpdateStatus(string key)
        {
            statusKey = key;
            status.Text = I18n.T(statusKey);
        }

        internal void SetSnapshot(GequhaiHomeSnapshot snapshot)
        {
            homeSnapshot = snapshot;
            latest.CustomTitle = null;
            popular.CustomTitle = null;
            latest.SetEntries(snapshot.LatestSearches, tips);
            popular.SetEntries(snapshot.PopularSearches, tips);
            RestoreArtists();
            SetRankings(snapshot.Rankings);
            ApplyGroupsAppearance();
            UpdateStatus(null);
            LayoutHome();
        }

        internal void ShowSearchSuggestions()
        {
            latest.CustomTitle = "Home search suggestions";
            popular.CustomTitle = "Suggested songs";
            artists.CustomTitle = "Suggested artists";
            latest.SetEntries(SearchEntries("华语流行", "粤语经典", "日语流行", "欧美流行", "电影原声", "钢琴", "爵士", "轻音乐"), tips);
            popular.SetEntries(SearchEntries("光辉岁月", "海阔天空", "喜欢你", "稻香", "青花瓷", "千里之外",
                "十年", "富士山下", "后来", "遇见", "泡沫", "唯一", "Lemon", "First Love", "Unstoppable",
                "Rolling in the Deep", "A Thousand Years", "Viva La Vida"), tips);
            artists.SetEntries(SearchEntries("Beyond", "周杰伦", "陈奕迅", "邓紫棋", "林俊杰", "孙燕姿", "王菲",
                "张学友", "五月天", "梁静茹", "李宗盛", "米津玄師", "宇多田ヒカル", "YOASOBI", "Sia",
                "Adele", "Taylor Swift", "Coldplay"), tips);
            ApplyGroupsAppearance();
            UpdateStatus("Search suggestions are ready. Loading online discovery…");
            LayoutHome();
        }

        private static IEnumerable<GequhaiHomeEntry> SearchEntries(params string[] terms)
        { return terms.Select(term => new GequhaiHomeEntry(term, term, null)); }

        private void RestoreArtists()
        {
            artists.CustomTitle = null;
            artists.SetEntries(homeSnapshot.HotArtists, tips);
        }

        private void SetRankings(IEnumerable<GequhaiHomeLink> links)
        {
            foreach (ToolStripItem item in siteRankings) item.Dispose();
            siteRankings.Clear();
            foreach (GequhaiHomeLink link in links)
            {
                // The native artist summary is already a menu destination.
                if (link.Uri.AbsolutePath == "/singer") continue;
                var item = new ToolStripMenuItem(link.Label);
                item.Click += delegate { openChart(link); };
                siteRankings.Add(item);
                rankingsMenu.Items.Add(item);
            }
        }

        internal void SetChart(GequhaiHomeChart chart)
        {
            artists.CustomTitle = chart.Title;
            artists.SetEntries(chart.Entries, tips);
            artists.RefreshAppearance(palette, sectionFont, detailFont);
            UpdateStatus(null);
            LayoutHome();
            ShowSection(artists);
        }

        internal void RefreshAppearance(ThemePalette theme, Font reading)
        {
            palette = theme;
            Font oldHeading = null, oldSection = null, oldDetail = null;
            if (headingFont == null || !String.Equals(headingFont.Name, reading.Name, StringComparison.Ordinal) ||
                Math.Abs(detailFont.SizeInPoints - Math.Max(9, reading.SizeInPoints - 2)) > 0.1)
            {
                oldHeading = headingFont;
                oldSection = sectionFont;
                oldDetail = detailFont;
                headingFont = new Font(reading.FontFamily, Math.Max(22, reading.SizeInPoints + 9), FontStyle.Bold);
                sectionFont = new Font(reading.FontFamily, Math.Max(12, reading.SizeInPoints), FontStyle.Bold);
                detailFont = new Font(reading.FontFamily, Math.Max(9, reading.SizeInPoints - 2));
                heading.Font = headingFont;
                status.Font = rankings.Font = more.Font = detailFont;
            }

            BackColor = scroll.BackColor = palette.Background;
            status.ForeColor = palette.Muted;
            banner.SetPalette(palette);
            heading.Text = I18n.T("YRT Music");
            heading.BackColor = Color.Transparent;
            heading.ForeColor = banner.Ink;
            rankings.UpdatePalette(palette);
            more.UpdatePalette(palette);
            rankings.Text = I18n.T("Rankings");
            more.Text = I18n.T("More");
            status.Text = I18n.T(statusKey);
            foreach (KeyValuePair<ToolStripItem, string> item in menuLabels) item.Key.Text = I18n.T(item.Value);
            palette.Apply(rankingsMenu);
            palette.Apply(moreMenu);
            ApplyGroupsAppearance();
            if (oldDetail != null) { oldHeading.Dispose(); oldSection.Dispose(); oldDetail.Dispose(); }
            LayoutHome();
        }

        private void ApplyGroupsAppearance()
        {
            if (palette == null || sectionFont == null) return;
            foreach (HomeGroup group in new[] { latest, popular, artists })
                group.RefreshAppearance(palette, sectionFont, detailFont);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (wheelFilterInstalled) return;
            Application.AddMessageFilter(this);
            wheelFilterInstalled = true;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            RemoveWheelFilter();
            base.OnHandleDestroyed(e);
        }

        private void RemoveWheelFilter()
        {
            if (!wheelFilterInstalled) return;
            Application.RemoveMessageFilter(this);
            wheelFilterInstalled = false;
            remainingWheelPixels = 0;
        }

        bool IMessageFilter.PreFilterMessage(ref Message message)
        {
            const int mouseWheel = 0x020A;
            const int controlOrShift = 0x000C;
            if (message.Msg != mouseWheel || !Visible || !Enabled || !scroll.IsHandleCreated ||
                !scroll.VerticalScroll.Visible || moreMenu.Visible || rankingsMenu.Visible) return false;

            long keysAndDelta = message.WParam.ToInt64();
            if ((keysAndDelta & controlOrShift) != 0) return false;
            Form owner = FindForm();
            Control target = Control.FromChildHandle(message.HWnd);
            if (owner == null || target == null || target.FindForm() != owner) return false;

            long coordinates = message.LParam.ToInt64();
            var screen = new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16)));
            if (!scroll.ClientRectangle.Contains(scroll.PointToClient(screen))) return false;
            Control hovered = Control.FromChildHandle(WindowFromPoint(screen));
            if (hovered != scroll && (hovered == null || !scroll.Contains(hovered))) return false;

            ScrollFromWheel(unchecked((short)(keysAndDelta >> 16)));
            return true;
        }

        private void ScrollFromWheel(int delta)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines == 0 || delta == 0) return;

            int step = lines < 0 ? scroll.ClientSize.Height : Math.Max(scroll.Font.Height, ScaleToScreen(20)) * lines;
            remainingWheelPixels -= delta * (double)step / 120;
            int pixels = (int)remainingWheelPixels;
            if (pixels == 0) return;
            remainingWheelPixels -= pixels;
            Point position = scroll.AutoScrollPosition;
            ScrollProperties vertical = scroll.VerticalScroll;
            int maximum = Math.Max(0, vertical.Maximum - vertical.LargeChange + 1);
            int requested = -position.Y + pixels;
            int next = Math.Max(0, Math.Min(maximum, requested));
            if (next != requested) remainingWheelPixels = 0;
            if (next != -position.Y) scroll.AutoScrollPosition = new Point(-position.X, next);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            LayoutHome();
        }

        private int ScaleToScreen(int value) { return (int)Math.Round(value * DeviceDpi / 96d); }

        private void LayoutHome()
        {
            if (!ready || layingOut || scroll.ClientSize.Width < ScaleToScreen(140)) return;
            layingOut = true;
            scroll.SuspendLayout();
            try
            {
                Point origin = scroll.AutoScrollPosition;
                int inset = ScaleToScreen(20), gap = ScaleToScreen(14);
                int width = Math.Max(1, ClientSize.Width - 2 * inset - SystemInformation.VerticalScrollBarWidth);
                int x = inset + origin.X, y = ScaleToScreen(8) + origin.Y;
                int headerHeight = Math.Max(ScaleToScreen(100), heading.Font.Height + ScaleToScreen(45));
                banner.SetBounds(x, y, width, headerHeight);
                int inner = ScaleToScreen(19);
                int buttonHeight = Math.Max(ScaleToScreen(32), more.Font.Height + ScaleToScreen(8));
                int moreWidth = MenuButtonWidth(more);
                int rankingsWidth = MenuButtonWidth(rankings);
                int brandWidth = TextRenderer.MeasureText(heading.Text, heading.Font).Width;
                bool bannerOnTwoRows = width < brandWidth + moreWidth + rankingsWidth + 2 * inner + 2 * gap;
                int moreX = width - inner - moreWidth;
                int rankX = moreX - gap / 2 - rankingsWidth;
                int menuY = bannerOnTwoRows ? ScaleToScreen(9) : (headerHeight - buttonHeight) / 2;
                more.SetBounds(moreX, menuY, moreWidth, buttonHeight);
                rankings.SetBounds(rankX, menuY, rankingsWidth, buttonHeight);
                int headingY = bannerOnTwoRows ? menuY + buttonHeight + gap / 2 : 0;
                heading.SetBounds(inner, headingY,
                    Math.Max(1, bannerOnTwoRows ? width - 2 * inner : rankX - inner - gap),
                    headerHeight - headingY);
                int artworkStart = inner + brandWidth + 2 * gap;
                int artworkWidth = rankX - artworkStart - 2 * gap;
                banner.SetArtworkBounds(!bannerOnTwoRows && artworkWidth >= ScaleToScreen(155)
                    ? new Rectangle(artworkStart, headerHeight / 8, artworkWidth, headerHeight * 3 / 4)
                    : Rectangle.Empty);
                y += headerHeight + gap;
                if (!String.IsNullOrEmpty(status.Text))
                {
                    int line = status.Font.Height + ScaleToScreen(9);
                    status.SetBounds(x + ScaleToScreen(4), y, width - ScaleToScreen(4), line);
                    y += line + gap / 2;
                }
                else status.SetBounds(x, y, 0, 0);
                y = LayoutGroup(latest, x, y, width) + gap;
                bool split = width >= ScaleToScreen(590);
                if (split)
                {
                    int half = (width - gap) / 2;
                    int bottom = LayoutGroup(popular, x, y, half);
                    y = Math.Max(bottom, LayoutGroup(artists, x + half + gap, y, width - half - gap));
                    popular.Height = artists.Height = y - popular.Top;
                }
                else
                {
                    y = LayoutGroup(popular, x, y, width) + gap;
                    y = LayoutGroup(artists, x, y, width);
                }
                scroll.AutoScrollMinSize = new Size(0, y - origin.Y + inset);
            }
            finally
            {
                scroll.ResumeLayout(true);
                layingOut = false;
            }
        }

        private int MenuButtonWidth(HomeButton button)
        {
            return TextRenderer.MeasureText(button.Text, button.Font).Width + ScaleToScreen(35);
        }

        private int LayoutGroup(HomeGroup group, int x, int y, int width)
        {
            int height = group.LayoutItems(width, ScaleToScreen(16), ScaleToScreen(7), ScaleToScreen(31));
            group.SetBounds(x, y, width, height);
            return y + height;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) RemoveWheelFilter();
            base.Dispose(disposing);
            if (!disposing) return;
            rankingsMenu.Dispose();
            moreMenu.Dispose();
            tips.Dispose();
            if (headingFont != null) { headingFont.Dispose(); sectionFont.Dispose(); detailFont.Dispose(); }
        }

        private static Color Tint(Color paper, Color color, double strength)
        {
            return Color.FromArgb(
                (int)Math.Round(paper.R + (color.R - paper.R) * strength),
                (int)Math.Round(paper.G + (color.G - paper.G) * strength),
                (int)Math.Round(paper.B + (color.B - paper.B) * strength));
        }

        private static Color Legible(Color ink, Color background)
        {
            if (ThemePalette.ContrastRatio(ink, background) >= 4.5) return ink;
            return ThemePalette.ContrastRatio(Color.Black, background) >= 4.5 ? Color.Black : Color.White;
        }

        private sealed class HomeBanner : Panel
        {
            private Color start, finish, artworkInk;
            private Rectangle artwork;
            internal Color Ink { get; private set; }

            internal HomeBanner()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal void SetPalette(ThemePalette colors)
            {
                start = colors.IsDark ? Color.FromArgb(23, 62, 54) : Color.FromArgb(189, 237, 211);
                finish = colors.IsDark ? Color.FromArgb(34, 45, 65) : Color.FromArgb(221, 236, 252);
                artworkInk = Color.FromArgb(colors.IsDark ? 105 : 85, colors.IsDark
                    ? Color.FromArgb(145, 234, 211) : Color.FromArgb(12, 108, 89));
                if (SystemInformation.HighContrast) start = finish = SystemColors.Window;
                Ink = SystemInformation.HighContrast ? SystemColors.WindowText :
                    colors.IsDark ? Color.FromArgb(225, 247, 237) : Color.FromArgb(15, 66, 49);
                BackColor = start;
                Invalidate();
            }

            internal void SetArtworkBounds(Rectangle bounds)
            {
                if (artwork == bounds) return;
                artwork = bounds;
                Invalidate();
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(Parent == null ? BackColor : Parent.BackColor);
                PaintGradient(e.Graphics);
            }

            internal void PaintBehindButton(Graphics graphics, Point position)
            {
                GraphicsState previous = graphics.Save();
                try
                {
                    graphics.TranslateTransform(-position.X, -position.Y);
                    PaintGradient(graphics);
                }
                finally { graphics.Restore(previous); }
            }

            private void PaintGradient(Graphics graphics)
            {
                if (Width < 2 || Height < 2) return;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = graphics.DpiX / 96f;
                using (GraphicsPath path = PlayerArt.Rounded(ClientRectangle, 13 * scale))
                using (var brush = new LinearGradientBrush(ClientRectangle, start, finish, 15f))
                    graphics.FillPath(brush, path);
                if (artwork.IsEmpty || SystemInformation.HighContrast) return;
                int count = Math.Min(52, Math.Max(13, artwork.Width / Math.Max(1, (int)(7 * scale))));
                using (var pen = new Pen(artworkInk, 1.45f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    for (int index = 0; index < count; index++)
                    {
                        double progress = index / (double)(count - 1);
                        double shape = Math.Sin(Math.PI * progress) *
                            (0.12 + 0.66 * Math.Pow(Math.Sin(2.6 * Math.PI * progress + 0.42), 2));
                        float x = artwork.Left + (float)(artwork.Width * progress);
                        float y = artwork.Top + artwork.Height * 0.5f;
                        float half = Math.Max(scale, (float)(artwork.Height * shape / 2));
                        graphics.DrawLine(pen, x, y - half, x, y + half);
                    }
                }
            }
        }

        private sealed class HomeGroup : Panel
        {
            private readonly string key;
            private readonly bool chips;
            private readonly PlayerGlyph glyph;
            private readonly Color lightAccent, darkAccent;
            private readonly Label title = new Label { UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            private readonly Label empty = new Label { UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            private readonly List<HomeButton> entries = new List<HomeButton>();
            private Color accent, tabFill;
            private Rectangle tabBounds;
            internal Action<string> Search { private get; set; }
            internal string CustomTitle { get; set; }
            internal Control FirstEntry { get { return entries.Count == 0 ? null : entries[0]; } }

            internal HomeGroup(string name, string titleKey, PlayerGlyph sectionGlyph,
                Color light, Color dark, bool displayChips)
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Name = name;
                key = titleKey;
                chips = displayChips;
                glyph = sectionGlyph;
                lightAccent = light;
                darkAccent = dark;
                title.Name = name + "Title";
                Controls.Add(title);
                Controls.Add(empty);
                SizeChanged += delegate { RoundedControlShape.Clip(this, 9); };
                DpiChangedAfterParent += delegate { RoundedControlShape.Clip(this, 9); };
            }

            internal void SetEntries(IEnumerable<GequhaiHomeEntry> rows, ToolTip tips)
            {
                SuspendLayout();
                try
                {
                    foreach (HomeButton button in entries) { tips.SetToolTip(button, null); button.Dispose(); }
                    entries.Clear();
                    foreach (GequhaiHomeEntry row in rows)
                    {
                        var button = new HomeButton { Name = Name + "Entry" + entries.Count, Text = row.Label,
                            Rank = row.Rank, IsChip = chips };
                        if (!String.IsNullOrWhiteSpace(row.Artist)) button.Text = row.Label + "  ·  " + row.Artist;
                        button.AccessibleName = row.Rank.HasValue ? row.Rank.Value + ". " + button.Text : button.Text;
                        button.Click += delegate { Search(row.SearchTerm); };
                        tips.SetToolTip(button, button.Text);
                        entries.Add(button);
                        Controls.Add(button);
                    }
                }
                finally { ResumeLayout(false); }
            }

            internal void RefreshAppearance(ThemePalette palette, Font section, Font detail)
            {
                bool highContrast = SystemInformation.HighContrast;
                Color hue = palette.IsDark ? darkAccent : lightAccent;
                BackColor = highContrast ? SystemColors.Window : Tint(palette.Surface, hue, palette.IsDark ? 0.075 : 0.095);
                tabFill = highContrast ? SystemColors.Window : Tint(BackColor, hue, palette.IsDark ? 0.11 : 0.14);
                accent = highContrast ? SystemColors.WindowText : Legible(hue, tabFill);
                title.Text = I18n.T(CustomTitle ?? key);
                title.Font = section;
                title.BackColor = BackColor;
                title.ForeColor = highContrast ? SystemColors.WindowText : Legible(palette.Text, BackColor);
                empty.Text = I18n.T("No Gequhai entries");
                empty.Font = detail;
                empty.BackColor = BackColor;
                empty.ForeColor = highContrast ? SystemColors.WindowText : Legible(palette.Muted, BackColor);
                foreach (HomeButton entry in entries)
                {
                    entry.Font = detail;
                    entry.UpdatePalette(palette, hue);
                }
                Invalidate();
            }

            internal int LayoutItems(int width, int inset, int gap, int minimumRowHeight)
            {
                int contentWidth = Math.Max(1, width - 2 * inset);
                int titleHeight = Math.Max(title.Font.Height + gap, minimumRowHeight);
                tabBounds = new Rectangle(inset, inset, titleHeight, titleHeight);
                int titleInset = titleHeight + gap + gap / 2;
                title.SetBounds(inset + titleInset, inset, Math.Max(1, contentWidth - titleInset), titleHeight);
                int y = inset + titleHeight + gap;
                empty.Visible = entries.Count == 0;
                if (entries.Count == 0)
                {
                    empty.SetBounds(inset, y, contentWidth, minimumRowHeight);
                    return y + minimumRowHeight + inset;
                }
                int x = inset;
                foreach (HomeButton entry in entries)
                {
                    int height = Math.Max(entry.Font.Height + gap, minimumRowHeight);
                    if (chips)
                    {
                        int itemWidth = Math.Min(contentWidth, TextRenderer.MeasureText(entry.Text, entry.Font).Width + 3 * gap);
                        if (x > inset && x + itemWidth > width - inset)
                        { x = inset; y += height + gap; }
                        entry.SetBounds(x, y, itemWidth, height);
                        x += itemWidth + gap;
                    }
                    else
                    {
                        entry.SetBounds(inset, y, contentWidth, height);
                        y += height + 1;
                    }
                }
                return y + (chips ? entries[0].Height : 0) + inset;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (tabBounds.IsEmpty) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = e.Graphics.DpiX / 96f;
                using (GraphicsPath path = PlayerArt.Rounded(tabBounds, 8 * scale))
                using (var brush = new SolidBrush(tabFill))
                    e.Graphics.FillPath(brush, path);
                PlayerArt.Draw(e.Graphics, glyph, RectangleF.Inflate(tabBounds, -6 * scale, -6 * scale), accent);
            }
        }

        private sealed class HomeButton : Button
        {
            private bool hover;
            private ThemePalette palette;
            private Color tint;
            internal bool HasChevron, IsChip;
            internal int? Rank;

            internal HomeButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                UseMnemonic = false;
                Cursor = Cursors.Hand;
            }

            internal void UpdatePalette(ThemePalette value, Color groupHue = default(Color))
            {
                palette = value;
                tint = groupHue;
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (palette == null || Width < 2 || Height < 2) { base.OnPaint(e); return; }
                float dpi = e.Graphics.DpiX / 96f;
                Color surface = Parent.BackColor;
                bool highContrast = SystemInformation.HighContrast;
                bool themedEntry = !highContrast && !tint.IsEmpty;
                Color fill = highContrast ? (hover ? SystemColors.Highlight : SystemColors.Window) :
                    themedEntry ? Tint(surface, tint, hover ? 0.22 : IsChip ? 0.12 : 0) :
                    hover ? palette.Selection : HasChevron ? palette.Surface : surface;
                Color textInk = highContrast ? (hover ? SystemColors.HighlightText : SystemColors.WindowText) :
                    Legible(palette.Text, fill);
                var bannerParent = Parent as HomeBanner;
                if (bannerParent != null) bannerParent.PaintBehindButton(e.Graphics, Location);
                else e.Graphics.Clear(surface);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(fill))
                using (GraphicsPath path = PlayerArt.Rounded(ClientRectangle, (IsChip || HasChevron ? 13 : 6) * dpi))
                    e.Graphics.FillPath(brush, path);
                int inset = (int)(9 * dpi);
                const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
                Rectangle text = Rectangle.Inflate(ClientRectangle, -inset, 0);
                if (Rank.HasValue)
                {
                    string rank = Rank.Value.ToString("00");
                    const TextFormatFlags rankFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding;
                    int badgeWidth = Math.Max((int)Math.Ceiling(26 * dpi),
                        TextRenderer.MeasureText(e.Graphics, rank, Font, Size.Empty, rankFlags).Width + (int)Math.Ceiling(6 * dpi));
                    int rankWidth = badgeWidth + (int)Math.Round(8 * dpi);
                    Color rankInk = textInk;
                    if (themedEntry && Rank.Value <= 3)
                    {
                        Color rankFill = Tint(fill, tint, 0.14);
                        rankInk = Legible(tint, rankFill);
                        float badgeHeight = Math.Max(Font.Height, 20 * dpi);
                        RectangleF mark = new RectangleF(text.X, (Height - badgeHeight) / 2, badgeWidth, badgeHeight);
                        using (GraphicsPath path = PlayerArt.Rounded(mark, 6 * dpi))
                        using (var brush = new SolidBrush(rankFill))
                            e.Graphics.FillPath(brush, path);
                    }
                    TextRenderer.DrawText(e.Graphics, rank, Font,
                        new Rectangle(text.X, 0, badgeWidth, Height), rankInk, rankFlags);
                    text.X += rankWidth;
                    text.Width -= rankWidth;
                }
                if (HasChevron)
                {
                    float right = Width - 12 * dpi, h = Height / 2f;
                    using (var pen = new Pen(textInk, 1.2f * dpi))
                        e.Graphics.DrawLines(pen, new[] { new PointF(right - 4 * dpi, h - dpi),
                            new PointF(right, h + 3 * dpi), new PointF(right + 4 * dpi, h - dpi) });
                    text.Width -= (int)(13 * dpi);
                }
                if (text.Width > 0)
                    TextRenderer.DrawText(e.Graphics, Text, Font, text, textInk,
                        IsChip ? flags | TextFormatFlags.HorizontalCenter : flags);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -2, -2), textInk, fill);
            }
        }
    }
}
