using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static partial class SettingsVisualAcceptance
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
    private static readonly List<object> Screens = new List<object>();
    private static readonly List<object> Checks = new List<object>();
    private static readonly List<string> Failures = new List<string>();
    private static string evidence;
    private static Exception error;

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr device, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        evidence = args[0];
        string application = typeof(MainForm).Assembly.Location;
        string before = Hash(application);
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Run("zh-CN", "Light", 14, false);
            Run("en", "Dark", 16, true);
            Run("zh-TW", "Light", 12, true);
            Run("zh-CN", "Dark", 12, true);
        }
        catch (Exception failure) { error = failure; }
        string after = Hash(application);
        bool passed = error == null && Failures.Count == 0 && before == after;
        File.WriteAllText(Path.Combine(evidence, "SettingsVisualAcceptance.json"), Json.Serialize(new
        {
            applicationSha256 = before,
            applicationSha256After = after,
            passed,
            executionScope = "ActualWindowsHost",
            error = error == null ? null : error.ToString(),
            checks = Checks,
            failures = Failures,
            screenshots = Screens,
            transitions = SettingsTransitions,
            wheelSamples = WheelSamples,
            nativeThumbRanges = NativeThumbRanges,
            scope = "Native WinForms windows from the exact executable on a private Windows desktop. Standard and minimum-width fixtures, captured with PrintWindow after layout. Normal application preferences and browsing data are not used."
        }));
        return passed ? 0 : 1;
    }

    private static void Run(string language, string theme, int points, bool narrow)
    {
        string data = Path.Combine(evidence, language + "-" + theme + "-Data");
        Directory.CreateDirectory(data);
        string settings = Path.Combine(data, "settings.json");
        File.WriteAllText(settings, Json.Serialize(new
        {
            Language = language, ReadingPoints = points, ThemeMode = theme,
            CacheDirectory = Path.Combine(data, "Cache"), Volume = 0, MinimizeOnClose = false
        }));
        using (var form = new MainForm(data, Path.Combine(data, "Downloads")))
        {
            typeof(MainForm).GetField("homeLiveLoaded", Private).SetValue(form, true);
            form.Shown += async delegate
            {
                try
                {
                    form.Location = new Point(18, 18);
                    if (narrow) form.Size = form.MinimumSize;
                    await Task.Delay(110);
                    await CheckSettings(form, language + "-" + theme, narrow);
                }
                catch (Exception failure) { if (error == null) error = failure; }
                finally { Invoke(form, "RequestExit"); }
            };
            Application.Run(form);
        }
        if (error != null) throw error;
        var stored = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(settings));
        Check(language + " retains the committed download format after exit",
            String.Equals(Convert.ToString(stored["YouTubeDownloadFormat"]), "FLAC", StringComparison.OrdinalIgnoreCase));
        Check(language + " stores the theme and font size set in General",
            Convert.ToString(stored["ThemeMode"]) == "Dark" && Convert.ToInt32(stored["ReadingPoints"]) == 14);
    }

    private static async Task CheckSettings(MainForm form, string scenario, bool narrow)
    {
        bool dark = scenario.EndsWith("-Dark", StringComparison.Ordinal);
        var pane = Named<Control>(form, "SettingsPage");
        await MeasureSettingsTransition(form, Named<Button>(form, "SidebarSettings"), scenario + "-Open", dark, delegate
        {
            var ready = pane.Controls.Find("SettingsSectionGeneral", true).SingleOrDefault();
            Check(scenario + " first opens the selected section before creating other section controls",
                ready != null && ready.Visible && ready.Controls.Count > 0 &&
                !pane.Controls.Find("SettingsSectionFiles", true).Any(control => control.Controls.Count > 0));
        });
        var page = Named<Control>(form, "SettingsPage");
        var tabs = Named<FlowLayoutPanel>(form, "SettingsTabs");
        var viewport = Named<ScrollableControl>(form, "SettingsScroll");
        string[] sections = { "General", "Files", "Lyrics", "Keys", "Effects", "Network", "Audio" };
        Check(scenario + " has exactly the seven ordered categories and no global ellipsis", page.Visible &&
            tabs.Controls.Cast<Control>().Select(tab => tab.Name).SequenceEqual(sections.Select(section => "SettingsTab" + section)) &&
            Descendants(form).All(control => control.Name != "ApplicationMenu"));
        if (tabs.Controls.Count != sections.Length) return;
        Rectangle tabBounds = tabs.RectangleToScreen(tabs.ClientRectangle);
        double scale = GetDpiForWindow(form.Handle) / 96d;
        Check(scenario + " has keyboard-accessible tabs inside the fixed header",
            tabs.Controls.Cast<Control>().All(tab => tab.TabStop && tab.FullyInside(tabs) &&
                !String.IsNullOrWhiteSpace(tab.AccessibleName)));

        foreach (string section in sections)
        {
            Button tab = Named<Button>(form, "SettingsTab" + section);
            if (section == "Files") await MeasureSettingsTransition(form, tab, scenario + "-To-Files", dark);
            else tab.PerformClick();
            await Task.Delay(75);
            var fields = Named<Control>(form, "SettingsSection" + section);
            Rectangle sectionRect = viewport.RectangleToClient(fields.RectangleToScreen(fields.ClientRectangle));
            bool last = section == "Audio";
            Check(scenario + " " + section + " anchors to a visible heading with a fixed header",
                fields.Visible && sectionRect.Top >= -3 && (last || sectionRect.Top <= 5) &&
                sectionRect.Top < viewport.ClientSize.Height && tabBounds == tabs.RectangleToScreen(tabs.ClientRectangle));
            Check(scenario + " " + section + " is selected without horizontal overflow",
                SettingsHighlight(form) == section && !viewport.HorizontalScroll.Visible && fields.Width <= 870 * scale);
            Check(scenario + " " + section + " keeps native selectors inside their rows",
                Descendants(fields).OfType<ComboBox>().All(choice => choice.FullyInside(choice.Parent)));
            Capture(form, scenario + "-" + section, narrow, dark);
        }

        var files = Named<Control>(form, "SettingsSectionFiles");
        var general = Named<Control>(form, "SettingsSectionGeneral");
        Check(scenario + " groups appearance, actions, about and startup in General",
            new[] { "SettingsAppearanceGroup", "SettingsCommonActions", "SettingsProductGroup", "SettingsReleaseGroup",
                "SettingsStartupGroup", "SettingsWindowGroup", "SettingsDiagnosticsGroup", "SettingsPreferDownloadedAudio" }
                .All(name => general.Controls.Find(name, true).Length == 1));
        Check(scenario + " retains updates and version controls in General",
            Named<CheckBox>(general, "SettingsAutoUpdate").Checked &&
            Named<Button>(general, "SettingsCheckRelease").Enabled &&
            Named<Label>(general, "SettingsCurrentVersion").Text == typeof(MainForm).Assembly.GetName().Version.ToString(3));
        const string releaseKey = "YRT_RELEASE_QA_DATE";
        string verifiedDate = Environment.GetEnvironmentVariable(releaseKey);
        if (!String.IsNullOrEmpty(verifiedDate))
        {
            DateTime date = DateTime.ParseExact(verifiedDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            string embeddedDate = (string)typeof(MainForm).Assembly.GetType("YrtMusic.ReleaseHistory")
                .GetProperty("CurrentFormalDate", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null, null);
            string expectedDate = scenario.StartsWith("en-", StringComparison.Ordinal)
                ? date.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-US"))
                : date.ToString("yyyy年M月d日", System.Globalization.CultureInfo.InvariantCulture);
            Label formalDate = Named<Label>(general, "SettingsFormalRelease");
            viewport.ScrollControlIntoView(formalDate);
            Check(scenario + " displays the verified official date in About",
                embeddedDate == verifiedDate && formalDate.Text == expectedDate && formalDate.FullyInside(viewport));
            Capture(form, scenario + "-About-Release-Date", narrow, dark);
        }
        else if (typeof(MainForm).Assembly.GetName().Version.ToString(3) == "1.4.1")
        {
            string embeddedDate = (string)typeof(MainForm).Assembly.GetType("YrtMusic.ReleaseHistory")
                .GetProperty("CurrentFormalDate", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null, null);
            string expected = scenario.StartsWith("en-", StringComparison.Ordinal) ? "Not yet formally published" :
                scenario.StartsWith("zh-TW", StringComparison.Ordinal) ? "尚未正式發布" : "尚未正式发布";
            Label formalDate = Named<Label>(general, "SettingsFormalRelease");
            viewport.ScrollControlIntoView(formalDate);
            Check(scenario + " displays unpublished status in About",
                String.IsNullOrEmpty(embeddedDate) && formalDate.Text == expected && formalDate.FullyInside(viewport));
            Capture(form, scenario + "-About-Pending", narrow, dark);
        }
        Check(scenario + " groups download actions, paths, encoding and recycle retention under Files",
            new[] { "SettingsDownloadFormat", "SettingsAudioFolder", "SettingsLyricsFolder", "SettingsDownloadActions",
                "InlineCachePath", "InlineCacheApply", "InlineCacheOpen", "InlineCacheClear", "SettingsRecycleRetention",
                "SettingsDownloadGrouping", "SettingsDownloadNaming", "SettingsDownloadSidecarLyrics",
                "SettingsDownloadSidecarArtwork" }.All(name => files.Controls.Find(name, true).Length == 1));
        Check(scenario + " leaves usable room for each folder path",
            new[] { "SettingsAudioFolder", "SettingsLyricsFolder", "InlineCachePath" }
                .All(name => Named<TextBox>(files, name).Width >= 125 * scale));

        Named<Button>(form, "SettingsTabFiles").PerformClick();
        var format = Named<ComboBox>(files, "SettingsDownloadFormat");
        Commit(format, format.Items.IndexOf("MP3"));
        var mode = Named<ComboBox>(files, "SettingsMp3Mode");
        var cbr = Named<ComboBox>(files, "SettingsMp3Cbr");
        var vbr = Named<ComboBox>(files, "SettingsMp3Vbr");
        var tags = Named<ComboBox>(files, "SettingsMp3Tags");
        Commit(mode, 1);
        Check(scenario + " enables only the applicable constant bitrate selection", cbr.Enabled && !vbr.Enabled);
        Commit(mode, 2);
        Commit(vbr, 3);
        Commit(tags, 2);
        Check(scenario + " enables only variable bitrate and keeps tag controls available",
            !cbr.Enabled && vbr.Enabled && tags.Enabled);
        var hint = Named<Label>(files, "SettingsMp3TagsHint");
        Point hintLocation = hint.PointToScreen(Point.Empty);
        Point tagLocation = tags.PointToScreen(Point.Empty);
        Check(scenario + " displays a smaller readable explanatory note below the related control",
            hintLocation.X == tagLocation.X && hintLocation.Y >= tagLocation.Y + tags.Height &&
            hint.Font.Size < tags.Font.Size && ContrastRatio(hint.ForeColor, hint.BackColor.A == 0 ? hint.Parent.BackColor : hint.BackColor) >= 4.5);
        viewport.ScrollControlIntoView(hint);
        Capture(form, scenario + "-MP3", narrow, dark);
        Commit(format, format.Items.IndexOf("FLAC"));
        Check(scenario + " other formats disable MP3 controls and preserve the explanatory note",
            !mode.Enabled && !cbr.Enabled && !vbr.Enabled && !tags.Enabled && hint.Enabled);

        await CheckSettingsScroll(form, viewport, scenario, narrow);
        var back = Named<Button>(form, "WorkspaceBack");
        var forward = Named<Button>(form, "WorkspaceForward");
        Named<Button>(form, "SettingsTabGeneral").PerformClick();
        Named<Button>(form, "SettingsTabFiles").PerformClick();
        int history = WorkspaceHistoryLength(form);
        SendMessage(viewport.Handle, 0x0115, new IntPtr(7), IntPtr.Zero);
        Check(scenario + " ordinary native scrolling highlights Audio without adding history",
            SettingsHighlight(form) == "Audio" && WorkspaceHistoryLength(form) == history);
        back.PerformClick();
        Check(scenario + " Back restores the explicitly selected General anchor",
            SettingsHighlight(form) == "General" && viewport.AutoScrollPosition.Y == 0);
        forward.PerformClick();
        Check(scenario + " Forward restores Files rather than the scroll-derived category",
            SettingsHighlight(form) == "Files" && viewport.AutoScrollPosition.Y < 0);
        Check(scenario + " keeps the same live encoding control when switching anchors",
            ReferenceEquals(format, Named<ComboBox>(form, "SettingsDownloadFormat")));
        Named<Button>(form, "SidebarSearch").PerformClick();
        var trayVolume = typeof(MainForm).GetField("playbackVolume", Private).GetValue(form);
        trayVolume.GetType().GetProperty("Value").SetValue(trayVolume, 24, null);
        string savedBeforeOpen = File.ReadAllText(Path.Combine(evidence, scenario + "-Data", "settings.json"));
        Named<Button>(form, "SidebarSettings").PerformClick();
        Check(scenario + " restores the selected category and reuses controls after closing Settings",
            SettingsHighlight(form) == "Files" && ReferenceEquals(format, Named<ComboBox>(form, "SettingsDownloadFormat")));
        Check(scenario + " refreshes a setting altered outside Settings without saving",
            Named<TrackBar>(form, "SettingsPlaybackVolume").Value == 24 &&
            File.ReadAllText(Path.Combine(evidence, scenario + "-Data", "settings.json")) == savedBeforeOpen);
        CheckSidebarScroll(form, scenario);
        var cacheAction = Named<Button>(files, "InlineCacheApply");
        viewport.ScrollControlIntoView(cacheAction);
        Check(scenario + " can scroll to the existing Apply action", cacheAction.FullyInside(viewport));
        var lastChoice = Named<ComboBox>(files, "SettingsRecycleRetention");
        viewport.ScrollControlIntoView(lastChoice);
        Check(scenario + " recycle retention can be reached by scrolling", lastChoice.FullyInside(viewport));

        var theme = Named<ComboBox>(general, "SettingsTheme");
        viewport.ScrollControlIntoView(theme);
        if (theme.SelectedIndex != 2) Commit(theme, 2);
        var readingSize = Named<ComboBox>(form, "SettingsFontSize");
        if (readingSize.SelectedIndex != 1) Commit(readingSize, 1);
        Check(scenario + " keeps theme and font size operable inside General",
            Named<ComboBox>(form, "SettingsTheme").SelectedIndex == 2 &&
            Named<ComboBox>(form, "SettingsFontSize").SelectedIndex == 1);
    }

    private static string SettingsHighlight(MainForm form)
    {
        return typeof(MainForm).GetField("settingsHighlightedSection", Private).GetValue(form).ToString();
    }

    private static int WorkspaceHistoryLength(MainForm form)
    {
        return ((System.Collections.ICollection)typeof(MainForm).GetField("workspaceHistory", Private).GetValue(form)).Count;
    }

    private static double ContrastRatio(Color first, Color second)
    {
        Func<int, double> linear = value =>
        {
            double unit = value / 255d;
            return unit <= .04045 ? unit / 12.92 : Math.Pow((unit + .055) / 1.055, 2.4);
        };
        Func<Color, double> luminance = value => .2126 * linear(value.R) + .7152 * linear(value.G) + .0722 * linear(value.B);
        double a = luminance(first), b = luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static void Commit(ComboBox choice, int index)
    {
        choice.SelectedIndex = index;
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", Private).Invoke(choice, new object[] { EventArgs.Empty });
    }

    private static void Capture(MainForm form, string name, bool narrow, bool dark)
    {
        string filename = name + ".png";
        using (var image = new Bitmap(form.Width, form.Height))
        using (var graphics = Graphics.FromImage(image))
        {
            IntPtr dc = graphics.GetHdc();
            bool captured;
            try { captured = PrintWindow(form.Handle, dc, 2) || PrintWindow(form.Handle, dc, 0); }
            finally { graphics.ReleaseHdc(dc); }
            if (!captured) throw new InvalidOperationException("Native capture failed for " + name);
            image.Save(Path.Combine(evidence, filename), ImageFormat.Png);
            if (dark) CheckDarkSelectorPixels(form, image, name);
            CheckSettingsRailPixels(form, image, name, dark);
        }
        var fields = Named<Control>(form, "SettingsFields");
        var viewport = fields.Parent;
        Control page = Named<Control>(form, "SettingsPage");
        var controls = Descendants(page).Where(child => child.Visible).Select(child =>
        {
            Rectangle bounds = form.RectangleToClient(child.Parent.RectangleToScreen(child.Bounds));
            int textWidth = child is Label || child is Button ? TextRenderer.MeasureText(child.Text, child.Font).Width : 0;
            return new
            {
                child.Name, type = child.GetType().Name, text = child is TextBox ? "[fixture folder]" : child.Text,
                bounds.X, bounds.Y, bounds.Width, bounds.Height, textWidth,
                widthFromParent = child.Parent.ClientSize.Width, heightFromParent = child.Parent.ClientSize.Height
            };
        }).ToArray();
        Screens.Add(new
        {
            screenshot = filename, dpi = GetDpiForWindow(form.Handle),
            narrow, width = form.Width, height = form.Height,
            workspaceWidth = page.Width, workspaceHeight = page.Height,
            settingsWidth = fields.Width, viewportWidth = viewport.ClientSize.Width, controls
        });
    }

    private static void CheckDarkSelectorPixels(MainForm form, Bitmap image, string name)
    {
        var fields = Named<Control>(form, "SettingsFields");
        var settings = Named<Control>(form, "SettingsPage");
        var viewport = settings.Controls.Find("SettingsScroll", true).OfType<Control>().FirstOrDefault() ?? fields.Parent;
        foreach (ComboBox choice in Descendants(fields).OfType<ComboBox>().Where(control => control.FullyInside(viewport)))
        {
            Rectangle bounds = choice.RectangleToScreen(choice.ClientRectangle);
            bounds.Offset(-form.Left, -form.Top);
            var arrow = new Rectangle(bounds.Right - 14, bounds.Top + bounds.Height / 5, 6,
                Math.Max(4, bounds.Height / 5));
            if (!new Rectangle(Point.Empty, image.Size).Contains(arrow)) continue;
            int bright = 0;
            for (int y = arrow.Top; y < arrow.Bottom; y++)
            for (int x = arrow.Left; x < arrow.Right; x++)
            {
                Color pixel = image.GetPixel(x, y);
                if (pixel.R >= 190 && pixel.G >= 190 && pixel.B >= 190) bright++;
            }
            Check(name + " " + choice.Name + " avoids a bright native arrow background", bright < arrow.Width * arrow.Height / 4);
        }
    }

    private static bool FullyInside(this Control child, Control ancestor)
    {
        if (!child.Visible) return false;
        var relative = ancestor.RectangleToClient(child.Parent.RectangleToScreen(child.Bounds));
        return ancestor.ClientRectangle.Contains(relative);
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (Control grandchild in Descendants(child)) yield return grandchild;
        }
    }

    private static T Named<T>(Control control, string name) where T : Control
    {
        return control.Controls.Find(name, true).OfType<T>().Single();
    }

    private static void Invoke(MainForm form, string name)
    {
        typeof(MainForm).GetMethod(name, Private).Invoke(form, null);
    }

    private static void Check(string description, bool passed)
    {
        Checks.Add(new { description, passed });
        if (!passed) Failures.Add(description);
    }

    private static string Hash(string file)
    {
        using (var stream = File.OpenRead(file))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
}
