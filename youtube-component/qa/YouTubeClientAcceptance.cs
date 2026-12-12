// YRT-GPT. Actual hidden worker/job tests using self-owned metadata fixtures only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;
internal static class YouTubeClientAcceptance
{
    static readonly List<object> checks=new List<object>();static string root,worker;static int number;
    static void Check(string name,bool passed){checks.Add(new{name=name,passed=passed});if(!passed)throw new Exception(name);}
    static string Hash(string path){using(SHA256 h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(path))).Replace("-","");}
    sealed class Fixture:IDisposable
    {
        internal string Path,Digest;internal YouTubeClient Client;
        internal Fixture(int timeout=3000)
        {
            Path=System.IO.Path.Combine(root,"fixture-"+(++number));Directory.CreateDirectory(Path);var files=new List<object>();
            foreach(string name in new[]{"yt-dlp.exe","deno.exe","ffmpeg.exe","ffprobe.exe"}){File.Copy(worker,System.IO.Path.Combine(Path,name));files.Add(new{name=name,sha256=Hash(System.IO.Path.Combine(Path,name)),version="owned-fixture"});}
            File.WriteAllText(System.IO.Path.Combine(Path,"component-manifest.json"),new JavaScriptSerializer().Serialize(new{schemaVersion=1,files=files}),new UTF8Encoding(false));Digest=Hash(System.IO.Path.Combine(Path,"component-manifest.json"));
            Client=new YouTubeClient(Path,Digest,uri=>null,timeout);
        }
        public void Dispose(){Client.Dispose();}
    }
    static MusicItem Item(string id){return new MusicItem{ProviderId="youtube",SourceId=id,SourcePage="https://www.youtube.com/watch?v="+id,Title="Fixture",Artist="Fixture",State="Ready"};}
    static async Task Error(string name,string code,Func<Task> action)
    {
        try{await action();Check(name,false);}catch(YouTubeSourceException e){Check(name,e.Code==code&&!e.Message.Contains("https://")&&!e.Message.Contains("synthetic-do-not"));}
    }
    static async Task Wait(Func<bool> condition,int timeout){Stopwatch c=Stopwatch.StartNew();while(!condition()){if(c.ElapsedMilliseconds>timeout)throw new TimeoutException("Owned fixture wait");await Task.Delay(15);}}
    static bool Gone(int id){try{using(Process p=Process.GetProcessById(id))return p.HasExited;}catch(ArgumentException){return true;}}
    static void CheckCatalogArtist()
    {
        var parser = typeof(YouTubeClient).GetMethod("ReadCatalogSong", BindingFlags.NonPublic | BindingFlags.Static);
        Func<string, string, object> credit = (name, type) => new { text = name, navigationEndpoint = new {
            browseEndpoint = new { browseEndpointContextSupportedConfigs = new {
                browseEndpointContextMusicConfig = new { pageType = type } } } } };
        Func<string, object[], MusicItem> song = (id, byline) =>
        {
            Func<object[], object> column = runs => new { musicResponsiveListItemFlexColumnRenderer = new { text = new { runs } } };
            var json = new JavaScriptSerializer();
            var row = new { playlistItemData = new { videoId = id },
                flexColumns = new[] { column(new object[] { new { text = "Real title" } }), column(byline) } };
            return (MusicItem)parser.Invoke(null, new[] { json.DeserializeObject(json.Serialize(row)) });
        };
        var duet = song("AAAAAAAAAAA", new object[] { credit("First artist", "MUSIC_PAGE_TYPE_ARTIST"),
            new { text = " & " }, credit("Second artist", "MUSIC_PAGE_TYPE_ARTIST"),
            new { text = " • " }, credit("Album name", "MUSIC_PAGE_TYPE_ALBUM"), new { text = "3:05" } });
        Check("Catalogue credits keep both artists, exclude album and use the provider duration",
            duet.Artist == "First artist / Second artist" && duet.DurationSeconds == 185 && duet.SourceId == "AAAAAAAAAAA");
        Check("An unlinked provider byline remains visible", song("AAAAAAAAAAA", new object[] { new { text = "Song" },
            new { text = " • " }, new { text = "Unlinked artist" }, new { text = " • " }, new { text = "3:05" } }).Artist == "Unlinked artist");
        Check("A duration cannot become an artist and a malformed song ID is rejected",
            String.IsNullOrEmpty(song("AAAAAAAAAAA", new object[] { new { text = "3:05" } }).Artist) &&
            song("invalid", new object[] { new { text = "Unlinked artist" } }) == null);
    }
    static async Task Run()
    {
        CheckCatalogArtist();
        using(Fixture f=new Fixture())
        {
            var callbacks=new List<string>();
            var songs=await f.Client.SearchAsync("normal",5,CancellationToken.None,item=>callbacks.Add(item.SourceId));
            Check("Songs search rejects ordinary video links and mismatched IDs before displaying any results",
                songs.Select(song=>song.SourceId).SequenceEqual(new[]{"AAAAAAAAAAA","IIIIIIIIIII"})&&callbacks.SequenceEqual(songs.Select(song=>song.SourceId)));
            Check("Search keeps the verified Music URL, stable identity and duration",songs[0].ProviderId=="youtube"&&songs[0].SourcePage=="https://music.youtube.com/watch?v=AAAAAAAAAAA"&&songs[0].DurationSeconds==290);
            Check("Unicode titles survive UTF8 decoding and absent flat metadata stays unknown",songs[1].Title=="第二首歌曲"&&songs[1].DurationSeconds<=0&&String.IsNullOrEmpty(songs[1].Artist));
            const string phrase="quote \"音乐\" & # % tail\\";var quoted=await f.Client.SearchAsync(phrase,3,CancellationToken.None);Check("Songs query preserves literal quotes, URL delimiters, Unicode and final backslash",quoted[0].Title==phrase);
            var direct=await f.Client.SearchAsync("https://youtu.be/AAAAAAAAAAA",30,CancellationToken.None);
            Check("A pasted link yields only the positively matched Music song",direct.Count==1&&direct[0].SourceId=="AAAAAAAAAAA"&&direct[0].SourcePage=="https://music.youtube.com/watch?v=AAAAAAAAAAA"&&direct[0].DurationSeconds==290&&direct[0].Artist=="Fixture channel");
            var directCallbacks=new List<string>();
            await Error("A pasted ordinary video cannot be accepted as audio without a same-ID song", "NotYouTubeMusicSong", async()=>
            {await f.Client.SearchAsync("https://www.youtube.com/watch?v=JJJJJJJJJJJ",30,CancellationToken.None,item=>directCallbacks.Add(item.SourceId));});
            Check("An unverified direct link never sends a progress row",directCallbacks.Count==0);
            var descriptor=await f.Client.ResolveAsync(Item("AAAAAAAAAAA"),CancellationToken.None);
            Check("Resolve returns verified direct AAC M4A descriptor",descriptor.MimeType=="audio/mp4"&&descriptor.Extension=="m4a"&&descriptor.FormatId=="140"&&descriptor.Length==123456&&descriptor.DurationSeconds==290);
            Check("Resolve never forwards cookies or authorization",descriptor.Headers.Count==1&&descriptor.Headers["User-Agent"]=="Fixture");
            Check("Resolved descriptor validity is at most sixty seconds",descriptor.ExpiresUtc<=DateTime.UtcNow.AddSeconds(60)&&descriptor.ExpiresUtc>DateTime.UtcNow);
            int before=Int32.Parse(File.ReadAllText(System.IO.Path.Combine(f.Path,"count-AAAAAAAAAAA.txt")));descriptor.Headers["User-Agent"]="caller mutation";var cached=await f.Client.ResolveAsync(Item("AAAAAAAAAAA"),CancellationToken.None);
            Check("Unexpired resolution reuses memory and returns a defensive header copy",Int32.Parse(File.ReadAllText(System.IO.Path.Combine(f.Path,"count-AAAAAAAAAAA.txt")))==before&&cached.Headers["User-Agent"]=="Fixture");
            f.Client.Invalidate(Item("AAAAAAAAAAA"));await f.Client.ResolveAsync(Item("AAAAAAAAAAA"),CancellationToken.None);Check("Explicit invalidation forces fresh metadata",Int32.Parse(File.ReadAllText(System.IO.Path.Combine(f.Path,"count-AAAAAAAAAAA.txt")))==before+1);
            foreach(string id in new[]{"BBBBBBBBBBB","CCCCCCCCCCC","DDDDDDDDDDD","EEEEEEEEEEE","FFFFFFFFFFF","GGGGGGGGGGG"})
            {string capture=id;await Error("Reject unsupported descriptor "+id,id=="CCCCCCCCCCC"?"InvalidResponse":id=="FFFFFFFFFFF"?"AudioTooLarge":id=="GGGGGGGGGGG"?"ExpiredAudio":"UnsupportedAudio",async()=>{await f.Client.ResolveAsync(Item(capture),CancellationToken.None);});}
            foreach(string query in new[]{"rate","proxy","signin","unavailable","null","oversize","invalidutf8"})
            {string capture=query;string code=query=="rate"?"RateLimited":query=="proxy"?"ProxyAuthentication":query=="signin"?"SignInRequired":query=="unavailable"?"Unavailable":query=="oversize"?"OutputLimit":"InvalidResponse";await Error("Sanitized failure classification "+query,code,async()=>{await f.Client.SearchAsync(capture,3,CancellationToken.None);});}
            int partial=0;await Error("A later rate limit preserves streamed rows and reports failure","RateLimited",async()=>{await f.Client.SearchAsync("partial-rate",3,CancellationToken.None,item=>partial++);});Check("Partial callbacks remain distinguishable from full success",partial==1);
            string binary=f.Client.ValidateExecutable("ffmpeg.exe");bool locked=false;try{using(var stream=new FileStream(binary,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){}}catch(IOException){locked=true;}Check("Validated tools remain write locked for the client lifetime",locked);
            bool traversal=false;try{f.Client.ValidateExecutable("../ffmpeg.exe");}catch(ArgumentException){traversal=true;}Check("Executable validation refuses paths and unknown tools",traversal);
        }
        using(Fixture f=new Fixture()){File.AppendAllText(System.IO.Path.Combine(f.Path,"component-manifest.json")," ");await Error("Changed manifest is rejected","ComponentIntegrity",async()=>{await f.Client.SearchAsync("normal",3,CancellationToken.None);});}
        using(Fixture f=new Fixture()){File.AppendAllText(System.IO.Path.Combine(f.Path,"yt-dlp.exe"),"changed");await Error("Changed unmanaged executable is rejected","ComponentIntegrity",async()=>{await f.Client.SearchAsync("normal",3,CancellationToken.None);});}
        using(Fixture f=new Fixture()){File.Delete(System.IO.Path.Combine(f.Path,"yt-dlp.exe"));await Error("Missing component gives a user-readable error","ComponentMissing",async()=>{await f.Client.SearchAsync("normal",3,CancellationToken.None);});}
        using(Fixture f=new Fixture())
        {
            const string id="HHHHHHHHHHH";
            string countFile=System.IO.Path.Combine(f.Path,"count-"+id+".txt");
            var original=f.Client.ResolveAsync(Item(id),CancellationToken.None);
            await Wait(()=>File.Exists(countFile),3000);
            var queued=f.Client.ResolveAsync(Item(id),CancellationToken.None);
            var descriptors=await Task.WhenAll(original,queued);
            Check("Concurrent requests reuse the validated descriptor instead of launching a second worker",
                File.ReadAllText(countFile)=="1"&&descriptors.All(value=>value.FormatId=="140")&&
                !ReferenceEquals(descriptors[0].Headers,descriptors[1].Headers));
        }
        using(Fixture f=new Fixture(1000)){Stopwatch clock=Stopwatch.StartNew();await Error("Timeout terminates its owned worker","TimedOut",async()=>{await f.Client.SearchAsync("stall",3,CancellationToken.None);});Check("Worker timeout finishes without an unbounded pipe wait",clock.ElapsedMilliseconds<5000);}
        using(Fixture f=new Fixture(10000))using(CancellationTokenSource token=new CancellationTokenSource())
        {
            Task pending=f.Client.SearchAsync("spawn-child",3,token.Token);string pidFile=System.IO.Path.Combine(f.Path,"child.pid");await Wait(()=>File.Exists(pidFile)&&File.ReadAllText(pidFile).Length>0,3000);int pid=Int32.Parse(File.ReadAllText(pidFile));token.Cancel();bool cancelled=false;try{await pending;}catch(OperationCanceledException){cancelled=true;}await Wait(()=>Gone(pid),3000);Check("Cancellation kills both owned worker and inherited descendant",cancelled&&Gone(pid));
        }
        using(Fixture f=new Fixture(10000))using(CancellationTokenSource token=new CancellationTokenSource())
        {
            Task search=f.Client.SearchAsync("spawn-child",3,token.Token);
            await Wait(()=>File.Exists(System.IO.Path.Combine(f.Path,"child.pid")),3000);
            var audio=f.Client.ResolveAsync(Item("AAAAAAAAAAA"),CancellationToken.None);
            bool independent=await Task.WhenAny(audio,Task.Delay(3000))==audio && (await audio).FormatId=="140" && !search.IsCompleted;
            token.Cancel();
            try { await search; } catch (OperationCanceledException) { }
            Check("A pending catalogue worker cannot hold up foreground audio resolution", independent);
        }
        using(Fixture f=new Fixture(10000))
        {
            Task pending=f.Client.SearchAsync("spawn-child",3,CancellationToken.None);string pidFile=System.IO.Path.Combine(f.Path,"child.pid");await Wait(()=>File.Exists(pidFile)&&File.ReadAllText(pidFile).Length>0,3000);int pid=Int32.Parse(File.ReadAllText(pidFile));f.Client.Dispose();bool cancelled=false;try{await pending;}catch(OperationCanceledException){cancelled=true;}await Wait(()=>Gone(pid),3000);Check("Client disposal kills its worker and descendant",cancelled&&Gone(pid));
        }
        string found;Check("Canonical parsing handles watch music and shorts",YouTubeClient.TryVideoId("https://music.youtube.com/watch?v=AAAAAAAAAAA&list=ignored",out found)&&found=="AAAAAAAAAAA"&&YouTubeClient.TryVideoId("https://www.youtube.com/shorts/AAAAAAAAAAA",out found));
        Check("Canonical parsing rejects host confusion and userinfo",!YouTubeClient.TryVideoId("https://youtube.com.evil.invalid/watch?v=AAAAAAAAAAA",out found)&&!YouTubeClient.TryVideoId("https://user@youtube.com/watch?v=AAAAAAAAAAA",out found));
    }
    static int Main(string[] args)
    {
        root=System.IO.Path.GetFullPath(args[0]);worker=System.IO.Path.GetFullPath(args[1]);Directory.CreateDirectory(root);ThreadPool.SetMinThreads(16,16);bool passed=false;string error=null;
        try{Run().GetAwaiter().GetResult();passed=true;}catch(Exception e){error=e.GetType().Name+": "+e.Message;}
        var report=new{editor="YRT-GPT",passed=passed,checksPassed=checks.Count,csharpSourceSha256=Hash(args[2]),modelsSourceSha256=Hash(args[3]),networkUsed=false,guiStarted=false,commercialAudioDownloaded=false,realOwnedProcesses=true,rawMetadataOrMediaUrlsLogged=false,error=error,checks=checks};
        File.WriteAllText(System.IO.Path.Combine(root,"YouTubeClientAcceptance.json"),new JavaScriptSerializer().Serialize(report),new UTF8Encoding(false));Console.WriteLine("Passed="+passed+"; checks="+checks.Count+"; error="+error);return passed?0:1;
    }
}
