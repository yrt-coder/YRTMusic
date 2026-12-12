using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private HomeWorkspaceView homeView;
        private GequhaiHomeSnapshot homeSnapshot;
        private CancellationTokenSource homeRequest;
        private bool homeReadCache, homeLiveLoaded;
        private readonly object homeCacheWriteGate = new object();

        private void BuildWorkspaceHome(Panel host)
        {
            homeView = new HomeWorkspaceView(
                async term => await SearchFromWorkspaceHomeAsync(term),
                async () => await RefreshWorkspaceHomeAsync(),
                async link => await ShowWorkspaceHomeChartAsync(link));
            host.Controls.Add(homeView);
        }

        private void ShowWorkspaceHome()
        {
            if (closing || libraryOperation || busy && collecting) return;
            Control content = homeView.Parent;
            content.SuspendLayout();
            try
            {
                HideLyricsDisplay();
                HideSettingsPage();
                libraryPage = "Home";
                localBatchSelection = false;
                UpdateWorkspaceSearchVisibility();
                layout.Visible = false;
                homeView.Visible = true;
                homeView.BringToFront();
                if (playbackQueuePanel != null && playbackQueuePanel.Visible) playbackQueuePanel.BringToFront();
                RefreshWorkspaceNavigation();
                UpdateActions();
            }
            finally { content.ResumeLayout(true); }
            RecordWorkspaceRoute();
            if (Visible && !homeLiveLoaded && homeRequest == null) StartWorkspaceHomeLoad();
        }

        private async void StartWorkspaceHomeLoad()
        {
            if (homeRequest == null && !homeLiveLoaded) await RefreshWorkspaceHomeAsync();
        }

        private void HideWorkspaceHome()
        {
            if (homeView != null) homeView.Visible = false;
            CancelHomeRequest();
        }

        private async Task SearchFromWorkspaceHomeAsync(string term)
        {
            if (closing || busy || libraryOperation || String.IsNullOrWhiteSpace(term)) return;
            ShowLibraryPage("Search");
            searchSource.SelectedIndex = 0;
            keyword.Text = term;
            await SearchKeywordAsync();
        }

        private void ApplyHomeSnapshot(GequhaiHomeSnapshot snapshot)
        {
            homeView.SetSnapshot(snapshot);
            Volatile.Write(ref homeSnapshot, snapshot);
            homeLiveLoaded = true;
        }

        private async Task RefreshWorkspaceHomeAsync()
        {
            string loading = homeSnapshot != null && !homeLiveLoaded ? "Showing last results. Refreshing…" : "Loading";
            await RunWorkspaceHomeRequestAsync(loading, "Gequhai home could not be loaded.", async token =>
            {
                Task<GequhaiHomeSnapshot> live = Task.Run(() => service.LoadGequhaiHomeAsync(token), token);
                if (!homeReadCache && homeSnapshot == null)
                {
                    Task<GequhaiHomeSnapshot> stored = Task.Run(() => HomeSnapshotCache.Read(dataDir));
                    Task first = await Task.WhenAny(stored, live);
                    if (first == stored || live.Status != TaskStatus.RanToCompletion ||
                        !HomeSnapshotCache.HasResults(live.Result))
                    {
                        GequhaiHomeSnapshot cached = await stored;
                        if (!token.IsCancellationRequested && !closing)
                        {
                            homeReadCache = true;
                            if (cached != null)
                            {
                                homeView.SetSnapshot(cached);
                                Volatile.Write(ref homeSnapshot, cached);
                                homeView.SetStatus("Showing last results. Refreshing…");
                            }
                            else homeView.ShowSearchSuggestions();
                        }
                    }
                }
                GequhaiHomeSnapshot snapshot = await live;
                token.ThrowIfCancellationRequested();
                if (!HomeSnapshotCache.HasResults(snapshot))
                    throw new InvalidOperationException("The public Gequhai homepage contains no readable entries.");
                ApplyHomeSnapshot(snapshot);
                await Task.Run(() =>
                {
                    lock (homeCacheWriteGate)
                        if (ReferenceEquals(Volatile.Read(ref homeSnapshot), snapshot))
                            HomeSnapshotCache.Write(dataDir, snapshot);
                });
            }, true);
        }

        private async Task ShowWorkspaceHomeChartAsync(GequhaiHomeLink link)
        {
            await RunWorkspaceHomeRequestAsync("Loading rankings…", "Gequhai rankings could not be loaded.", async token =>
            {
                GequhaiHomeChart chart = await Task.Run(() => service.LoadGequhaiHomeChartAsync(link.Uri, token), token);
                token.ThrowIfCancellationRequested();
                homeView.SetChart(chart);
            });
        }

        private async Task RunWorkspaceHomeRequestAsync(string loadingKey, string failedKey,
            Func<CancellationToken, Task> load, bool keepLastHome = false)
        {
            if (closing || IsDisposed || Disposing || libraryPage != "Home" || SettingsPageVisible) return;
            CancelHomeRequest();
            var request = new CancellationTokenSource();
            homeRequest = request;
            homeView.SetStatus(loadingKey);
            try { await load(request.Token); }
            catch (Exception error)
            {
                if (!request.IsCancellationRequested && !closing && !IsDisposed && !Disposing)
                {
                    System.Diagnostics.Debug.WriteLine(error);
                    homeView.SetStatus(keepLastHome && homeSnapshot != null
                        ? "Showing last results. Refresh unavailable." : failedKey);
                }
            }
            finally
            {
                if (homeRequest == request) homeRequest = null;
                request.Dispose();
            }
        }

        private void CancelHomeRequest()
        {
            CancellationTokenSource active = homeRequest;
            homeRequest = null;
            if (active != null) active.Cancel();
        }
    }

    internal static class HomeTexts
    {
        internal static void Register()
        {
            I18n.Add("Home", "首页", "首頁");
            I18n.Add("Latest searches", "最新搜索", "最新搜尋");
            I18n.Add("Home search suggestions", "快捷搜索", "快速搜尋");
            I18n.Add("Suggested songs", "歌曲推荐", "歌曲推薦");
            I18n.Add("Suggested artists", "歌手推荐", "歌手推薦");
            I18n.Add("Search suggestions are ready. Loading online discovery…", "快捷搜索可用，正在加载在线推荐…", "快速搜尋可用，正在載入線上推薦…");
            I18n.Add("Popular searches", "大家都在搜", "大家都在搜");
            I18n.Add("Hot rankings", "热门排行榜", "熱門排行榜");
            I18n.Add("Hot artists", "热门歌手榜", "熱門歌手榜");
            I18n.Add("Rankings", "排行", "排行");
            I18n.Add("More", "更多", "更多");
            I18n.Add("Refresh home", "刷新首页", "重新整理首頁");
            I18n.Add("Loading", "正在加载", "正在載入");
            I18n.Add("Showing last results. Refreshing…", "显示上次结果，正在刷新…", "顯示上次結果，正在重新整理…");
            I18n.Add("Showing last results. Refresh unavailable.", "刷新暂不可用，保留上次结果。", "暫時無法重新整理，保留上次結果。");
            I18n.Add("Loading rankings…", "正在加载排行…", "正在載入排行…");
            I18n.Add("Gequhai home could not be loaded.", "歌曲海首页暂时无法加载。", "歌曲海首頁暫時無法載入。");
            I18n.Add("Gequhai rankings could not be loaded.", "歌曲海排行暂时无法加载。", "歌曲海排行暫時無法載入。");
            I18n.Add("No Gequhai entries", "暂无条目", "暫無項目");
        }
    }
}
