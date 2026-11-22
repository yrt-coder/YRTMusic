using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

namespace YrtMusic
{
    public interface IPlaybackEngine:IDisposable
    {
        event Action<PlaybackSnapshot> Changed; PlaybackSnapshot Current{get;}
        Task PlayAsync(string url,string title,CancellationToken token);void Pause();void Resume();void Stop();void Seek(double seconds);void SeekForGeneration(double seconds,long generation);void SetVolume(int value);void SetRepeatOne(bool enabled);
    }
    public sealed class PlaybackSnapshot
    {
        public string State{get;internal set;}public double PositionSeconds{get;internal set;}public double? DurationSeconds{get;internal set;}public string Title{get;internal set;}public string Error{get;internal set;}public string Url{get;internal set;}public int Volume{get;internal set;}public bool CanSeek{get;internal set;}public int? BufferingTargetMs{get;internal set;}public bool RepeatOne{get;internal set;}public int LoopIteration{get;internal set;}public long Generation{get;internal set;}public long Sequence{get;internal set;}
    }
}

internal static class WebAudioEngineAcceptance
{
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
    private static readonly List<object> checks=new List<object>();
    private static readonly Dictionary<string,object> report=new Dictionary<string,object>();
    private static void Check(string name,bool value){checks.Add(new{name=name,passed=value});if(!value)throw new InvalidOperationException(name);}
    private static async Task Wait(Func<bool> predicate,string name,int ms)
    {var end=DateTime.UtcNow.AddMilliseconds(ms);while(DateTime.UtcNow<end){if(predicate())return;await Task.Delay(50);}throw new TimeoutException(name);}
    private static async Task<Dictionary<string,object>> NativeInfo(WebAudioEngine engine)
    {
        Dictionary<string,object> info=null;
        Func<Task> read=async delegate
        {
            object worker=typeof(WebAudioEngine).GetField("worker",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(engine);
            object core=worker.GetType().GetField("core",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(worker);
            object profile=core.GetType().GetProperty("Profile").GetValue(core,null);
            var owner=(System.Windows.Forms.Form)typeof(WebAudioEngine).GetField("owner",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(engine);
            var script=(Task<string>)core.GetType().GetMethod("ExecuteScriptAsync").Invoke(core,new object[]{"(()=>{const s=window.__yrtAudio;return {muted:s?s.a.muted:null,volume:s?s.a.volume:null,visibility:document.visibilityState}})()"});
            info=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(await script);
            info["inPrivate"]=profile.GetType().GetProperty("IsInPrivateModeEnabled").GetValue(profile,null);
            info["ownerVisible"]=IsWindowVisible(owner.Handle);info["browserProcessId"]=core.GetType().GetProperty("BrowserProcessId").GetValue(core,null);
        };
        var task=(Task)typeof(WebAudioEngine).GetMethod("InvokeAsync",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(engine,new object[]{read});await task;return info;
    }
    private static async Task Run(string fixture,string output)
    {
        WebAudioDependencies.Initialize();
        string profiles=Path.Combine(output,"PrivateProfiles");int browserId=0;
        var observed=new List<PlaybackSnapshot>();
        using(var server=new OwnedAudioServer(File.ReadAllBytes(fixture)))using(var engine=new WebAudioEngine(profiles))
        {
            engine.Changed+=s=>{lock(observed)observed.Add(s);};
            Check("Construction is idle and opens no profile",engine.Current.State=="Idle"&&!Directory.Exists(profiles));
            Check("Repeat defaults off",!engine.Current.RepeatOne);
            bool rejected=false;try{await engine.PlayAsync("https://example.com/remote.m4a","rejected",CancellationToken.None);}catch(ArgumentException){rejected=true;}
            Check("Remote sources are rejected before browser creation",rejected&&!Directory.Exists(profiles));
            using(var canceled=new CancellationTokenSource()){canceled.Cancel();rejected=false;try{await engine.PlayAsync(server.Url+"owned.m4a","canceled",canceled.Token);}catch(OperationCanceledException){rejected=true;}Check("Pre-canceled playback is side-effect free",rejected&&!Directory.Exists(profiles));}
            engine.SetVolume(0);await engine.PlayAsync(server.Url+"owned.m4a","Owned AAC",CancellationToken.None);
            await Wait(()=>engine.Current.State=="Playing"&&engine.Current.PositionSeconds>0.2,"Actual native playing",5000);
            PlaybackSnapshot first=engine.Current;report["firstPlaying"]=first;
            Check("Original owned M4A actually plays",first.State=="Playing"&&first.PositionSeconds>0.2);
            Check("Native duration reports eight seconds",first.DurationSeconds.HasValue&&Math.Abs(first.DurationSeconds.Value-8)<0.1);
            Check("Seekability is reported by the media element",first.CanSeek);
            Check("No synthetic buffering target is reported",!first.BufferingTargetMs.HasValue);
            var native=await NativeInfo(engine);report["nativeInfo"]=native;browserId=Convert.ToInt32(native["browserProcessId"]);
            Check("Controller uses actual InPrivate mode",(bool)native["inPrivate"]);
            Check("Owner HWND remains invisible",!(bool)native["ownerVisible"]);
            Check("Muted native media has zero volume",(bool)native["muted"]&&Convert.ToDouble(native["volume"])==0);
            Check("Controller remains internally visible for decoding",Convert.ToString(native["visibility"])=="visible");
            engine.Pause();await Wait(()=>engine.Current.State=="Paused","Pause",3000);double paused=engine.Current.PositionSeconds;await Task.Delay(400);
            Check("Pause holds native currentTime",Math.Abs(engine.Current.PositionSeconds-paused)<0.12);
            engine.Resume();await Wait(()=>engine.Current.State=="Playing"&&engine.Current.PositionSeconds>paused+0.2,"Resume",3000);Check("Resume advances native currentTime",true);
            engine.Seek(5);await Wait(()=>engine.Current.PositionSeconds>=4.9,"Seek",3000);Check("Seek changes native currentTime",true);
            long generation=engine.Current.Generation;engine.SeekForGeneration(0,generation-1);await Task.Delay(300);Check("Stale generation cannot seek current source",engine.Current.PositionSeconds>4.5);
            engine.Seek(7.6);await Wait(()=>engine.Current.State=="Ended","Natural end",4000);PlaybackSnapshot ended=engine.Current;report["ended"]=ended;
            Check("Natural end stops without repeat",ended.State=="Ended"&&ended.LoopIteration==0&&!ended.RepeatOne);
            Check("End retains native final position and duration",Math.Abs(ended.PositionSeconds-8)<0.15&&ended.DurationSeconds.HasValue);
            Check("Ended media cannot still seek or play",!ended.CanSeek);
            engine.SetRepeatOne(true);await engine.PlayAsync(server.Url+"owned.m4a","Repeat AAC",CancellationToken.None);await Wait(()=>engine.Current.CanSeek,"Repeat seekability",3000);long loopingGeneration=engine.Current.Generation;
            engine.Seek(7.7);await Wait(()=>engine.Current.LoopIteration>=1&&engine.Current.State=="Playing","Native repeat restart",4000);
            Check("Repeat restarts the actual element and counts its playing event",engine.Current.LoopIteration==1&&engine.Current.PositionSeconds<3);
            bool prematureEnd=false;lock(observed)foreach(var s in observed)if(s.Generation==loopingGeneration&&s.State=="Ended")prematureEnd=true;Check("Looping end never publishes terminal Ended",!prematureEnd);
            engine.SetRepeatOne(false);await Task.Delay(250);engine.Seek(7.7);await Wait(()=>engine.Current.State=="Ended","Repeat off natural end",4000);Check("Turning repeat off ends the current cycle",engine.Current.LoopIteration==1&&!engine.Current.RepeatOne);
            await engine.PlayAsync(server.Url+"owned.m4a","Stop AAC",CancellationToken.None);engine.Stop();await Wait(()=>engine.Current.State=="Stopped","Stop",3000);Check("Stop clears position and seekability",engine.Current.PositionSeconds==0&&!engine.Current.CanSeek);
            engine.SetVolume(300);await Wait(()=>engine.Current.Volume==100,"Volume clamp publish",1000);Check("Volume clamps to 100",engine.Current.Volume==100);engine.SetVolume(-10);await Wait(()=>engine.Current.Volume==0,"Volume zero publish",1000);Check("Volume clamps to zero without audio output",engine.Current.Volume==0);
            Task old=engine.PlayAsync(server.Url+"owned.m4a","Old source",CancellationToken.None);Task latest=engine.PlayAsync(server.Url+"owned.m4a","Latest source",CancellationToken.None);await latest;try{await old;}catch(OperationCanceledException){}
            await Task.Delay(350);Check("Rapid source replacement keeps latest title and generation",engine.Current.Title=="Latest source"&&engine.Current.State=="Playing");
            rejected=false;try{await engine.PlayAsync(server.Url+"missing.m4a","Missing owned source",CancellationToken.None);}catch(InvalidOperationException){rejected=true;}Check("A real media error faults PlayAsync and publishes Failed",rejected&&engine.Current.State=="Failed"&&!String.IsNullOrEmpty(engine.Current.Error));
            await engine.PlayAsync(server.Url+"owned.m4a","Recovered source",CancellationToken.None);Check("A new source can recover after media failure",engine.Current.State=="Playing"&&engine.Current.Title=="Recovered source");
            long lastSequence=0;bool ordered=true;lock(observed)foreach(var s in observed){if(s.Sequence<=lastSequence)ordered=false;lastSequence=s.Sequence;}Check("Engine snapshot sequences increase monotonically",ordered);
            report["eventsObserved"]=observed.Count;report["httpRangeRequests"]=server.RangeRequests;Check("Decoder made actual range requests",server.RangeRequests>0);
        }
        await Wait(()=>{try{using(var p=Process.GetProcessById(browserId))return p.HasExited;}catch(ArgumentException){return true;}},"Runtime exit after dispose",7000);Check("Runtime exits after disposal",true);
        using(var server=new OwnedAudioServer(File.ReadAllBytes(fixture)))using(var opening=new WebAudioEngine(Path.Combine(output,"CanceledOpeningProfiles")))using(var cancel=new CancellationTokenSource())
        {
            opening.SetVolume(0);Task pending=opening.PlayAsync(server.Url+"owned.m4a","Cancel during opening",cancel.Token);await Wait(()=>opening.Current.State=="Opening","Opening state",3000);cancel.Cancel();bool canceled=false;try{await pending;}catch(OperationCanceledException){canceled=true;}await Task.Delay(800);Check("Cancellation during initialization never starts late media",canceled&&opening.Current.State=="Stopped");
        }
        report["passed"]=true;
    }
    private static int Main(string[] args)
    {
        string output=Path.GetFullPath(args[1]);Directory.CreateDirectory(output);report["scope"]="Actual private WebAudioEngine using original owned eight-second AAC/M4A, muted, local HTTP only. No external website, installed browser, visible GUI, audio output, MP3 conversion, admin or certificate changes.";report["virtualMachineAcceptancePerformed"]=false;
        try{Run(Path.GetFullPath(args[0]),output).GetAwaiter().GetResult();}catch(Exception e){report["passed"]=false;report["error"]=e.ToString();}
        report["checks"]=checks;string file=Path.Combine(output,"WebAudioEngineAcceptance.json");File.WriteAllText(file,new JavaScriptSerializer{MaxJsonLength=2*1024*1024}.Serialize(report),new UTF8Encoding(false));Console.WriteLine(new JavaScriptSerializer().Serialize(new{passed=report["passed"],checks=checks.Count,path=file,error=report.ContainsKey("error")?report["error"]:null}));return (bool)report["passed"]?0:1;
    }
}
