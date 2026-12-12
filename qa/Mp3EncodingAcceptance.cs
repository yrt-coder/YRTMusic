// YRT-GPT. Exercise the audio export path with real bundled FFmpeg/ffprobe binaries.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using YrtMusic;

internal static class Mp3EncodingAcceptance
{
    private static int Main(string[] args)
    {
        try
        {
            string root = Path.GetFullPath(args[0]), ffmpeg = args[1], ffprobe = args[2];
            Directory.CreateDirectory(root);
            string wave = Path.Combine(root, "input.wav"), source = Path.Combine(root, "input.mp3");
            MakeWave(wave);
            string cover = Path.Combine(root, "cover.png");
            using (var image = new Bitmap(4, 4))
            {
                image.SetPixel(0, 0, Color.Red);
                image.Save(cover, ImageFormat.Png);
            }
            Run(ffmpeg, "-v error -nostdin -i " + Quote(wave) + " -s:v 4x4 -i " + Quote(cover) +
                " -map 0:a:0 -map 1:v:0 -c:a libmp3lame -b:a 96k -c:v copy -disposition:v attached_pic" +
                " -metadata title=Fixture -metadata artist=Tester -metadata album=Album -metadata composer=測試歌詞 " + Quote(source));
            byte[] before = File.ReadAllBytes(source);
            string automatic = Save(root, ffmpeg, ffprobe, source, "Automatic", 192, 2);
            Require(before.SequenceEqual(File.ReadAllBytes(automatic)), "Automatic retains a tagged MP3 byte-for-byte");
            string cbr = Save(root, ffmpeg, ffprobe, source, "Cbr", 192, 2);
            Require(!before.SequenceEqual(File.ReadAllBytes(cbr)), "Explicit CBR re-encodes the existing MP3 source");
            string cbrLow = Save(root, ffmpeg, ffprobe, source, "Cbr", 64, 2);
            Require(IsCbr(cbr, ffprobe, 192) && IsCbr(cbrLow, ffprobe, 64), "CBR frames use the selected 192 and 64 kbps");
            string vbrHigh = Save(root, ffmpeg, ffprobe, source, "Vbr", 192, 0);
            string vbrLow = Save(root, ffmpeg, ffprobe, source, "Vbr", 192, 9);
            Require(PacketSizes(vbrHigh, ffprobe).Distinct().Count() > 2 &&
                new FileInfo(vbrHigh).Length > new FileInfo(vbrLow).Length, "VBR varies frame sizes and obeys the selected quality");
            Require(before.SequenceEqual(File.ReadAllBytes(source)), "The cached source stays unchanged");
            VerifyTags(root, ffmpeg, ffprobe, source);
            VerifyCompanions(root, ffprobe, source, cover, before);
            Console.WriteLine("PASS: automatic MP3 copy, 64/192 kbps CBR, VBR quality 0/9, actual tags, cache, album paths and companion files (" +
                (Environment.Is64BitProcess ? "x64" : "x86") + ").");
            return 0;
        }
        catch (Exception failure) { Console.Error.WriteLine(failure); return 1; }
    }

    private static string Save(string root, string ffmpeg, string ffprobe, string source, string mode, int bitrate, int quality, string tagMode = "Automatic")
    {
        var item = new MusicItem { Title = "Fixture", Artist = "Tester", DurationSeconds = 6 };
        Func<Stream> openSource = () => File.OpenRead(source);
        object[] arguments = { item, root, AudioFormat.Mp3, openSource, new FileInfo(source).Length, "audio/mpeg",
            ffmpeg, ffprobe, CancellationToken.None, null };
        Type optionsType = typeof(AudioConversionService).Assembly.GetType("YrtMusic.Mp3EncodingOptions");
        if (optionsType == null)
            return AudioConversionService.SaveWithToolsAsync(item, root, AudioFormat.Mp3, openSource,
                new FileInfo(source).Length, "audio/mpeg", ffmpeg, ffprobe, CancellationToken.None, null).GetAwaiter().GetResult();
        object options = Options(mode, bitrate, quality, tagMode);
        MethodInfo export = typeof(AudioConversionService).GetMethods().Single(method =>
            method.Name == "SaveWithToolsAsync" && method.GetParameters().Length == 12);
        return ((Task<string>)export.Invoke(null, arguments.Concat(new[] { options, null }).ToArray())).GetAwaiter().GetResult();
    }

