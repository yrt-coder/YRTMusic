// YRT-GPT. Backend translations only. Register is called by I18n after its dictionaries exist.
namespace YrtMusic
{
    internal static class CoreTexts
    {
        internal static void Register()
        {
            I18n.Add("YRT Music is already using this data folder. Open the running window from the taskbar or system tray.",
                "YRT 音乐已在使用此资料目录。请从任务栏或系统托盘打开已运行的窗口。",
                "YRT 音樂已在使用此資料目錄。請從工作列或系統匣開啟已執行的視窗。");
            I18n.Add("Could not save the cache settings.", "无法保存缓存设置。", "無法儲存快取設定。");
            I18n.Add("Wait for the current audio task before changing its cache folder.", "请等待当前音频任务结束后再更换缓存目录。", "請等待目前音訊工作結束後再更換快取目錄。");
            I18n.Add("The download service is not ready. Please retry.", "下载服务尚未就绪，请重试。", "下載服務尚未就緒，請重試。");
            I18n.Add("Browse...", "浏览…", "瀏覽…");
            I18n.Add("Open folder", "打开目标目录", "開啟目標目錄");
            I18n.Add("Choose a cache folder", "选择缓存文件夹", "選擇快取資料夾");
            I18n.Add("Could not open the cache folder.", "无法打开缓存文件夹。", "無法開啟快取資料夾。");
            I18n.Add("Not yet formally published", "尚未正式发布", "尚未正式發布");
            I18n.Add("Published", "已正式发布", "已正式發布");
            I18n.Add("Download format", "下载格式", "下載格式");
            I18n.Add("The website returned HTTP {0}. Collected results were kept. Complete any normal website check, then retry.", "网站返回 HTTP {0}。已保留收集到的结果，请正常处理网站验证后重试。", "網站傳回 HTTP {0}。已保留收集結果，請正常完成網站驗證後重試。");
            I18n.Add("Recent search results: {0} songs. Use Refresh results to check the website again.", "最近搜索结果：{0} 首。可点击刷新结果重新检查网站。", "最近搜尋結果：{0} 首。可按重新整理結果再次檢查網站。");
            I18n.Add("Not downloaded", "未下载", "未下載");
            I18n.Add("Checking source", "检查音源", "檢查音源");
            I18n.Add("This audio address does not point to a public server.", "来源返回的音频地址当前无法从公网访问。", "來源傳回的音訊位址目前無法從公網存取。");
            I18n.Add("The audio hostname resolved to an address that requires a proxy, but Windows selected a direct connection. Check system proxy and DNS settings.",
                "音频域名解析到了需要代理的地址，Windows 当前选择直连。请检查系统代理与 DNS 设置。",
                "音訊網域解析到了需要代理的位址，Windows 目前選擇直接連線。請檢查系統 Proxy 與 DNS 設定。");
            I18n.Add("The system proxy requires authentication (HTTP 407). Configure its access in Windows.", "系统代理需要身份验证（HTTP 407）。请检查 Windows 代理的访问设置。", "系統 Proxy 需要驗證（HTTP 407）。請檢查 Windows Proxy 的存取設定。");
            I18n.Add("Could not resolve the audio server. Check DNS or your connection.", "无法解析音频服务器。请检查 DNS 或网络连接。", "無法解析音訊伺服器。請檢查 DNS 或網路連線。");
            I18n.Add("Could not connect through the system proxy. Check Windows proxy settings.", "无法通过系统代理连接。请检查 Windows 代理设置。", "無法透過系統 Proxy 連線。請檢查 Windows Proxy 設定。");
            I18n.Add("Could not connect to the audio server. Try again or check your connection.", "无法连接音频服务器。请重试或检查网络连接。", "無法連線到音訊伺服器。請重試或檢查網路連線。");
            I18n.Add("Could not establish a secure connection to the audio server.", "无法与音频服务器建立安全连接。", "無法與音訊伺服器建立安全連線。");
            I18n.Add("The connection stopped while receiving audio. Try again.", "接收音频时连接中断。请重试。", "接收音訊時連線中斷。請重試。");
            I18n.Add("Downloading", "下载中", "下載中");
            I18n.Add("Verifying", "校验中", "校驗中");
            I18n.Add("Completed", "已完成", "已完成");
            I18n.Add("Failed", "失败", "失敗");
            I18n.Add("Cancelled", "已取消", "已取消");
            I18n.Add("Action required", "需处理", "需處理");
            I18n.Add("Preparing", "准备下载", "準備下載");
            I18n.Add("Searching: {0}", "搜索：{0}", "搜尋：{0}");
            I18n.Add("Collecting website results: {0} unique songs, {1} of {2} discovered pages read.", "正在汇总网站结果：{0} 首不同歌曲，已读取发现的 {2} 页中的 {1} 页。", "正在彙整網站結果：{0} 首不同歌曲，已讀取已發現 {2} 頁中的 {1} 頁。");
            I18n.Add("Search complete: {0} unique songs from all {1} discovered website pages. No songs were downloaded.", "搜索完成：已汇总网站实际提供的全部 {1} 页，共 {0} 首不同歌曲；未下载歌曲。", "搜尋完成：已彙整網站實際提供的全部 {1} 頁，共 {0} 首不同歌曲；未下載歌曲。");
            I18n.Add("Search cancelled: kept {0} songs from {1} pages. These are partial results.", "搜索已取消：保留已读取 {1} 页中的 {0} 首歌曲。这些是部分结果。", "搜尋已取消：保留已讀取 {1} 頁中的 {0} 首歌曲。這些是部分結果。");
            I18n.Add("Search incomplete: kept {0} songs from {1} pages. {2}", "搜索尚未完成：保留已读取 {1} 页中的 {0} 首歌曲。{2}", "搜尋尚未完成：保留已讀取 {1} 頁中的 {0} 首歌曲。{2}");
            I18n.Add("The website returned a different query or page. Collected results were retained.", "网站返回了其他关键词或页面，已保留汇总结果。", "網站傳回其他關鍵字或頁面，已保留彙整結果。");
            I18n.Add("The website repeated a result page under another address. Full completion could not be verified.", "网站在其他地址重复返回同一结果页，无法确认已读取全部结果。", "網站在其他位址重複傳回相同結果頁，無法確認已讀取全部結果。");
            I18n.Add("The website preview controls have changed. Collected search results were kept.", "网站的试听入口发生变化，已保留搜索结果。", "網站的試聽入口已變更，已保留搜尋結果。");
            I18n.Add("The website result table could not be confirmed. Search completion was not assumed.", "无法确认网站结果列表，没有将本次搜索标记为完成。", "無法確認網站結果清單，未將本次搜尋標記為完成。");
            I18n.Add("{0}: {1}", "{0}：{1}", "{0}：{1}");
            I18n.Add("The downloaded file is not a valid MP3: {0}", "下载内容不是有效 MP3：{0}", "下載內容不是有效 MP3：{0}");
            I18n.Add("Saved: {0}", "已保存：{0}", "已儲存：{0}");
            I18n.Add("Search '{0}': {1} songs on this page, ready for selection. No songs have been downloaded.", "搜索“{0}”：网站本页返回 {1} 首，等待选择；未下载任何歌曲。", "搜尋「{0}」：網站本頁傳回 {1} 首，等待選擇；未下載任何歌曲。");
            I18n.Add("{0} songs on this page. Select the ones to download.", "本页 {0} 首，选择喜欢的歌曲下载。", "本頁 {0} 首，選擇喜歡的歌曲下載。");
            I18n.Add("The website displays '{0}'. Use Help > Open verification browser, complete the normal website check, then retry.", "网站显示“{0}”。请从“帮助 → 在浏览器处理”正常处理后重试。", "網站顯示「{0}」。請從「說明 → 在瀏覽器處理」正常處理後重試。");
            I18n.Add("The music result was preserved, but download history could not be saved: {0}", "音乐处理结果已保留，但下载记录未能写入：{0}", "音樂處理結果已保留，但下載記錄無法寫入：{0}");
            I18n.Add("Downloaded {0} MB", "已下载 {0} MB", "已下載 {0} MB");
            I18n.Add("The background browser is ready.", "后台浏览器已就绪。", "背景瀏覽器已就緒。");
            I18n.Add("The verification browser is open.", "验证浏览器已打开。", "驗證瀏覽器已開啟。");
            I18n.Add("Enter a song title, artist, or part of a keyword.", "请输入歌名、歌手或部分关键词。", "請輸入歌名、歌手或部分關鍵字。");
            I18n.Add("The website supports up to 50 characters per search. Shorten the keyword.", "网站搜索最多支持 50 个字，请缩短关键词。", "網站搜尋最多支援 50 個字，請縮短關鍵字。");
            I18n.Add("The website search controls have changed. Try again later.", "网页的搜索入口发生变化，请稍后重试。", "網頁的搜尋入口已變更，請稍後重試。");
            I18n.Add("This address is not a search-results page provided by the website.", "该地址不是网站提供的搜索结果页。", "此位址不是網站提供的搜尋結果頁。");
            I18n.Add("Select the songs to download.", "请选择需要下载的歌曲。", "請選擇需要下載的歌曲。");
            I18n.Add("Choose a download folder first.", "请先选择下载目录。", "請先選擇下載資料夾。");
            I18n.Add("This download was cancelled.", "本次下载已取消。", "本次下載已取消。");
            I18n.Add("This song has no valid source page. Search again.", "这首歌没有有效的来源页面，请重新搜索。", "這首歌沒有有效的來源頁面，請重新搜尋。");
            I18n.Add("The file is already in this folder. Double-click to show its location.", "文件已在当前目录中，可双击打开位置。", "檔案已在目前資料夾中，可按兩下開啟位置。");
            I18n.Add("Checking the selected song's preview MP3.", "正在检查所选歌曲的试听 MP3。", "正在檢查所選歌曲的試聽 MP3。");
            I18n.Add("The website did not provide a direct preview download link.", "网站没有提供可直接下载的试听链接。", "網站未提供可直接下載的試聽連結。");
            I18n.Add("Downloading the preview MP3.", "正在下载试听 MP3。", "正在下載試聽 MP3。");
            I18n.Add("Transfer complete. Checking the audio and saving the file.", "下载完成，正在检查音频并保存。", "下載完成，正在檢查音訊並儲存。");
            I18n.Add("The background browser has closed. Retry the search or download.", "后台浏览器已关闭，请重试搜索或下载。", "背景瀏覽器已關閉，請重試搜尋或下載。");
            I18n.Add("The website is not responding. Retry, or use Help > Open verification browser to check it before searching again.", "网站暂时未响应。可重试，或从“帮助 → 在浏览器处理”检查网站后再搜索。", "網站暫時沒有回應。可重試，或從「說明 → 在瀏覽器處理」檢查網站後再搜尋。");
            I18n.Add("This song currently has no available public preview MP3 link.", "这首歌暂时没有可用的公开试听 MP3 链接。", "這首歌目前沒有可用的公開試聽 MP3 連結。");
            I18n.Add("This song currently has no available public player audio.", "这首歌暂时没有可用的在线播放音源。", "這首歌目前沒有可用的線上播放音源。");
            I18n.Add("The website returned an unsupported online audio address.", "网站返回了不受支持的在线音频地址。", "網站傳回了不支援的線上音訊網址。");
            I18n.Add("The website player could not open the online audio.", "网站播放器未能打开在线音源。", "網站播放器未能開啟線上音源。");
            I18n.Add("Online audio is unavailable. Downloading the audition…", "在线音源暂不可用，正在下载试听版…", "線上音源暫不可用，正在下載試聽版…");
            I18n.Add("Neither online nor audition audio could be played: {0}", "在线音源和试听版均无法播放：{0}", "線上音源和試聽版均無法播放：{0}");
            I18n.Add("Audition", "试听版", "試聽版");
            I18n.Add("The website player did not return a compatible MP3 audio stream.", "网站播放器没有提供可用的 MP3 音频。", "網站播放器沒有提供可用的 MP3 音訊。");
            I18n.Add("Click Download to check and save the preview MP3.", "点击“下载”检查并保存试听 MP3。", "按一下「下載」以檢查並儲存試聽 MP3。");
            I18n.Add("No matching songs were found. Try an artist name or a shorter keyword.", "没有找到相关歌曲，可换歌手名或更短的关键词。", "找不到相關歌曲，可改用歌手名稱或較短的關鍵字。");
            I18n.Add("A normal Gequhai page is not loaded. Check the connection or use Help > Open verification browser, then retry.", "当前没有加载歌曲海正常页面，请检查网络，或从“帮助 → 在浏览器处理”后重试。", "目前未載入歌曲海正常頁面，請檢查網路，或從「說明 → 在瀏覽器處理」後重試。");
            I18n.Add("Download history cannot be read right now. The original file is preserved and writing is paused. Close the program using it, then restart: {0}", "下载记录暂时无法读取，已保留原文件并暂停写入。关闭占用后重启：{0}", "下載記錄暫時無法讀取，已保留原檔案並暫停寫入。關閉佔用後重新啟動：{0}");
            I18n.Add("Some older download records are damaged. The original files are preserved; available recovery records have been loaded.", "部分旧下载记录损坏，原文件已保留；已读取可用恢复记录。", "部分舊下載記錄損壞，原檔案已保留；已讀取可用的復原記錄。");
            I18n.Add("Older download records are damaged. All original files are preserved; new records will use a separate recovery file.", "旧下载记录损坏，所有原文件已保留；新记录将写入独立恢复文件。", "舊下載記錄損壞，所有原檔案已保留；新記錄將寫入獨立的復原檔案。");
            I18n.Add("The original download history could not be read and will not be overwritten. Close the program using it, then restart.", "原下载记录未能读取，暂不覆盖；关闭占用后重启程序。", "原下載記錄無法讀取，暫不覆寫；關閉佔用後重新啟動程式。");
            I18n.Add("The downloaded file could not be read: {0}", "无法读取下载文件：{0}", "無法讀取下載檔案：{0}");
            I18n.Add("The file is too short to contain consecutive MP3 audio frames.", "文件过短，不能构成连续 MP3 音频帧。", "檔案過短，無法構成連續的 MP3 音訊框架。");
            I18n.Add("The ID3 tag header is truncated.", "ID3 标签头被截断。", "ID3 標籤標頭已截斷。");
            I18n.Add("The ID3 tag version is invalid.", "ID3 标签版本无效。", "ID3 標籤版本無效。");
            I18n.Add("The ID3 tag flags are invalid.", "ID3 标签标志无效。", "ID3 標籤旗標無效。");
            I18n.Add("The ID3 tag length is invalid.", "ID3 标签长度无效。", "ID3 標籤長度無效。");
            I18n.Add("The ID3 tag or the following audio is truncated.", "ID3 标签或标签后的音频被截断。", "ID3 標籤或其後的音訊已截斷。");
            I18n.Add("The ID3v2.4 footer is invalid.", "ID3v2.4 尾标无效。", "ID3v2.4 尾標無效。");
            I18n.Add("The ID3v2.4 footer does not match its header.", "ID3v2.4 尾标与标签头不一致。", "ID3v2.4 尾標與標籤標頭不一致。");
            I18n.Add("The download contains a webpage, another audio format, or an error response instead of MP3 audio.", "下载内容是网页、其他音频格式或错误响应，并非 MP3。", "下載內容是網頁、其他音訊格式或錯誤回應，並非 MP3。");
            I18n.Add("A complete, valid first MPEG Layer III frame was not found.", "未找到完整、合法的 MPEG Layer III 首帧。", "找不到完整、有效的第一個 MPEG Layer III 框架。");
            I18n.Add("The second consecutive MP3 frame is invalid or truncated.", "第二个连续 MP3 音频帧无效或被截断。", "第二個連續 MP3 音訊框架無效或已截斷。");
            I18n.Add("Consecutive MP3 frames have inconsistent versions or sample rates.", "连续 MP3 帧的版本或采样率不一致。", "連續 MP3 框架的版本或取樣率不一致。");
            I18n.Add("Two consecutive complete MPEG Layer III audio frames were confirmed.", "已确认两个连续且完整的 MPEG Layer III 音频帧。", "已確認兩個連續且完整的 MPEG Layer III 音訊框架。");
            I18n.Add("The downloaded file path cannot be empty.", "下载文件路径不能为空。", "下載檔案路徑不得為空。");
            I18n.Add("The save folder cannot be empty.", "保存目录不能为空。", "儲存資料夾不得為空。");
            I18n.Add("The save path is too long. Choose a shorter music folder path.", "保存目录过长，请选择较短的音乐文件夹路径。", "儲存路徑過長，請選擇較短的音樂資料夾路徑。");
            I18n.Add("Too many files have this name. The download cannot be saved safely.", "同名文件过多，无法安全保存下载文件。", "同名檔案過多，無法安全儲存下載檔案。");
            I18n.Add("Chrome could not open the page: {0}. URL: {1}", "Chrome 无法打开网页：{0}；地址：{1}", "Chrome 無法開啟網頁：{0}；位址：{1}");
            I18n.Add("Gequhai HTTP/2 failed. Retrying over HTTPS with HTTP/1.1.", "歌曲海 HTTP/2 连接中断，正在通过 HTTPS 改用 HTTP/1.1 重试。", "歌曲海 HTTP/2 連線中斷，正在透過 HTTPS 改用 HTTP/1.1 重試。");
            I18n.Add("Reconnecting to Gequhai after {0}.", "歌曲海连接中断（{0}），正在重新建立连接。", "歌曲海連線中斷（{0}），正在重新建立連線。");
            I18n.Add("Gequhai did not respond after reconnecting ({0}).", "重新连接后，歌曲海仍未返回有效响应（{0}）。", "重新連線後，歌曲海仍未返回有效回應（{0}）。");
            I18n.Add("The page operation failed: {0}", "网页执行失败：{0}", "網頁執行失敗：{0}");
            I18n.Add("Chrome could not access the download link: {0}", "Chrome 下载链接访问失败：{0}", "Chrome 無法存取下載連結：{0}");
            I18n.Add("The link did not open a downloadable page. Check it in the verification browser. {0}", "链接未进入可下载网页。请在验证浏览器中确认链接能正常打开。{0}", "連結未開啟可下載的網頁。請在驗證瀏覽器中確認連結能正常開啟。{0}");
            I18n.Add("The Chrome operation timed out: {0}", "Chrome 操作超时：{0}", "Chrome 操作逾時：{0}");
            I18n.Add("The independent Chrome connection was interrupted: {0}", "独立 Chrome 连接中断：{0}", "獨立 Chrome 連線中斷：{0}");
            I18n.Add("An independent Chrome profile folder is required for this app.", "必须为本程序指定独立的 Chrome 资料目录。", "必須為本程式指定獨立的 Chrome 設定檔資料夾。");
            I18n.Add("The Chrome session has already started. Reuse the current session.", "Chrome 会话已经启动，请重用当前会话。", "Chrome 工作階段已啟動，請使用目前的工作階段。");
            I18n.Add("Use an independent Chrome profile for this app. Your normal Chrome profile cannot be used.", "请为本程序使用独立的 Chrome 资料目录，不能使用日常 Chrome 的用户资料。", "請為本程式使用獨立的 Chrome 設定檔，不可使用日常 Chrome 的使用者資料。");
            I18n.Add("This app's browser profile is in use. Close the other music downloader, then retry.", "该音乐程序的浏览器资料目录正在使用。请关闭另一个音乐下载器后再试。", "本音樂程式的瀏覽器設定檔正在使用中，請關閉另一個音樂下載器後重試。");
            I18n.Add("Google Chrome could not be started.", "无法启动 Google Chrome。", "無法啟動 Google Chrome。");
            I18n.Add("The independent Chrome process exited. Its profile may be in use by another Chrome process. Close that independent window and retry.", "独立 Chrome 已退出。资料目录可能正被其他 Chrome 使用，请关闭该独立窗口后重试。", "獨立 Chrome 已結束，設定檔可能正由另一個 Chrome 使用，請關閉該獨立視窗後重試。");
            I18n.Add("Chrome did not provide its local connection within 25 seconds. Check the independent browser and retry.", "Chrome 在 25 秒内没有提供本地连接。请检查独立浏览器是否正常打开。", "Chrome 未在 25 秒內提供本機連線，請檢查獨立瀏覽器後重試。");
            I18n.Add("The download folder cannot be empty.", "下载目录不能为空。", "下載資料夾不得為空。");
            I18n.Add("Chrome did not return a download-page ID. The download cannot be associated safely.", "Chrome 没有返回下载页标识，无法安全关联下载。", "Chrome 未傳回下載頁面識別碼，無法安全關聯下載。");
            I18n.Add("The Chrome session closed during the download.", "下载期间 Chrome 会话已关闭。", "下載期間 Chrome 工作階段已關閉。");
            I18n.Add("Chrome did not finish the download within 5 minutes. The link may support streaming only, require confirmation, or have expired.", "Chrome 在 5 分钟内未完成下载。链接可能只提供在线播放、需要网页确认，或已失效。", "Chrome 未在 5 分鐘內完成下載。連結可能僅供線上播放、需要網頁確認，或已失效。");
            I18n.Add("Chrome reported completion, but this download file does not exist.", "Chrome 已报告完成，但本次下载文件不存在。", "Chrome 已回報完成，但本次下載檔案不存在。");
            I18n.Add("The downloaded file is empty and was not saved as a successful download.", "下载文件为空，未作为成功下载保存。", "下載檔案為空，未視為成功下載。");
            I18n.Add("The independent Chrome connection is disconnected. Reopen the app's browser.", "独立 Chrome 连接已断开，请重新打开程序的浏览器。", "獨立 Chrome 連線已中斷，請重新開啟程式的瀏覽器。");
            I18n.Add("The independent Chrome session is already closed.", "独立 Chrome 会话已经关闭。", "獨立 Chrome 工作階段已關閉。");
            I18n.Add("The independent Chrome window has closed.", "独立 Chrome 窗口已经关闭。", "獨立 Chrome 視窗已關閉。");
            I18n.Add("Chrome returned an unsupported message format.", "Chrome 返回了不支持的消息格式。", "Chrome 傳回了不支援的訊息格式。");
            I18n.Add("Chrome returned more than the 8 MB limit. Reduce the amount of page data requested.", "Chrome 返回的数据超过 8 MB 限制，请缩小本次网页读取范围。", "Chrome 傳回的資料超過 8 MB 限制，請縮小本次網頁讀取範圍。");
            I18n.Add("The independent Chrome session has closed.", "独立 Chrome 会话已关闭。", "獨立 Chrome 工作階段已關閉。");
            I18n.Add("The independent Chrome connection ended.", "独立 Chrome 连接结束。", "獨立 Chrome 連線已結束。");
            I18n.Add("The independent Chrome connection ended during the download.", "下载期间独立 Chrome 连接结束。", "下載期間獨立 Chrome 連線已結束。");
            I18n.Add("Chrome cancelled this download. The link may have expired, a browser safety check may have intervened, or the user may have cancelled. Check the verification browser's download message.", "Chrome 取消了本次下载。可能是链接失效、浏览器安全检查或用户取消。请查看独立 Chrome 的下载提示。", "Chrome 已取消本次下載，可能是連結失效、瀏覽器安全檢查或使用者取消。請查看驗證瀏覽器的下載提示。");
            I18n.Add("Start the app's independent Chrome browser first.", "请先启动本程序的独立 Chrome 浏览器。", "請先啟動本程式的獨立 Chrome 瀏覽器。");
            I18n.Add("Google Chrome was not found. Install Chrome first. This app does not install or take over other browsers.", "未找到 Google Chrome。请先安装 Chrome；本程序不会安装或接管其他浏览器。", "找不到 Google Chrome，請先安裝 Chrome；本程式不會安裝或接管其他瀏覽器。");
            I18n.Add("Only normal HTTP/HTTPS page or download links without embedded credentials are supported.", "只支持正常的 HTTP/HTTPS 网页或下载链接，不能包含账号密码。", "僅支援一般 HTTP/HTTPS 網頁或下載連結，不得包含帳號密碼。");
            I18n.Add("The browser profile folder contains an invalid character.", "浏览器资料目录含有无效字符。", "瀏覽器設定檔資料夾含有無效字元。");
            I18n.Add("Too many files have this name in the download folder. Organize the folder and retry.", "下载目录中的同名文件过多，请整理后重试。", "下載資料夾中同名檔案過多，請整理後重試。");
            I18n.Add("Chrome {0}: {1}", "Chrome {0}：{1}", "Chrome {0}：{1}");
        }
    }
}
