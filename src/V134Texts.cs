// YRT-GPT. Current-version help and concise platform-neutral text.
namespace YrtMusic
{
    internal static class V134Texts
    {
        internal static void Register()
        {
            I18n.Add("Cache speed", "缓存速度", "快取速度");
            I18n.Add("Steady", "稳速", "穩速");
            I18n.Add("Fast", "快速", "快速");
            I18n.Add("The website asks you to wait {0} seconds before trying this song again.", "网站要求等待 {0} 秒后再试。", "網站要求等待 {0} 秒後再試。");
            I18n.Add("The website is limiting preview requests. Try again later.", "网站暂时限制试听请求，请稍后再试。", "網站暫時限制試聽請求，請稍後再試。");
            I18n.Add("Cache folder changed; some old files are still in use.", "缓存位置已更改；部分旧文件仍被占用，可稍后清理。", "快取位置已變更；部分舊檔案仍被佔用，可稍後清理。");
            I18n.Add("0 = unlimited. Clears least recently used cache; keeps playing audio.", "0 表示不限；当前结果可临时超限，之后清理最久未用项。", "0 表示不限；目前結果可暫時超限，之後清理最久未用項。");
            I18n.Add("Buffering this source securely before playback...", "正在准备音频，完成后播放…", "正在準備音訊，完成後播放…");
            I18n.Add("This source needs encrypted buffering before playback. Enable the audio cache and try again.", "此音源需要先准备完整缓存，请检查缓存位置后重试。", "此音源需要先準備完整快取，請檢查快取位置後重試。");
            I18n.Add(I18n.HelpTextKey, "选择 gequhai、YouTube 或音频网址，在软件内搜索、试听和下载。\r\n\r\n下载按钮旁可选 MP3、FLAC、WAV、M4A、AAC、OGG，默认 MP3。转换格式不会提高来源音质。\r\n\r\n搜索结果会在后台缓存。下载优先使用现有缓存并保留缓存，方便再次试听。缓存文件不再加密；可在缓存设置中通过“浏览…”选择位置。\r\n\r\n当前结果允许临时超过容量上限，离开这批结果后再优先清理最久未使用的缓存。歌曲播放结束后自动停止，循环按钮默认关闭。", "選擇 gequhai、YouTube 或音訊網址，在軟體內搜尋、試聽和下載。\r\n\r\n下載按鈕旁可選 MP3、FLAC、WAV、M4A、AAC、OGG，預設 MP3。轉換格式不會提高來源音質。\r\n\r\n搜尋結果會在背景快取。下載優先使用現有快取並保留快取，方便再次試聽。快取檔案不再加密；可在快取設定中透過「瀏覽…」選擇位置。\r\n\r\n目前結果允許暫時超過容量上限，離開這批結果後再優先清理最久未使用的快取。歌曲播放結束後自動停止，循環按鈕預設關閉。");
        }
    }
}
