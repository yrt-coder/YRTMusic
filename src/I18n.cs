using System;
using System.Collections.Generic;
using System.Globalization;

namespace YrtMusic
{
    internal static class I18n
    {
        private sealed class Entry { internal string Simplified; internal string Traditional; }
        private sealed class LocalizedValue
        {
            private readonly string key;
            private readonly object[] values;
            internal LocalizedValue(string text, object[] arguments) { key = text; values = arguments; }
            public override string ToString() { return T(key, values); }
        }
        private static readonly object sync = new object();
        private static readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private static string language = DetectLanguage();

        internal const string HelpTextKey = "How to use\r\n\r\nChoose gequhai, YouTube or an audio link. Search, playback and downloads stay inside YRT Music.\r\n\r\nChoose MP3, FLAC, WAV, M4A, AAC or OGG beside Download. MP3 is the default. Changing format does not improve the source quality.\r\n\r\nSearch results are cached in the background. Downloads use cached audio first and retain it for later playback. Cache files are not encrypted. Choose the cache folder with Browse in Settings.\r\n\r\nCurrent results may temporarily exceed the size limit. Older unused cache is cleaned after leaving those results. Use the playback mode menu to choose shuffle, order, repeat one or repeat playlist. The first launch uses order, and later launches remember your choice. Order stops at the end, while repeat playlist returns to the first song. Switching pages does not replace the active list. The play button uses the selected track while idle and resumes the current track while paused. During playback, background caching starts with the next track.";

        static I18n()
        {
            RegisterUi();
            CoreTexts.Register();
            YouTubeTexts.Register();
            V134Texts.Register();
            V135Texts.Register();
            V1351Texts.Register();
            V1352Texts.Register();
            V140Texts.Register();
            QueueTexts.Register();
            PlaylistTexts.Register();
            LyricsDisplayTexts.Register();
            HomeTexts.Register();
            ExpandedSettingsTexts.Register();
        }

        internal static string Language
        {
            get { lock (sync) return language; }
            set { lock (sync) language = value == "zh-CN" || value == "zh-TW" ? value : "en"; }
        }

        internal static void Add(string key, string simplified, string traditional)
        {
            if (String.IsNullOrEmpty(key)) return;
            lock (sync) entries[key] = new Entry { Simplified = simplified ?? key, Traditional = traditional ?? simplified ?? key };
        }

        internal static string T(string englishKey, params object[] values)
        {
            if (englishKey == null) return "";
            string text = englishKey;
            string current;
            lock (sync)
            {
                current = language;
                Entry entry;
                if (current != "en" && entries.TryGetValue(englishKey, out entry)) text = current == "zh-TW" ? entry.Traditional : entry.Simplified;
            }
            if (values == null || values.Length == 0) return text;
            try { return String.Format(CultureInfo.GetCultureInfo(current == "en" ? "en-US" : current), text, values); }
            catch (FormatException)
            {
                try { return String.Format(CultureInfo.InvariantCulture, englishKey, values); }
                catch (FormatException) { return englishKey; }
            }
        }

        internal static object K(string englishKey, params object[] values) { return new LocalizedValue(englishKey ?? "", values); }

        private static string DetectLanguage()
        {
            string name = CultureInfo.CurrentUICulture.Name;
            if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return name.IndexOf("Hant", StringComparison.OrdinalIgnoreCase) >= 0 || name.EndsWith("TW", StringComparison.OrdinalIgnoreCase) || name.EndsWith("HK", StringComparison.OrdinalIgnoreCase) || name.EndsWith("MO", StringComparison.OrdinalIgnoreCase) ? "zh-TW" : "zh-CN";
            return "en";
        }

