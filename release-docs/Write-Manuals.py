"""YRT-GPT: write the concise three-language v1.4.0 x64 instructions."""
import json
from pathlib import Path

manuals = {
    'en': '''YRT Music v1.4.0
Formal publication date {publication_date} (Asia/Shanghai)

1. Choose gequhai, YouTube or an authorized audio URL. Enter an artist or song,
   search, then click a song cover to play or pause. YouTube loads more results
   as you scroll down. The MV button opens YouTube's player inside the app.
   Use its controls for playback, seeking, speed, captions and fullscreen.
   Downloaded videos use the built-in local player.
2. Choose a track and use the bottom player for previous/next, play/pause,
   seeking and volume. Cover artwork appears when available.
   The mode icon offers Shuffle, Play in order, Repeat one and Repeat playlist.
   Play in order is the initial default. It stops at the end of the list captured
   when you start playing. Repeat playlist returns to the first track.
   The app remembers the selected mode.
   Open the queue from the lower-right player icon. A song's menu can insert
   it as next or append it. Move or remove songs in the queue panel.
   The queue is kept across restarts.
3. Set the default format under Downloads and cache. MP3 is the default.
   Select constant or variable bitrate and the quality for MP3 downloads.
   The app reuses a complete source cache; the status stays Downloading while
   copying or converting. Existing destination files are not overwritten.
4. Source tags and supported cover artwork are retained. Missing fields are only
   filled from information explicitly supplied by the selected source. WAV/raw
   AAC tag support differs by player. FLAC/WAV cannot restore quality lost in
   a compressed source, and an excerpt cannot supply the rest of a recording.
5. Click the empty heart to like a track. A liked track has a red filled heart.
   The left sidebar opens search, liked songs, recently played and local and
   downloaded music. The bottom player remains available when you change views.
   Use the chevron to collapse or expand the sidebar. Playlists has separate
   views for playlists you created and playlists you marked as favorites.
   A song's menu includes Add to playlist and Download lyrics. Click the player
   cover or its Lyrics button to open the lyrics view. Timed lyrics highlight
   the current line; plain text can be scrolled.
6. Likes retain separate versions from different sources. Recently played records
   successful playback, keeps one entry per source track, and updates its date
   and position when replayed. The fixed limit is 500 unique tracks.
7. Local and downloads has Local songs, Downloaded and Downloading. Add audio
   files or manually choose a folder; the app does not scan the whole computer.
   Existing download history is imported. Duration and size are displayed when
   known. A missing file is marked as missing.
8. Removing an entry from Likes or Recently played only removes that record.
   Deleting a local/downloaded song moves the actual file into the app Recycle
   bin. Open it from Local and downloads. Restore supports multiple entries and
   uses a new name if the original filename is occupied. Manual permanent delete
   supports multiple entries and asks for confirmation.
9. Recycle bin retention defaults to 30 days; settings offer 60 days, 90 days or
   Never. Expiration is measured from deletion. Expired files are permanently
   removed only when the app starts or runs. No cleanup runs after the app exits.
10. Cache Settings offers a read-only path, Browse, Open folder and Clear cache.
    Browse selects a new path; migration must verify before the app switches.
    Cache audio is unencrypted and is independent of exported music/recycle bin.
11. Playback has priority. Background prefetch starts at the next song and
    fills earlier tracks after reaching the list end. Standard loading allows
    one background audio transfer. Extended preloading adds a second audio slot
    and prepares artwork and available lyrics in parallel. A source's wait
    applies before other tracks from that source continue. If opening fails,
    playback attempts recovery for the same song once before moving on.
    When gequhai has no online audio for that song, the app tries its public
    audition. An audition is played from a temporary file or playback cache.
    If both routes fail, the app shows an error and advances the queue.
12. Cache retention is 30/60/90 days or no time-based clearing. Capacity defaults
    to 5 GB; zero means unlimited. Current results may exceed it temporarily,
    then least-recently-used cleanup applies. Active audio remains protected.
13. Open Settings with the gear in the lower-left corner. Click a category or
    scroll to its section. General includes language, text size and theme.
    Set the lyrics destination under Downloads and cache. It defaults to
    Windows Music. Closing the window minimizes to the tray by default.
    Change this in General or quit from the tray menu. In General, enable the User
    Experience Improvement Program to keep technical diagnostics locally.
    Preview, export or clear them in the app. To share a report, review it first
    and submit it yourself on GitHub Issues.
14. General includes About, the change log and updates. Automatic update
    checks query GitHub releases and can be toggled. A locally newer version
    is shown separately from an equal version or an available newer release.
    A failed check does not mean this version is latest. The GitHub button opens
    the release page only when clicked; no automatic download or installation.
    A formal release date comes only from that same GitHub Release's published_at
    in Asia/Shanghai. An unpublished candidate has no assigned formal date.

Full source/artwork/installer source: Info/Source. Component licenses/source:
Components. Actual verification scope: Info/Verification. This delivery targets
x64 Windows. Uninstall keeps
user settings, cache, recycle bin and saved music. Back up anything you need.
''',
    'zh-CN': '''YRT音乐 v1.4.0
正式发布日期 {publication_date}（北京时间）

1. 选择 gequhai、YouTube 或授权音频网址，输入歌手或歌名，搜索后点歌曲封面播放或暂停。
   YouTube 结果滚动到底时继续加载。点 MV 可在软件内使用 YouTube 原生播放器，
   调节进度、倍速及字幕，也可全屏。下载后的视频使用本地播放器。
2. 点歌后使用底部播放栏切换上一首、播放或暂停、下一首，拖动进度或调节音量。
   有可用封面时会显示封面。点击模式图标可选随机播放、顺序播放、单曲循环或列表循环。
   首次默认顺序播放，按开始播放时的列表到末曲停止。列表循环到末曲后回到第一首。
   软件会记住已选模式。
   点底栏右侧图标打开播放队列。歌曲菜单可插入下一首或追加，队列内可调整顺序和移除歌曲。
   重新打开程序时会恢复队列。
3. 在「下载与缓存」选择默认下载格式，默认 MP3。MP3 可选择恒定码率或可变码率及对应质量。
   完整缓存会直接用于复制或转换，状态保持“下载中”。已有同名文件不会被覆盖。
4. 转换保留原音源已有的歌曲信息及格式支持的封面；缺失项仅用来源明确提供的
   信息补齐。WAV、原始 AAC 信息显示取决于播放器支持。转为 FLAC 或 WAV 不会
   恢复有损音源缺失的音质；来源片段也无法补齐为原始完整录音。
5. 点击空心爱心加入喜欢，喜欢后为实心红色爱心。通过左侧导航切换搜索、喜欢、
   最近播放、本地和下载。切换页面时底部播放栏仍可使用。
   点左下角箭头收起或展开侧栏。在「歌单」中管理自建歌单或收藏整张歌单。
   歌曲菜单提供加入歌单和下载歌词。点底栏封面或歌词按钮打开歌词页。
   有时间轴的歌词随播放高亮当前行，纯文本歌词可滚动查看。
6. 喜欢按来源和歌曲编号区分。最近播放仅记录成功开始播放的歌曲；同一来源
   的同一首保留一条，重播更新日期并排到最前，固定最多 500 首。
7. 本地和下载包含本地歌曲、已下载、正在下载，可手动添加文件或选择文件夹，
   旧下载记录会导入。已知的时长和大小直接显示，实际文件不存在时会显示缺失状态。
8. 在喜欢、最近播放中移除，仅删除相应记录。在本地和下载中删除，会将实际
   音乐文件移入软件回收站。可在本地和下载页打开回收站，单首或批量恢复。
   原位置已有同名文件时另用新名称保存，不覆盖。手动永久删除支持批量并需确认。
9. 回收站默认保留 30 天，可在设置中改为 60 天、90 天或不自动清理。
   从移入回收站起计时，仅在软件启动和运行期间永久删除过期项，退出后不执行。
10. 缓存设置提供只读路径、浏览、打开目标目录和清空缓存。更换目录需迁移并
    校验成功后才切换。缓存不加密，与下载文件和回收站分开管理。
11. 点歌优先播放。后台从下一首缓存到列表末尾，再补前面的歌曲。
    默认「标准加载」，允许 1 首背景音频；「扩展型预加载」允许 2 首，并行准备封面和可用歌词。
    来源要求等待时，等待后继续同一来源的其他歌曲。当前歌曲载入失败时先重试一次，再跳到下一首。
    歌曲海确认没有在线音源时，会尝试同一首歌的公开试听版。试听版从播放缓存或临时文件播放。
    两条途径都失败时会显示错误，并继续播放队列。
12. 缓存可保留 30／60／90 天或不按时间清理，默认上限 5 GB，填 0 表示不限。
    当前结果可临时超出上限，随后按最久未使用清理；正在使用的音频受保护。
13. 点击左下角齿轮打开设置。点击分类或上下滚动可定位相应功能。
    「常规设置」可修改语言、字号、主题和关闭窗口时的行为，也可从托盘菜单退出。
    「下载与缓存」可修改歌词目录，默认为 Windows 音乐文件夹。
    「常规设置」的「用户体验改进计划」可开启本机诊断。可预览、导出或清除记录。
    如需分享，先查看报告，再自行提交 GitHub Issue。
14. 「常规设置」内可查看关于、更新日志和更新设置。自动检查会查询 GitHub 正式发布，
    可手动关闭。检查结果分别显示有新版本、版本一致或
    本地版本较新。检查失败不表示当前已经是最新版。点击 GitHub 按钮后才打开发布页面，
    不会自动下载或安装。正式发布日期只取同一 GitHub Release 的 published_at，按
    上海时区显示；未正式发布的候选版不填写发布日期。

完整源码、原创图稿及安装器源码在 Info/Source；组件条款与源码材料在 Components。
实际检查范围见 Info/Verification。本次交付适用于 x64 Windows。
卸载保留设置、缓存、回收站及已保存音乐；需要的资料请自行备份。
''',
    'zh-TW': '''YRT音樂 v1.4.0
正式發佈日期 {publication_date}（北京時間）

1. 選擇 gequhai、YouTube 或授權音訊網址，輸入歌手或歌名，搜尋後點歌曲封面播放或暫停。
   YouTube 結果捲動到底時繼續載入。點選 MV 可在軟體內使用 YouTube 原生播放器，
   調整進度、倍速及字幕，也可全螢幕。下載後的影片使用本機播放器。正常操作均在軟體內完成。
2. 點歌後使用底部播放列切換上一首、播放或暫停、下一首，拖動進度或調整音量。
   有可用封面時會顯示封面。點選模式圖示可選隨機播放、順序播放、單曲循環或清單循環。
   首次預設順序播放，依開始播放時的清單在最後一首停止。清單循環則回到第一首。
   軟體會記住已選模式。
3. 在「下載與快取」選擇預設下載格式，預設 MP3。MP3 可選擇固定碼率或可變碼率及對應品質。
   完整快取會直接用於複製或轉換，狀態維持「下載中」。不覆寫已有同名檔案。
4. 轉換保留原音源已有的歌曲資訊及格式支援的封面；缺少項僅以來源明確提供的
   資訊補齊。WAV、原始 AAC 資訊顯示取決於播放器支援。轉為 FLAC 或 WAV 不會
   恢復有損音源缺失的音質；來源片段也無法補齊為原始完整錄音。
5. 點選空心愛心加入喜歡，喜歡後為實心紅色愛心。透過左側導覽切換搜尋、喜歡、
   最近播放、本機和下載。切換頁面時底部播放列仍可使用。
6. 喜歡依來源和歌曲編號區分。最近播放僅記錄成功開始播放的歌曲；同一來源
   的同一首保留一筆，重播更新日期並排到最前，固定最多 500 首。
7. 本機和下載包含本機歌曲、已下載、下載中，可手動新增檔案或選擇資料夾，
   舊下載記錄會匯入。已知的長度和大小直接顯示，實際檔案不存在時會顯示遺失狀態。
8. 在喜歡、最近播放中移除，僅刪除相應記錄。在本機和下載中刪除，會將實際
   音樂檔案移入軟體資源回收筒。可在本機和下載頁開啟，單首或批次還原。
   原位置已有同名檔案時另用新名稱儲存，不覆寫。手動永久刪除支援批次並需確認。
9. 資源回收筒預設保留 30 天，可在設定中改為 60 天、90 天或不自動清理。
   從移入起計時，僅在軟體啟動和執行期間永久刪除過期項，結束後不執行。
10. 快取設定提供唯讀路徑、瀏覽、開啟目標資料夾及清除快取。更換資料夾需搬移並
    驗證成功後才切換。快取不加密，與下載檔案和資源回收筒分開管理。
11. 點歌優先播放。背景從下一首快取到清單末尾，再補前面的歌曲。
    預設「標準載入」，允許 1 首背景音訊；「擴充型預先載入」允許 2 首，並行準備封面和可用歌詞。
    來源要求等候時，等候後繼續同一來源的其他歌曲。目前歌曲載入失敗時先重試一次，再跳到下一首。
    歌曲海確認沒有線上音源時，會嘗試同一首歌的公開試聽版。試聽版從播放快取或暫存檔播放。
    兩條途徑都失敗時會顯示錯誤，並繼續播放佇列。
12. 快取可保留 30／60／90 天或不依時間清除，預設上限 5 GB，填 0 表示不限。
    目前結果可暫時超出上限，隨後依最久未使用清除；使用中的音訊受保護。
13. 點選左下角齒輪開啟設定。點選分類或上下捲動可定位相應功能。
    「一般設定」可變更語言、字級、佈景主題和關閉視窗時的行為，也可從系統匣選單離開。
    「下載與快取」可修改歌詞資料夾，預設為 Windows 音樂資料夾。
    「一般設定」的「使用者體驗改進計畫」可開啟本機診斷。可預覽、匯出或清除記錄。
    如需分享，請先查看報告，再自行提交 GitHub Issue。
    點底部右側圖示開啟可編輯的播放佇列。歌曲選單提供加入歌單、插入下一首和下載歌詞。
    點底部封面或歌詞圖示開啟歌詞頁。有時間軸的歌詞會標示目前一行，純文字歌詞可捲動閱讀。
    在「歌單」中管理自建歌單或收藏整張歌單。左下角箭頭可收合或展開側欄。
14. 「一般設定」內可查看關於、更新日誌和更新設定。自動檢查會查詢 GitHub 正式發佈，
    可手動關閉。檢查結果分別顯示有新版本、版本相同或
    本機版本較新。檢查失敗不代表目前已是最新版。點選 GitHub 按鈕才開啟發佈頁面，
    不會自動下載或安裝。正式發佈日期僅取同一 GitHub Release 的 published_at，依
    上海時區顯示；尚未正式發佈的候選版不填寫發佈日期。

完整原始碼、原創圖稿及安裝器原始碼在 Info/Source；元件條款與原始碼材料在 Components。
實際檢查範圍見 Info/Verification。本次交付適用於 x64 Windows。
解除安裝保留設定、快取、資源回收筒及已儲存音樂；需要的資料請自行備份。
'''
}

metadata_path = Path(__file__).resolve().parents[1] / "release.json"
metadata = json.loads(metadata_path.read_text(encoding="utf-8-sig"))
if metadata["status"] != "Published" or not metadata["release_date"]:
    raise ValueError("A verified formal release date is required to generate these manuals.")
for language, text in manuals.items():
    rendered = text.replace("{publication_date}", metadata["release_date"])
    Path(__file__).with_name("Manual." + language + ".txt").write_text(rendered, encoding="utf-8")
print("Wrote the formal date into all three manuals.")
