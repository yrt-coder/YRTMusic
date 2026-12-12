using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class LiveSearchPlayback
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static string phase;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 3) return 2;
        string evidence = args[0];
        int provider = args[1] == "YouTube" ? 1 : 0;
        string data = Path.Combine(evidence, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"),
            Json.Serialize(new { Language = "en", Volume = 0, MinimizeOnClose = false,
                CacheDirectory = Path.Combine(evidence, "Cache") }));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        object measurement = null;
        Exception failure = null;
        using (var form = new MainForm(data, Path.Combine(evidence, "Downloads")))
        {
            typeof(MainForm).GetField("homeLiveLoaded", Hidden).SetValue(form, true);
            form.Shown += async delegate
            {
                try { measurement = await Observe(form, provider, args[2]); }
                catch (Exception error) { failure = error.GetBaseException(); }
                finally { Invoke(form, "RequestExit"); }
            };
            Application.Run(form);
        }
        bool passed = failure == null && measurement != null;
        File.WriteAllText(Path.Combine(evidence, "LiveSearchPlayback.json"),
            Json.Serialize(new { passed, provider = args[1], query = args[2], phase, measurement,
                failureType = failure == null ? null : failure.GetType().Name }));
        return passed ? 0 : 1;
    }

    private static async Task<object> Observe(MainForm form, int provider, string query)
    {
        phase = "online-search";
        await WaitFor(() => !Field<bool>(form, "libraryOperation"), 8000);
        form.Controls.Find("SidebarSearch", true).OfType<Button>().Single().PerformClick();
        Field<ComboBox>(form, "searchSource").SelectedIndex = provider;
        Field<TextBoxBase>(form, "keyword").Text = query;
        DataGridView grid = Field<DataGridView>(form, "results");
        var sw = Stopwatch.StartNew();
        Task search = (Task)Invoke(form, "SearchKeywordAsync");
        await WaitFor(() => grid.RowCount > 0 || search.IsCompleted, 50000);
        if (grid.RowCount == 0) throw new InvalidOperationException("The provider returned no playable result.");
        double firstResultMs = sw.Elapsed.TotalMilliseconds;
        if (await Task.WhenAny(search, Task.Delay(50000)) != search)
            throw new TimeoutException("Search did not settle");
        await search;

        phase = "cold-playback";
        OnlinePlayer player = Field<OnlinePlayer>(form, "player");
        double coldMs = await Play(form, grid, player, 0, 65000);
        phase = "rapid-switch";
        double nextMs = -1;
        if (grid.RowCount > 1)
        {
            Invoke(form, "StopPreview");
            ClickRow(grid, 1);
            var intended = Field<MusicItem>(form, "currentTrack");
            if (intended == null) throw new InvalidOperationException("Second search result not selected");
            Invoke(form, "StopPreview");
            nextMs = await Play(form, grid, player, 0, 65000);
            if (Object.ReferenceEquals(intended, Field<MusicItem>(form, "currentTrack")))
                throw new InvalidOperationException("A cancelled playback overtook the selected track");
        }
        phase = "verified";
        return new { resultCount = grid.RowCount, firstResultMs, coldFirstProgressMs = coldMs,
            rapidSwitchFirstProgressMs = nextMs, progressSeconds = player.Current.PositionSeconds };
    }

    private static async Task<double> Play(MainForm form, DataGridView grid, OnlinePlayer player, int row, int timeoutMs)
    {
        long generation = player.Current.Generation;
        var sw = Stopwatch.StartNew();
        ClickRow(grid, row);
        var intended = Field<MusicItem>(form, "currentTrack");
        if (intended == null) throw new InvalidOperationException("Search playback was not requested");
        await WaitFor(() =>
        {
            PlaybackSnapshot now = player.Current;
            return Object.ReferenceEquals(intended, Field<MusicItem>(form, "currentTrack")) &&
                now.Generation != generation && now.State == "Playing" && now.PositionSeconds > .15;
        }, timeoutMs);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static void ClickRow(DataGridView grid, int row)
    {
        grid.CurrentCell = grid.Rows[row].Cells["Title"];
        typeof(DataGridView).GetMethod("OnKeyDown", Hidden).Invoke(grid, new object[] { new KeyEventArgs(Keys.Enter) });
    }

    private static T Field<T>(MainForm form, string name)
    { return (T)typeof(MainForm).GetField(name, Hidden).GetValue(form); }

    private static object Invoke(MainForm form, string name)
    { return typeof(MainForm).GetMethod(name, Hidden).Invoke(form, null); }

    private static async Task WaitFor(Func<bool> test, int milliseconds)
    {
        var sw = Stopwatch.StartNew();
        while (!test())
        {
            if (sw.ElapsedMilliseconds > milliseconds) throw new TimeoutException();
            await Task.Delay(45);
        }
    }
}