    private static void VerifyTags(string root, string ffmpeg, string ffprobe, string source)
    {
        string id3v1 = Save(root, ffmpeg, ffprobe, source, "Automatic", 192, 2, "Id3v1");
        string id3v23 = Save(root, ffmpeg, ffprobe, source, "Automatic", 192, 2, "Id3v23");
        string id3v24 = Save(root, ffmpeg, ffprobe, source, "Automatic", 192, 2, "Id3v24");
        string noTags = Save(root, ffmpeg, ffprobe, source, "Automatic", 192, 2, "None");
        byte[] tag1 = File.ReadAllBytes(id3v1), tag23 = File.ReadAllBytes(id3v23);
        byte[] tag24 = File.ReadAllBytes(id3v24), bare = File.ReadAllBytes(noTags);
        Require(!HasMark(tag1, 0, "ID3") && HasMark(tag1, tag1.Length - 128, "TAG"), "ID3v1 writes a footer without ID3v2");
        Require(HasMark(tag23, 0, "ID3") && tag23[3] == 3, "ID3v2.3 writes an actual version 2.3 header");
        Require(HasMark(tag24, 0, "ID3") && tag24[3] == 4, "ID3v2.4 writes an actual version 2.4 header");
        Require(TextFrameEncoding(tag23, "TCOM") == 1, "ID3v2.3 writes non-ASCII text in UTF-16");
        Require(TextFrameEncoding(tag24, "TCOM") == 3, "ID3v2.4 writes non-ASCII text in UTF-8");
        Require(!HasMark(bare, 0, "ID3") && !HasMark(bare, bare.Length - 128, "TAG"), "No tags suppresses both ID3 headers");
        Require(PacketSizes(source, ffprobe).SequenceEqual(PacketSizes(noTags, ffprobe)), "Tag changes preserve existing MP3 frames");
    }

    private static int TextFrameEncoding(byte[] bytes, string frame)
    {
        int end = 10 + (bytes[6] << 21) + (bytes[7] << 14) + (bytes[8] << 7) + bytes[9];
        for (int at = 10; at + 10 < end && bytes[at] != 0;)
        {
            int size = bytes[3] == 3
                ? (bytes[at + 4] << 24) + (bytes[at + 5] << 16) + (bytes[at + 6] << 8) + bytes[at + 7]
                : (bytes[at + 4] << 21) + (bytes[at + 5] << 14) + (bytes[at + 6] << 7) + bytes[at + 7];
            if (HasMark(bytes, at, frame)) return bytes[at + 10];
            at += size + 10;
        }
        return -1;
    }

    private static bool HasMark(byte[] data, int start, string value)
    {
        for (int index = 0; index < value.Length; index++)
            if (data[start + index] != (byte)value[index]) return false;
        return true;
    }

    private static void VerifyCompanions(string root, string ffprobe, string source, string cover, byte[] original)
    {
        const string url = "https://www.gequhai.com/play/480";
        const string timed = "[00:00.00]Owned morning rises softly\n[00:01.25]Owned river follows home\n";
        const BindingFlags nonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var item = new MusicItem { Title = "Fixture", Artist = "Tester", SourcePage = url, DurationSeconds = 6 };
        AudioCacheIdentity identity = AudioSources.Identity(item);
        string outDir = Path.Combine(root, "Exports"), album = Path.Combine(outDir, "Album");
        Directory.CreateDirectory(album);
        string oldLyrics = Path.Combine(album, "Tester - Fixture.lrc");
        File.WriteAllText(oldLyrics, "Keep me");
        string cacheRoot = Path.Combine(root, "Cache");
        var document = new ExperimentalLyricsDocument(timed, "lrc", url, "Owned fixture");
        Func<MusicItem, CancellationToken, Task<ExperimentalLyricsDocument>> lyricProvider = (song, token) => Task.FromResult(document);
        var lyricsConstructor = typeof(ExperimentalLyricsClient).GetConstructor(nonPublicInstance, null, new[] { lyricProvider.GetType() }, null);
        using (var lyrics = (ExperimentalLyricsClient)lyricsConstructor.Invoke(new object[] { lyricProvider }))
            Require(lyrics.FetchAsync(item, cacheRoot, CancellationToken.None).GetAwaiter().GetResult().Status ==
                ExperimentalLyricsStatus.Found, "Fixture lyrics were cached locally");

        using (var store = new AudioCacheStore(cacheRoot, 0, 0))
        using (var service = new MusicService(Path.Combine(root, "Data")))
        {
            var metadata = new CacheWriteMetadata(identity, item.Title, item.Artist, "audio/mpeg") { ExpectedLength = original.Length };
            using (Stream input = File.OpenRead(source))
                store.StoreAsync(metadata, input, CancellationToken.None).GetAwaiter().GetResult();
            var leaseConstructor = typeof(DownloadAudioSource).GetConstructor(nonPublicInstance, null,
                new[] { typeof(AudioCacheReadLease), typeof(Action) }, null);
            Func<MusicItem, CancellationToken, Action<long, long>, Task<DownloadAudioSource>> acquire = (song, token, progress) =>
            {
                AudioCacheReadLease lease;
                Require(store.TryAcquire(AudioSources.Identity(song), out lease), "Actual cache lease is available");
                return Task.FromResult((DownloadAudioSource)leaseConstructor.Invoke(new object[] { lease, null }));
            };
            typeof(MusicService).GetField("AcquireDownloadSourceAsync", nonPublicInstance).SetValue(service, acquire);
            typeof(MusicService).GetField("PlaybackLyricsCacheRoot", nonPublicInstance).SetValue(service, cacheRoot);
            Type fileOptions = typeof(MusicService).Assembly.GetType("YrtMusic.DownloadFileOptions", true);
            object folder = Enum.Parse(typeof(MusicService).Assembly.GetType("YrtMusic.DownloadFolderRule", true), "Album");
            object name = Enum.Parse(typeof(MusicService).Assembly.GetType("YrtMusic.DownloadFileNameRule", true), "ArtistTitle");
            typeof(MusicService).GetField("DownloadFiles").SetValue(service, Activator.CreateInstance(fileOptions, folder, name, true, true));
            typeof(MusicService).GetField("DownloadMp3Encoding").SetValue(service, Options("Cbr", 320, 2, "Automatic"));
            service.DownloadAsync(new[] { item }, outDir, CancellationToken.None).GetAwaiter().GetResult();
            Require(item.State == "Completed", item.Detail);
            Require(item.FilePath == Path.Combine(album, "Tester - Fixture (2).mp3"), "Album folder, artist-first stem and existing sidecar collision");
            Require(IsCbr(item.FilePath, ffprobe, 320), "Normal service re-encodes leased MP3 at 320 kbps");
            Require(File.ReadAllText(oldLyrics) == "Keep me", "A pre-existing lyrics file stays unchanged");
            Require(File.ReadAllText(Path.ChangeExtension(item.FilePath, ".lrc")) == timed, "Verified lyrics match the final basename");
            byte[] savedCover = File.ReadAllBytes(Path.ChangeExtension(item.FilePath, ".png"));
            using (var saved = new Bitmap(new MemoryStream(savedCover)))
            using (var expected = new Bitmap(cover))
                Require(saved.Size == expected.Size && saved.GetPixel(0, 0) == expected.GetPixel(0, 0),
                    "Embedded artwork is saved at the original dimensions beside the audio");
            AudioCacheReadLease unchanged;
            Require(store.TryAcquire(identity, out unchanged), "Original MP3 cache entry remains available");
            using (unchanged)
            using (var actual = unchanged.OpenRead())
            using (var captured = new MemoryStream())
            {
                actual.CopyTo(captured);
                Require(original.SequenceEqual(captured.ToArray()), "MP3 cache entry bytes stay unchanged");
            }
        }
    }

