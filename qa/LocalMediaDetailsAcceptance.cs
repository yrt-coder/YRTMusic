// YRT-GPT. Check the native local list against owned recordings on Windows.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]

internal static class LocalMediaDetailsAcceptance
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<object> checks = new List<object>();
    private static MainForm form;
    private static string output;
    private static Exception failure;

    [STAThread]
    private static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]);
        string application = typeof(MainForm).Assembly.Location;
        string applicationHash = Hash(application);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
        {
            if (failure == null) failure = e.Exception;
            Call("RequestExit");
        };
        string data = Path.Combine(output, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"),
            new JavaScriptSerializer().Serialize(new { Language = "en", CacheDirectory = Path.Combine(output, "Cache") }));
        try
        {
            using (form = new MainForm(data, Path.Combine(output, "Downloads")))
            {
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Shown += async delegate
                {
                    try { await TestAsync(); }
                    catch (Exception error) { failure = error; }
                    finally { if (!form.IsDisposed) Call("RequestExit"); }
                };
                Application.Run(form);
            }
        }
        catch (Exception error) { failure = error; }
        string after = Hash(application);
        bool passed = failure == null && applicationHash == after;
        File.WriteAllText(Path.Combine(output, "LocalMediaDetailsAcceptance.json"),
            new JavaScriptSerializer().Serialize(new
            {
                schemaVersion = 1, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
                applicationSha256 = applicationHash, applicationSha256After = after, executionScope = "WindowsHostOffscreen",
                fixtureOnly = true, passed = passed, error = failure == null ? null : failure.ToString(),
                checks = checks, checkedAtUtc = DateTime.UtcNow.ToString("o")
            }));
        Console.WriteLine("Local media details: " + checks.Count + " checks, passed: " + passed);
        return passed ? 0 : 1;
    }

    private static async Task TestAsync()
    {
        Check(await UntilAsync(() => !Field<bool>("libraryOperation")), "Initial library maintenance finishes");
        string localPath = MakeWav("Local fixture.wav", 5, "Local album");
        string downloadedPath = MakeWav("Converted download.wav", 7, "Saved album");
        string missingPath = MakeWav("Missing fixture.wav", 9);
        LibraryStore library = Field<LibraryStore>("library");
        library.ImportFile(localPath, "Local fixture", "Fixture");
        library.RecordDownloaded(new MusicItem
        {
            ProviderId = "gequhai", SourceId = "2213", SourcePage = "https://www.gequhai.com/play/2213",
            Title = "Converted download", Artist = "Fixture", FilePath = downloadedPath,
            State = "Completed", DurationSeconds = 39, TotalBytes = 37
        });
        library.ImportFile(missingPath, "Missing fixture", "Fixture");
        File.Delete(missingPath);
        DataGridView grid = Field<DataGridView>("results");
        Check(!grid.Columns["Size"].Visible, "Search hides local file size");
        Check(grid.Columns.Contains("Album") && !grid.Columns["Album"].Visible, "Search hides the local Album column");
        Call("ShowLibraryPage", "Local");
        Check(grid.Columns["Duration"] is DataGridViewTextBoxColumn && grid.Columns["Duration"].Visible &&
            grid.Columns["Duration"].ReadOnly && grid.Columns["Size"] is DataGridViewTextBoxColumn && grid.Columns["Size"].Visible &&
            grid.Columns["Size"].ReadOnly, "Local duration and size are read-only text columns");
        Check(await UntilAsync(() => Value("Local fixture", "Duration") == "0:05" && Value("Local fixture", "Size") == ByteLabel(localPath)),
            "Previously imported file has probed audio duration and real byte length");
        Check(await UntilAsync(() => Value("Converted download", "Duration") == "0:07" && Value("Converted download", "Size") == ByteLabel(downloadedPath)),
            "Converted download shows output file length and duration rather than source descriptors");
        Check(grid.Columns["Album"].Visible && grid.Columns["Album"].ReadOnly &&
            await UntilAsync(() => Value("Local fixture", "Album") == "Local album" && Value("Converted download", "Album") == "Saved album"),
            "Local songs and saved downloads show their actual embedded album tags");
        Check(await UntilAsync(() => Value("Missing fixture", "State") == "Missing file"),
            "Missing local file is identified in the status cell");
        Check(Value("Missing fixture", "Duration") == "—" && Value("Missing fixture", "Size") == "—",
            "Missing file shows no fabricated duration or size");
        MakeWav("Missing fixture.wav", 11);
        Check(await UntilAsync(() => Value("Missing fixture", "Duration") == "0:11" && Value("Missing fixture", "Size") == ByteLabel(missingPath) &&
            Value("Missing fixture", "State") == "Completed"), "Restored file refreshes missing status and details");
        Check(Value("Missing fixture", "Album") == "", "Untagged audio leaves Album blank");
        MakeWav("Local fixture.wav", 13, "Replacement album");
        Check(await UntilAsync(() => Value("Local fixture", "Duration") == "0:13" && Value("Local fixture", "Size") == ByteLabel(localPath)),
            "A replaced file invalidates cached size and duration");
        Check(await UntilAsync(() => Value("Local fixture", "Album") == "Replacement album"),
            "A replaced file invalidates the old album tag");
        Call("ShowLibraryPage", "Downloaded");
        Check(grid.Columns["Size"].Visible && grid.Rows.Count == 1 && Value("Converted download", "Size") == ByteLabel(downloadedPath) &&
            Value("Converted download", "Duration") == "0:07", "Downloaded tab reuses current output-file metadata");
        Check(grid.Columns["Album"].Visible && Value("Converted download", "Album") == "Saved album",
            "Downloaded tab displays the saved file's Album");
        await CheckEmbeddedArtwork(library);
        await CheckMalformedMedia(library);
        MusicItem known = AudioSources.CreateDirectItem("https://example.com/known.mp3", "Known transfer", "Fixture");
        known.State = "Downloading";
        known.TotalBytes = 4096;
        known.DurationSeconds = 17;
        MusicItem unknown = AudioSources.CreateDirectItem("https://example.com/unknown.mp3", "Unknown transfer", "Fixture");
        unknown.State = "Downloading";
        unknown.ReceivedBytes = 1024;
        Field<List<MusicItem>>("pendingDownloads").AddRange(new[] { known, unknown });
        Call("ShowLibraryPage", "Active");
        Check(!grid.Columns["Album"].Visible, "Active downloads hide the saved file Album column");
        Check(grid.Columns["Size"].Visible && Value("Known transfer", "Duration") == "0:17" &&
            Value("Known transfer", "Size") == "4.0 KB", "Active tab shows reported total and duration as plain text");
        Check(Value("Unknown transfer", "Duration") == "—" && Value("Unknown transfer", "Size") == "—",
            "Active tab leaves unknown total and duration blank");
        Call("ShowLibraryPage", "Favorites");
        Check(!grid.Columns["Size"].Visible && !grid.Columns["Album"].Visible, "Favorites hides local file Size and Album");
    }

    private static async Task CheckEmbeddedArtwork(LibraryStore library)
    {
        string silence = MakeWav("Embedded cover audio.wav", 3);
        string art = Path.Combine(output, "Original cover.png");
        string music = Path.Combine(output, "Embedded cover.mp3");
        using (var image = new Bitmap(360, 200))
        {
            using (Graphics graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.MediumBlue);
                graphics.FillRectangle(Brushes.Gold, 100, 65, 160, 70);
            }
            image.Save(art, ImageFormat.Png);
        }
        EncodeArtworkFixture(silence, art, music);
        library.ImportFile(music, "Embedded cover", "Fixture");
        Call("ShowLibraryPage", "Local");
        MethodInfo find = typeof(MainForm).GetMethod("FindLocalMediaArtwork", Private);
        Check(find != null, "Local library exposes a decoded thumbnail for genuine embedded artwork");
        MusicItem item = Field<BindingList<MusicItem>>("libraryItems").Single(row => row.FilePath == music);
        Bitmap cover = null;
        Check(await UntilAsync(() => (cover = (Bitmap)find.Invoke(form, new object[] { item })) != null),
            "Actual embedded MP3 cover becomes available from the visible local row");
        Color center = cover.GetPixel(cover.Width / 2, cover.Height / 2);
        Color corner = cover.GetPixel(2, 2);
        Check(cover.Width == 192 && cover.Height == 192 && center.R > 220 && center.G > 170 && corner.B > 115,
            "Artwork is cropped to a bounded thumbnail with the real center and background pixels");
        EncodeArtworkFixture(silence, null, music);
        Check(await UntilAsync(() => find.Invoke(form, new object[] { item }) == null),
            "Replacing an audio file with a coverless version invalidates its old thumbnail");
    }

    private static void EncodeArtworkFixture(string audio, string art, string destination)
    {
        string ffmpeg = Path.Combine(Path.GetDirectoryName(typeof(MainForm).Assembly.Location), "Components", "YouTube", "ffmpeg.exe");
        string arguments = "-v error -nostdin -y -i " + Quote(audio);
        if (art != null) arguments += " -i " + Quote(art) + " -map 0:a -map 1:v -c:v copy -disposition:v:0 attached_pic";
        using (Process process = Process.Start(new ProcessStartInfo
        {
            FileName = ffmpeg, Arguments = arguments + " -c:a libmp3lame " + Quote(destination),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        }))
        {
            string errors = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000) || process.ExitCode != 0)
                throw new IOException("The owned audio fixture could not be encoded: " + errors);
        }
    }

    private static async Task CheckMalformedMedia(LibraryStore library)
    {
        string badFile = Path.Combine(output, "Malformed fixture.mp3");
        File.WriteAllText(badFile, "Owned fixture that the audio reader must reject.", Encoding.ASCII);
        library.ImportFile(badFile, "Malformed fixture", "Fixture");
        Call("ShowLibraryPage", "Local");
        var cache = Field<System.Collections.IDictionary>("localMediaDetails");
        Check(await UntilAsync(() =>
        {
            object details = cache[badFile];
            if (details == null) return false;
            FieldInfo retry = details.GetType().GetField("NextProbeUtc", Private);
            return (DateTime)retry.GetValue(details) > DateTime.UtcNow;
        }), "The library stays responsive when the audio probe rejects a malformed local file");
        Check(Value("Malformed fixture", "Duration") == "—" && Value("Malformed fixture", "Album") == "",
            "Malformed audio does not display synthesized duration or album");
    }

    private static string Quote(string path) { return "\"" + path + "\""; }

    private static string ByteLabel(string path)
    { return (string)typeof(MainForm).GetMethod("FormatBytes", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { new FileInfo(path).Length }); }

    private static string Value(string title, string column)
    {
        DataGridView grid = Field<DataGridView>("results");
        var rows = Field<BindingList<MusicItem>>("libraryItems");
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Title == title && i < grid.RowCount) return Convert.ToString(grid.Rows[i].Cells[column].FormattedValue);
        return "";
    }

    private static async Task<bool> UntilAsync(Func<bool> ready)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < 14000)
        {
            if (ready()) return true;
            await Task.Delay(50);
        }
        return ready();
    }

    private static string MakeWav(string name, int seconds, string album = null)
    {
        string path = Path.Combine(output, name);
        const int rate = 16000, bytes = 2;
        int sampleBytes = seconds * rate * bytes;
        byte[] albumTag = album == null ? null : Encoding.ASCII.GetBytes(album + "\0");
        int albumPadding = albumTag == null ? 0 : albumTag.Length % 2;
        int extraBytes = albumTag == null ? 0 : 20 + albumTag.Length + albumPadding;
        using (var writer = new BinaryWriter(new FileStream(path, FileMode.Create, FileAccess.Write)))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + sampleBytes + extraBytes);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * bytes);
            writer.Write((short)bytes); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(sampleBytes);
            writer.Write(new byte[sampleBytes]);
            if (albumTag != null)
            {
                writer.Write(Encoding.ASCII.GetBytes("LIST"));
                writer.Write(extraBytes - 8);
                writer.Write(Encoding.ASCII.GetBytes("INFOIPRD"));
                writer.Write(albumTag.Length);
                writer.Write(albumTag);
                if (albumPadding != 0) writer.Write((byte)0);
            }
        }
        return path;
    }

    private static T Field<T>(string name)
    { return (T)typeof(MainForm).GetField(name, Private).GetValue(form); }
    private static object Call(string name, params object[] args)
    { return typeof(MainForm).GetMethod(name, Private).Invoke(form, args); }
    private static string Hash(string path)
    { using (var sha = SHA256.Create()) using (var input = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""); }
    private static void Check(bool passed, string name)
    {
        checks.Add(new { name = name, passed = passed });
        if (!passed) throw new InvalidOperationException(name);
    }
}
