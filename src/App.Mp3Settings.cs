// YRT-GPT. Bind download choices to the encoder and download service.
using System;
using System.Linq;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private void AddMp3EncodingSettings()
        {
            BeginSettingsGroup("MP3 encoding", "SettingsMp3Encoding");
            var options = service.DownloadMp3Encoding;
            var mode = SettingsChoice("SettingsMp3Mode", new[] { "Automatic (preserve original MP3)",
                "Constant bitrate (CBR)", "Variable bitrate (VBR)" }, (int)options.Mode, index =>
                SaveMp3Choice(previous => new Mp3EncodingOptions((Mp3EncodingMode)index, previous.BitrateKbps, previous.Quality, previous.TagMode)));
            AddSettingsField("MP3 bitrate mode", mode, "Automatic keeps the original encoding when the source is already MP3.");
            var rates = Mp3EncodingOptions.BitratesKbps;
            var cbr = SettingsChoice("SettingsMp3Cbr", rates.Select(x => x + " kbps").ToArray(),
                Array.IndexOf(rates, options.BitrateKbps), index =>
                SaveMp3Choice(previous => new Mp3EncodingOptions(previous.Mode, rates[index], previous.Quality, previous.TagMode)));
            AddSettingsField("CBR bitrate", cbr, "A higher fixed bitrate usually makes the file larger.");
            var vbr = SettingsChoice("SettingsMp3Vbr", Enumerable.Range(0, 10).Select(x => x == 0 ?
                I18n.T("0 · highest quality") : x == 9 ? I18n.T("9 · smallest file") : x.ToString()).ToArray(),
                options.Quality, index =>
                SaveMp3Choice(previous => new Mp3EncodingOptions(previous.Mode, previous.BitrateKbps, index, previous.TagMode)));
            AddSettingsField("VBR quality", vbr, "A lower number gives higher quality. The bitrate varies with the audio.");
            var tag = SettingsChoice("SettingsMp3Tags", new[] { "Automatic", "ID3v1", "ID3v2.3 (UTF-16)", "ID3v2.4 (UTF-8)", "No tags" },
                (int)options.TagMode, index =>
                SaveMp3Choice(previous => new Mp3EncodingOptions(previous.Mode, previous.BitrateKbps, previous.Quality, (Mp3TagMode)index)));
            AddSettingsField("MP3 tag format", tag, "Try ID3v2.3 if an older player cannot read the song information.");
            bool mp3 = !busy && String.Equals(service.DownloadFormat, "mp3", StringComparison.OrdinalIgnoreCase);
            tag.Enabled = mode.Enabled = mp3;
            cbr.Enabled = mp3 && options.Mode == Mp3EncodingMode.Cbr;
            vbr.Enabled = mp3 && options.Mode == Mp3EncodingMode.Vbr;
        }

        private void RefreshMp3EditorControls()
        {
            var mode = FindSettingsControl<ComboBox>("SettingsMp3Mode");
            if (mode == null) return;
            var cbr = FindSettingsControl<ComboBox>("SettingsMp3Cbr");
            var vbr = FindSettingsControl<ComboBox>("SettingsMp3Vbr");
            var tag = FindSettingsControl<ComboBox>("SettingsMp3Tags");
            if (cbr == null || vbr == null || tag == null) return;
            bool mp3 = !busy && !closing && String.Equals(service.DownloadFormat, "mp3", StringComparison.OrdinalIgnoreCase);
            var options = service.DownloadMp3Encoding;
            tag.Enabled = mode.Enabled = mp3;
            cbr.Enabled = mp3 && options.Mode == Mp3EncodingMode.Cbr;
            vbr.Enabled = mp3 && options.Mode == Mp3EncodingMode.Vbr;
        }

        private void SaveMp3Choice(Func<Mp3EncodingOptions, Mp3EncodingOptions> update)
        {
            var previous = service.DownloadMp3Encoding;
            service.DownloadMp3Encoding = update(previous);
            if (SaveSettings()) { RefreshMp3EditorControls(); return; }
            service.DownloadMp3Encoding = previous;
            RebuildSettingsPage();
            ShowSettingsSaveError();
        }

        private void AddDownloadFilePreferences()
        {
            BeginSettingsGroup("File organization and attachments", "SettingsDownloadFiles");
            var options = service.DownloadFiles;
            AddSettingsField("Organize downloads", SettingsChoice("SettingsDownloadGrouping",
                new[] { "One folder", "Folder by artist", "Folder by album" }, (int)options.FolderRule, index =>
                SaveDownloadFileChoice(previous => new DownloadFileOptions((DownloadFolderRule)index, previous.FileNameRule,
                    previous.DownloadLyrics, previous.DownloadArtwork))));
            AddSettingsField("Audio filename", SettingsChoice("SettingsDownloadNaming",
                new[] { "Track title", "Artist - Track title", "Track title - Artist" }, (int)options.FileNameRule, index =>
                SaveDownloadFileChoice(previous => new DownloadFileOptions(previous.FolderRule, (DownloadFileNameRule)index,
                    previous.DownloadLyrics, previous.DownloadArtwork))));
            AddSettingsToggle("Also save lyrics", "SettingsDownloadSidecarLyrics", () => service.DownloadFiles.DownloadLyrics,
                enabled => { var p = service.DownloadFiles; service.DownloadFiles = new DownloadFileOptions(p.FolderRule, p.FileNameRule, enabled, p.DownloadArtwork); });
            AddSettingsToggle("Also save album artwork", "SettingsDownloadSidecarArtwork", () => service.DownloadFiles.DownloadArtwork,
                enabled => { var p = service.DownloadFiles; service.DownloadFiles = new DownloadFileOptions(p.FolderRule, p.FileNameRule, p.DownloadLyrics, enabled); });
        }

        private void SaveDownloadFileChoice(Func<DownloadFileOptions, DownloadFileOptions> update)
        {
            var previous = service.DownloadFiles;
            service.DownloadFiles = update(previous);
            if (SaveSettings()) return;
            service.DownloadFiles = previous;
            RebuildSettingsPage();
            ShowSettingsSaveError();
        }
    }
}