    private static object Options(string mode, int bitrate, int quality, string tagMode)
    {
        Assembly app = typeof(AudioConversionService).Assembly;
        Type options = app.GetType("YrtMusic.Mp3EncodingOptions", true);
        object encodingMode = Enum.Parse(app.GetType("YrtMusic.Mp3EncodingMode", true), mode);
        if (tagMode == "Automatic") return Activator.CreateInstance(options, encodingMode, bitrate, quality);
        object tags = Enum.Parse(app.GetType("YrtMusic.Mp3TagMode", true), tagMode);
        return Activator.CreateInstance(options, encodingMode, bitrate, quality, tags);
    }

    private static bool IsCbr(string file, string probe, int kbps)
    {
        int sampleRate = Int32.Parse(Run(probe, "-v error -select_streams a:0 -show_entries stream=sample_rate -of csv=p=0 " +
            Quote(file)).Trim(), CultureInfo.InvariantCulture);
        int frameBytes = 144000 * kbps / sampleRate;
        int[] sizes = PacketSizes(file, probe);
        return sizes.Length > 20 && sizes.All(size => size == frameBytes || size == frameBytes + 1);
    }

    private static int[] PacketSizes(string file, string probe)
    {
        return Run(probe, "-v error -select_streams a:0 -show_entries packet=size -of compact=p=0:nk=1 " + Quote(file))
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Int32.Parse(line.Split('|')[0], CultureInfo.InvariantCulture)).ToArray();
    }

    private static void MakeWave(string path)
    {
        const int sampleRate = 22050, count = sampleRate * 6;
        var noise = new Random(20261121);
        using (var output = new BinaryWriter(File.Create(path)))
        {
            output.Write(new[] { 'R', 'I', 'F', 'F' }); output.Write(36 + 2 * count);
            output.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' }); output.Write(16);
            output.Write((short)1); output.Write((short)1); output.Write(sampleRate); output.Write(2 * sampleRate);
            output.Write((short)2); output.Write((short)16);
            output.Write(new[] { 'd', 'a', 't', 'a' }); output.Write(2 * count);
            for (int i = 0; i < count; i++)
            {
                int second = i / sampleRate;
                double tone = 9000 * Math.Sin(i * 2 * Math.PI * 440 / sampleRate);
                output.Write((short)(second == 0 || second == 5 ? 0 : second == 1 || second == 3 ? tone : noise.Next(-24000, 24001)));
            }
        }
    }

    private static string Run(string executable, string arguments)
    {
        using (var process = Process.Start(new ProcessStartInfo(executable, arguments)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
        {
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, Path.GetFileName(executable) + " exited " + process.ExitCode);
            return output;
        }
    }
    private static string Quote(string text) { return "\"" + text + "\""; }
    private static void Require(bool value, string detail) { if (!value) throw new InvalidOperationException(detail); }
}
