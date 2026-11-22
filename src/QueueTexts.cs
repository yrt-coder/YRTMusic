// YRT-GPT. Playback queue labels in the three supported interface languages.
namespace YrtMusic
{
    internal static class QueueTexts
    {
        internal static void Register()
        {
            I18n.Add("Playback queue", "播放队列", "播放佇列");
            I18n.Add("Close playback queue", "关闭播放队列", "關閉播放佇列");
            I18n.Add("Play next", "下一首播放", "下一首播放");
            I18n.Add("Add to playback queue", "添加到播放队列", "新增至播放佇列");
            I18n.Add("Remove from queue", "移出队列", "移出佇列");
            I18n.Add("Move up", "上移", "上移");
            I18n.Add("Move down", "下移", "下移");
            I18n.Add("Current track: {0}", "当前歌曲：{0}", "目前歌曲：{0}");
            I18n.Add("The playback queue is empty.", "播放队列为空。", "播放佇列目前是空的。");
            I18n.Add("{0} song(s) in queue", "队列中有 {0} 首歌", "佇列中有 {0} 首歌");
            I18n.Add("Could not save the playback queue.", "未能保存播放队列。", "無法儲存播放佇列。");
            I18n.Add("Another instance or a storage error prevents saving this playback queue.",
                "无法保存播放队列。请检查存储空间，或关闭另一个程序实例。",
                "無法儲存播放佇列。請檢查儲存空間，或關閉另一個程式執行個體。");
            I18n.Add("The saved playback queue could not be read. Its file has been kept.",
                "未能读取上次的播放队列，原文件已保留。", "無法讀取上次的播放佇列，原始檔案已保留。");
        }
    }
}