        private static void RegisterUi()
        {
            Add("Audio cache", "试听缓存", "試聽快取");
            Add("Audio cache status", "试听缓存状态", "試聽快取狀態");
            Add("Cache settings", "缓存设置", "快取設定");
            Add("Cache settings...", "缓存设置…", "快取設定…");
            Add("Cache: starting...", "缓存：正在准备…", "快取：正在準備…");
            Add("Background caching is paused while Chrome is visible.", "Chrome 显示时暂停后台缓存。", "Chrome 顯示時暫停背景快取。");
            Add("Cache: unavailable", "缓存：暂不可用", "快取：暫不可用");
            Add("Cache: {0} / {1} · {2} saved · {3} caching", "缓存：{0} / {1} · 已缓存 {2} 首 · 正在缓存 {3} 首", "快取：{0} / {1} · 已快取 {2} 首 · 正在快取 {3} 首");
            Add("Unlimited", "不限", "不限");
            Add("Cached", "已缓存", "已快取");
            Add("Caching", "正在缓存", "正在快取");
            Add("Not cached", "未缓存", "未快取");
            Add("Cache failed", "缓存失败", "快取失敗");
            Add("Cache unavailable", "缓存不可用", "快取無法使用");
            Add("Retention", "保留时间", "保留時間");
            Add("{0} days", "{0} 天", "{0} 天");
            Add("No time cleanup", "不按时间清理", "不按時間清理");
            Add("Capacity (GB)", "容量上限（GB）", "容量上限（GB）");
            Add("0 means unlimited. When full, the least recently used cache is removed. Playing audio is kept.", "填 0 表示不限容量。达到上限后，先清理最久未使用的缓存，正在播放的会保留。", "填 0 表示不限容量。達到上限後，先清理最久未使用的快取，正在播放的會保留。");
            Add("Time cleanup uses last playback. No time cleanup still allows capacity cleanup.", "保留时间从最后播放计算；未播放的从缓存建立时计算。不按时间清理时，容量上限仍然生效。", "保留時間從最後播放計算；未播放的從快取建立時計算。不按時間清理時，容量上限仍然生效。");
            Add("The cache is encrypted for this Windows user.", "缓存经过加密，供当前 Windows 用户使用。", "快取經過加密，供目前 Windows 使用者使用。");
            Add("Cache folder", "缓存位置", "快取位置");
            Add("Current use: {0} in {1} cached songs.", "当前占用：{0}，共 {1} 首。", "目前使用：{0}，共 {1} 首。");
            Add("Clear cache", "清空缓存", "清空快取");
            Add("Refreshing...", "正在读取…", "正在讀取…");
            Add("Clearing cache...", "正在清理缓存…", "正在清理快取…");
            Add("Cleared {0} cached songs; {1} active items were kept.", "已清理 {0} 首缓存，保留了 {1} 个正在使用的项目。", "已清理 {0} 首快取，保留了 {1} 個正在使用的項目。");
            Add("Could not clear the cache. Try again after playback and background caching stop.", "缓存未能清理，请在播放和后台缓存停止后重试。", "快取未能清理，請在播放和背景快取停止後重試。");
            Add("Apply", "应用", "套用");
            Add("Opening audio: {0}", "正在打开歌曲：{0}", "正在開啟歌曲：{0}");
            Add("Opened encrypted audio cache.", "已使用本机加密缓存。", "已使用本機加密快取。");
            Add("Cached audio could not be played. Opening its source...", "本机缓存暂时无法播放，正在获取音源…", "本機快取暫時無法播放，正在取得音源…");
            Add("Online audio is playing.", "正在在线播放。", "正在線上播放。");
            Add("Refreshing the audio source...", "正在更新音源…", "正在更新音源…");
            Add("Could not apply cache settings. Check the cache folder.", "缓存设置暂未生效，请检查缓存位置。", "快取設定暫未生效，請檢查快取位置。");
            Add("This Windows user cannot open the cache key.", "当前 Windows 用户无法读取这些缓存，在线播放仍可使用。", "目前 Windows 使用者無法讀取這些快取，線上播放仍可使用。");
            Add("The cache folder is unavailable or not writable.", "缓存位置不可用或无法写入，在线播放仍可使用。", "快取位置無法使用或無法寫入，線上播放仍可使用。");
            Add("Cache data is damaged. Online playback is still available.", "缓存数据已损坏，在线播放仍可使用。", "快取資料已損壞，線上播放仍可使用。");
            Add("Cache is unavailable. Online playback is still available.", "缓存暂不可用，在线播放仍可使用。", "快取暫時無法使用，線上播放仍可使用。");
            Add("Settings (&S)", "设置(&S)", "設定(&S)");
            Add("Audio cache...", "音频缓存…", "音訊快取…");
            Add("Source", "来源", "來源");
            Add("Music source", "音乐来源", "音樂來源");
            Add("Gequhai", "歌曲海", "歌曲海");
            Add("Audio link", "音频网址", "音訊網址");
            Add("Open official search", "打开官方搜索", "開啟官方搜尋");
            Add("Add audio link", "添加音频网址", "新增音訊網址");
            Add("Public audio URL", "公开音频网址", "公開音訊網址");
            Add("Paste a public audio URL.", "粘贴公开音频网址。", "貼上公開音訊網址。");
            Add("Paste an audio URL you have permission to save.", "粘贴你有权保存的音频网址。", "貼上你有權儲存的音訊網址。");
            Add("YouTube Music uses its official player in your browser.", "YouTube Music 将在浏览器中使用官方播放器。", "YouTube Music 將在瀏覽器中使用官方播放器。");
            Add("Opened YouTube Music search in your browser.", "已在浏览器打开 YouTube Music 搜索。", "已在瀏覽器開啟 YouTube Music 搜尋。");
            Add("Added audio link. Choose Play or Download.", "音频网址已加入列表，可试听或下载。", "音訊網址已加入清單，可試聽或下載。");
            Add("Search YouTube Music", "搜索 YouTube Music", "搜尋 YouTube Music");
            Add("Cache", "缓存", "快取");
            Add("Repeat one: on", "单曲循环：开", "單曲循環：開");
            Add("Repeat one: off", "单曲循环：关", "單曲循環：關");
            Add("Playback position", "播放进度", "播放進度");
            Add("Seek to {0}", "定位到 {0}", "定位至 {0}");
            Add("The audio preview ended before playback became ready.", "在线音源尚未开始播放便已结束。", "線上音源尚未開始播放便已結束。");
            Add("Refresh results", "刷新搜索结果", "重新整理搜尋結果");
            Add("Refreshing the online preview source...", "正在刷新在线音源…", "正在更新線上音源…");
            Add("Cached result read on {0}. {1}", "缓存结果，读取日期：{0}。{1}", "快取結果，讀取日期：{0}。{1}");
            Add("Online search failed. Showing {0} previously saved songs.", "联网搜索失败，已显示上次保存的 {0} 首歌曲。", "連線搜尋失敗，已顯示上次儲存的 {0} 首歌曲。");
            Add("Showing results saved on {0}. Press Ctrl+R to retry the online search.", "显示 {0} 保存的结果。按 Ctrl+R 重试联网搜索。", "顯示 {0} 儲存的結果。按 Ctrl+R 重試連線搜尋。");
            Add("Earlier search", "之前的搜索", "先前的搜尋");
            Add("Listen", "试听", "試聽");
            Add("Play", "播放", "播放");
            Add("Application menu", "应用菜单", "應用程式選單");
            Add("Pause", "暂停", "暫停");
            Add("Stop", "停止", "停止");
            Add("Play this song", "播放此首", "播放此首");
            Add("Online preview · choose a song and click Play", "在线播放 · 选择歌曲后点击播放", "線上播放 · 選擇歌曲後按播放");
            Add("Opening online preview: {0}", "正在打开在线音源：{0}", "正在開啟線上音源：{0}");
            Add("Online preview is playing. Downloads and history are unchanged.", "正在在线播放，下载目录和下载记录不变。", "正在線上播放，下載資料夾與下載記錄不變。");
            Add("Online preview was cancelled.", "已取消打开在线音源。", "已取消開啟線上音源。");
            Add("Playback failed: {0}", "播放未完成：{0}", "播放未完成：{0}");
            Add("Volume {0}%", "音量 {0}%", "音量 {0}%");
            Add("Idle", "未播放", "未播放");
            Add("Loading", "载入中", "載入中");
            Add("Buffering", "缓冲中", "緩衝中");
            Add("Playing", "播放中", "播放中");
            Add("Paused", "已暂停", "已暫停");
            Add("Stopped", "已停止", "已停止");
            Add("Ended", "播放结束", "播放結束");
            Add("Enter a valid public HTTP or HTTPS audio link without embedded credentials.", "请输入有效的公开HTTP或HTTPS音频链接，不要包含账户凭据。", "請輸入有效的公開HTTP或HTTPS音訊連結，不要包含帳戶憑證。");
            Add("Online playback is unavailable. Enable Windows Media Player Legacy in Windows Optional Features, then restart the app.", "在线播放暂不可用。请在Windows可选功能中启用Windows Media Player Legacy，再重新打开程序。", "線上播放目前無法使用。請在Windows選用功能中啟用Windows Media Player Legacy，再重新開啟程式。");
            Add("This stream does not support seeking.", "此音源不支持调整播放位置。", "此音源不支援調整播放位置。");
            Add("The audio preview could not be opened: {0}", "无法打开在线音源：{0}", "無法開啟線上音源：{0}");
            Add("The audio preview did not become ready within {0} seconds.", "在线音源在 {0} 秒内未准备就绪，请稍后重试。", "線上音源在 {0} 秒內未準備就緒，請稍後重試。");
            Add("Searching all result pages for \"{0}\"...", "正在搜索“{0}”的全部结果页…", "正在搜尋「{0}」的所有結果頁…");
            Add("Collecting result pages: {0} songs, {1}/{2} pages.", "正在收集全部页面：{0}首，已访问{1}/{2}页。", "正在收集所有頁面：{0}首，已存取{1}/{2}頁。");
            Add("All pages collected: {0} songs from {1} pages.", "已收集全部结果：{0}首，共{1}页。", "已收集所有結果：{0}首，共{1}頁。");
            Add("Search cancelled: {0} songs from {1}/{2} pages are available.", "搜索已取消：保留{0}首，已访问{1}/{2}页，并非完整结果。", "搜尋已取消：保留{0}首，已存取{1}/{2}頁，並非完整結果。");
            Add("Showing {0} songs. Search did not finish.", "已显示找到的 {0} 首歌曲，搜索未完成。", "已顯示找到的 {0} 首歌曲，搜尋未完成。");
            Add("Retry search", "重试搜索", "重試搜尋");
            Add("Search failed: {0}", "搜索失败：{0}", "搜尋失敗：{0}");
            Add("{0} · Notice", "{0} · 运行提示", "{0} · 執行提示");
            Add("Startup failed: {0}\r\nExtract the complete application folder to a writable location and try again.", "启动失败：{0}\r\n请将完整程序解压到可写位置后重试。", "啟動失敗：{0}\r\n請將完整程式解壓縮至可寫入的位置後重試。");
            Add("YRT Music", "YRT音乐", "YRT音樂");
            Add("Version: {0}", "版本：{0}", "版本：{0}");
            Add("Author: {0}", "作者：{0}", "作者：{0}");
            Add("Date: {0}", "日期：{0}", "日期：{0}");
            Add("Software license: {0}", "软件许可：{0}", "軟體授權：{0}");
            Add("Version history", "版本更新记录", "版本更新記錄");
            Add("Earlier entries describe local builds; candidate versions are identified separately.", "以下记录来自本地版本，候选版本会单独标明。", "以下記錄來自本機版本，候選版本會個別標示。");
            Add("Current version", "当前版本", "目前版本");
            Add("Local candidate", "本地候选版本", "本機候選版本");
            Add("Earlier local version", "历史本地版本", "歷史本機版本");
            Add("Version history is unavailable in this build.", "此版本缺少更新记录。", "此版本缺少更新記錄。");
            Add("Version history does not match this application.", "更新记录与当前程序版本不一致。", "更新記錄與目前程式版本不一致。");
            Add("Version history contains an invalid date.", "更新记录的日期格式无效。", "更新記錄的日期格式無效。");
            Add("Search music, listen, and download.", "搜索、试听和下载音乐。", "搜尋、試聽和下載音樂。");
            Add("Search music", "搜索音乐", "搜尋音樂");
            Add("Download history", "下载记录", "下載記錄");
            Add("Search", "搜索", "搜尋");
            Add("Artist or song title", "歌手或歌名", "歌手或歌名");
            Add("Artist or song title, e.g. Beyond", "歌手或歌名，例如 Beyond", "歌手或歌名，例如 Beyond");
            Add("Example: Beyond. Search, then choose songs to download.", "例如：Beyond。搜索后选择要下载的歌曲。", "例如：Beyond。搜尋後選擇要下載的歌曲。");
            Add("More results", "更多结果", "更多結果");
            Add("First page", "首页", "首頁");
            Add("Previous page", "上一页", "上一頁");
            Add("Next page", "下一页", "下一頁");
            Add("Last page", "尾页", "末頁");
            Add("Loading search results...", "正在加载搜索结果…", "正在載入搜尋結果…");
            Add("Save to", "下载到", "下載至");
            Add("Download folder", "下载目录", "下載資料夾");
            Add("Download folder...", "下载目录…", "下載資料夾…");
            Add("Open download folder", "打开下载目录", "開啟下載資料夾");
            Add("Could not save the download folder.", "无法保存下载目录设置。", "無法儲存下載資料夾設定。");
            Add("Change...", "更改…", "變更…");
            Add("Open", "打开", "開啟");
            Add("Download selected", "下载选中", "下載選取項目");
            Add("Download music video", "下载视频", "下載影片");
            Add("Downloading video: {0}", "正在下载视频：{0}", "正在下載影片：{0}");
            Add("Downloading video · {0}%", "正在下载视频 · {0}%", "正在下載影片 · {0}%");
            Add("Downloading video · {0}", "正在下载视频 · {0}", "正在下載影片 · {0}");
            Add("Video saved. See Downloaded videos in Local & Downloads.", "视频已保存。可在「本地和下载」的「下载视频」中查看。", "影片已儲存。可在「本機和下載」的「下載影片」中查看。");
            Add("Download selected (&D)", "下载选中(&D)", "下載選取項目(&D)");
            Add("Retry failed", "重试失败", "重試失敗項目");
            Add("Cancel", "取消", "取消");
            Add("Preparing download...", "准备下载…", "準備下載…");
            Add("Ready", "准备就绪", "準備就緒");
            Add("File (&F)", "文件(&F)", "檔案(&F)");
            Add("Edit (&E)", "编辑(&E)", "編輯(&E)");
            Add("View (&V)", "视图(&V)", "檢視(&V)");
            Add("Help (&H)", "帮助(&H)", "說明(&H)");
            Add("Exit (&X)", "退出(&X)", "結束(&X)");
            Add("Cut search text", "剪切搜索内容", "剪下搜尋內容");
            Add("Copy search text", "复制搜索内容", "複製搜尋內容");
            Add("Paste into search", "粘贴到搜索框", "貼上至搜尋框");
            Add("Select all results", "全选结果", "全選結果");
            Add("Clear selection", "取消选择", "取消選取");
            Add("Font size", "字号", "字級");
            Add("{0} pt", "{0} 磅", "{0} 點");
            Add("Theme", "主题", "佈景主題");
            Add("Follow system", "跟随系统", "跟隨系統");
            Add("Light", "浅色", "淺色");
            Add("Dark", "深色", "深色");
            Add("Custom...", "自定义…", "自訂…");
            Add("Language", "语言", "語言");
            Add("Run Chrome in background", "后台运行 Chrome", "在背景執行 Chrome");
            Add("Switching to background...", "正在切换到后台…", "正在切換至背景…");
            Add("Showing Chrome...", "正在显示 Chrome…", "正在顯示 Chrome…");
            Add("Chrome is running in background", "Chrome 已在后台运行", "Chrome 已在背景執行");
            Add("Chrome is visible", "Chrome 已显示", "Chrome 已顯示");
            Add("How to use", "使用说明", "使用說明");
            Add("Open verification browser", "在浏览器处理", "在瀏覽器處理");
            Add("Complete the website prompt in Chrome, then search again.", "请在 Chrome 中处理网页提示，完成后重新搜索。", "請在 Chrome 中處理網頁提示，完成後重新搜尋。");
            Add("About", "关于", "關於");
            Add("Select", "选择", "選取");
            Add("Title", "歌名", "歌名");
            Add("Artist", "歌手", "歌手");
            Add("Status", "状态", "狀態");
            Add("Progress", "进度", "進度");
            Add("Action", "操作", "操作");
            Add("Download", "下载", "下載");
            Add("Retry", "重试", "重試");
            Add("Processing", "处理中", "處理中");
            Add("Download this song", "下载此首", "下載此首");
            Add("Locate downloaded file", "定位已下载文件", "顯示已下載檔案的位置");
            Add("Retry this song", "重试此首", "重試此首");
            Add("Enter an artist, song title, or part of a title.", "请输入歌手、歌名或歌名片段。", "請輸入歌手、歌名或部分歌名。");
            Add("Searching for \"{0}\"...", "正在搜索“{0}”…", "正在搜尋「{0}」…");
            Add("The website returned no readable search results. Try again later.", "网站没有返回可读取的搜索结果，请稍后重试。", "網站未傳回可讀取的搜尋結果，請稍後重試。");
            Add("Choose a result page...", "选择结果页…", "選擇結果頁…");
            Add("Download one song per row, or select several songs to download.", "可逐首下载，也可勾选多首后下载。", "可逐首下載，也可勾選多首後下載。");
            Add("No songs found. Try an artist or a shorter part of the title.", "未找到相关歌曲，可换用歌手或较短的歌名片段。", "找不到相關歌曲，可改用歌手或較短的歌名片段。");
            Add("Found {0} song(s). Choose a version to download.", "找到 {0} 首歌曲，请选择要下载的版本。", "找到 {0} 首歌曲，請選擇要下載的版本。");
            Add("{0} songs on this page. Choose songs to download.", "本页 {0} 首，选择要下载的歌曲。", "本頁 {0} 首，選擇要下載的歌曲。");
            Add("Select songs first, or click Download on a song row.", "请先勾选歌曲，或点击某一行的“下载”。", "請先勾選歌曲，或按某一列的「下載」。");
            Add("Downloading {0} song(s)...", "正在下载 {0} 首歌曲…", "正在下載 {0} 首歌曲…");
            Add("Download finished: {0}/{1} saved. See each song's status.", "本次下载结束：已保存 {0}/{1} 首。详细结果见歌曲状态。", "本次下載結束：已儲存 {0}/{1} 首。詳細結果請見歌曲狀態。");
            Add("There are no failed songs to retry.", "当前没有需要重试的失败歌曲。", "目前沒有需要重試的失敗歌曲。");
            Add("The operation was cancelled. Downloaded files are kept.", "已取消当前操作，已经下载的文件保留。", "已取消目前操作，已下載的檔案會保留。");
            Add("Cancelled. Downloaded files are kept.", "已取消，已下载文件保留。", "已取消，已下載檔案會保留。");
            Add("Operation failed: {0}", "未完成：{0}", "未完成：{0}");
            Add("The operation did not finish. Check the error and retry.", "本次操作未完成，可查看失败说明后重试。", "本次操作未完成，可查看失敗說明後重試。");
            Add("Cancelling, please wait...", "正在取消，请稍候…", "正在取消，請稍候…");
            Add("Cancelling...", "正在取消…", "正在取消…");
            Add("{0} · Verified and saved · 100%", "{0} · 校验通过，已保存 · 100%", "{0} · 驗證通過，已儲存 · 100%");
            Add("{0} · {1}; you can retry", "{0} · {1}，可重试", "{0} · {1}，可重試");
            Add("Song {0}/{1} · ", "第 {0}/{1} 首 · ", "第 {0}/{1} 首 · ");
            Add("Downloaded {0}", "已下 {0}", "已下載 {0}");
            Add("Total unknown", "总大小未知", "總大小未知");
            Add("Downloading video · {0} / {1}", "正在下载视频 · {0} / {1}", "正在下載影片 · {0} / {1}");
            Add("Downloading...", "正在下载…", "正在下載…");
            Add("{0} song(s) · {1} selected", "共 {0} 首 · 已选 {1} 首", "共 {0} 首 · 已選 {1} 首");
            Add("Enter a full folder path, or click Change to choose a folder.", "请输入完整下载路径，或点击“更改…”选择文件夹。", "請輸入完整下載路徑，或按「變更…」選擇資料夾。");
            Add("Download folder not confirmed: {0}", "下载目录未确认：{0}", "下載資料夾尚未確認：{0}");
            Add("Choose a music download folder", "选择音乐下载目录", "選擇音樂下載資料夾");
            Add("Cannot open folder: {0}", "无法打开目录：{0}", "無法開啟資料夾：{0}");
            Add("Cannot locate file: {0}", "无法定位文件：{0}", "無法顯示檔案位置：{0}");
            Add("Could not read previous settings: {0}", "读取上次设置未完成：{0}", "讀取上次設定未完成：{0}");
            Add("Cancelling the current operation before exit. Please wait...", "正在取消当前操作并退出，请稍候…", "正在取消目前操作並結束程式，請稍候…");
            Add("Show", "显示", "顯示");
            Add("All", "全部", "全部");
            Add("Retry selected", "重试选中", "重試選取項目");
            Add("Audio download history", "音频下载记录", "音訊下載記錄");
            Add("Paste the original audio link again in Search to retry.", "请在搜索中重新粘贴原音频链接后重试。", "請在搜尋中重新貼上原音訊連結後重試。");
            Add("{0} audio record(s)", "{0} 条音频记录", "{0} 筆音訊記錄");
            Add("Open file location", "打开所在文件夹", "開啟檔案位置");
            Add("Clear history", "清空记录", "清空記錄");
            Add("Time", "时间", "時間");
            Add("{0} record(s) · {1} failed", "当前 {0} 条 · 失败 {1} 条", "目前 {0} 筆 · 失敗 {1} 筆");
            Add("Could not read history: {0}", "读取记录未完成：{0}", "讀取記錄未完成：{0}");
            Add("Could not retry: {0}", "重试未完成：{0}", "重試未完成：{0}");
            Add("Cannot open file location: {0}", "无法打开所在位置：{0}", "無法開啟檔案位置：{0}");
            Add("Clear all download history?\r\nMusic files will be kept.", "清空全部下载记录？\r\n音乐文件会保留。", "清空全部下載記錄？\r\n音樂檔案會保留。");
            Add("Download history was cleared. Music files are kept.", "下载记录已清空，音乐文件保留。", "下載記錄已清空，音樂檔案會保留。");
            Add("Could not clear history: {0}", "清空记录未完成：{0}", "清空記錄未完成：{0}");
            Add("Select failed records to retry. Double-click a completed record to open its location.", "勾选失败记录后可重试；双击已完成记录可打开文件位置。", "勾選失敗記錄後可重試；連按兩下已完成記錄可開啟檔案位置。");
            Add(HelpTextKey,
                "使用说明\r\n\r\n先选来源。歌曲海会收集各页结果；YouTube Music 在浏览器打开官方搜索；“音频网址”可加入你有权保存的公开音频直链。\r\n\r\n点击“播放”试听，拖动进度条定位。当前歌曲播完后停止。单曲循环默认关闭，图案带斜杠表示关闭，点击可循环当前歌曲。\r\n\r\n搜索结果会全部在后台预缓存到程序文件夹的 .cache，再次播放同一版本时优先读取已就绪的加密缓存。默认保留30天，容量上限5GB，保留天数从最后使用时间计算；可在“设置→音频缓存”中调整或清理。容量满时先清理最久未使用项，正在播放的歌曲受保护。\r\n\r\n可单首下载或勾选多首，点击“更改…”选择目录。“下载记录”支持重试，清空记录保留音乐文件。在“视图”中选择语言、字号和主题，Ctrl＋R 刷新结果。网站要求验证时，从“帮助”打开 Chrome 处理。仅保存你有权使用的音乐。",
                "使用說明\r\n\r\n先選來源。歌曲海會收集各頁結果；YouTube Music 在瀏覽器開啟官方搜尋；「音訊網址」可加入你有權儲存的公開音訊直連網址。\r\n\r\n按「播放」試聽，拖曳進度列定位。目前歌曲播完後停止。單曲循環預設關閉，圖示有斜線表示關閉，按一下可循環目前歌曲。\r\n\r\n搜尋結果會全部在背景預先快取到程式資料夾的 .cache，再次播放相同版本時優先讀取已就緒的加密快取。預設保留30天，容量上限5GB，保留天數從最後使用時間計算；可在「設定→音訊快取」中調整或清理。容量滿時先清理最久未使用項目，正在播放的歌曲受保護。\r\n\r\n可單首下載或勾選多首，按「變更…」選擇資料夾。「下載記錄」支援重試，清空記錄保留音樂檔案。在「檢視」中選擇語言、字級和佈景主題，Ctrl＋R 重新整理結果。網站要求驗證時，從「說明」開啟 Chrome 處理。僅儲存你有權使用的音樂。");
        }
    }
}
