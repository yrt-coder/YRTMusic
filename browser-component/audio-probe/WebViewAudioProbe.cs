// YRT-GPT. Muted local owned-AAC decoding proof; production browser code is read-only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

namespace YrtMusic { internal static class I18n { public static string T(string value, params object[] args) { return args.Length==0?value:String.Format(value,args); } } }

internal sealed class OwnedAudioServer : IDisposable
{
    private readonly TcpListener listener;
    private readonly byte[] audio;
    private readonly List<Task> requests = new List<Task>();
    private bool disposed;
    internal int Requests, RangeRequests;
    internal long BytesServed;
    internal readonly List<string> RequestLog=new List<string>();
    internal readonly List<string> Errors=new List<string>();
    internal string Url { get; private set; }
    internal OwnedAudioServer(byte[] bytes)
    {
        audio=bytes;listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        Url="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/";
        Task ignored=AcceptLoop();
    }
    private async Task AcceptLoop()
    {
        while(!disposed)
        {
            try { var client=await listener.AcceptTcpClientAsync();Task task=Serve(client);lock(requests)requests.Add(task); }
            catch(SocketException){if(disposed)return;throw;}
            catch(ObjectDisposedException){return;}
        }
    }
    private async Task Serve(TcpClient client)
    {
        try
        {
            using(client)using(var stream=client.GetStream())
            {
                var head=new MemoryStream();byte[] single=new byte[1];
                while(head.Length<16384)
                {
                    int n=await stream.ReadAsync(single,0,1);if(n==0)return;head.Write(single,0,n);byte[] raw=head.ToArray();int k=raw.Length;
                    if(k>=4&&raw[k-4]==13&&raw[k-3]==10&&raw[k-2]==13&&raw[k-1]==10)break;
                }
                string[] lines=Encoding.ASCII.GetString(head.ToArray()).Split(new[]{"\r\n"},StringSplitOptions.None);
                string[] first=lines[0].Split(' ');if(first.Length<2)return;Interlocked.Increment(ref Requests);
                lock(RequestLog)RequestLog.Add(String.Join(" | ",lines));
                bool onlyHead=first[0]=="HEAD";byte[] data;string mime;long start=0,end=-1;bool partial=false;
                if(first[1]=="/owned.m4a")
                {
                    data=audio;mime="audio/mp4";
                    foreach(string line in lines)if(line.StartsWith("Range: bytes=",StringComparison.OrdinalIgnoreCase))
                    {
                        string range=line.Substring(13).Trim();string[] pair=range.Split('-');long a,b;
                        if(pair.Length!=2||!Int64.TryParse(pair[0],out a)||a<0||a>=data.LongLength)throw new InvalidDataException("Unsupported owned-fixture range.");
                        start=a;end=String.IsNullOrEmpty(pair[1])?data.LongLength-1:(Int64.TryParse(pair[1],out b)?Math.Min(b,data.LongLength-1):-1);
                        if(end<start)throw new InvalidDataException("Invalid owned-fixture range.");
                        partial=true;Interlocked.Increment(ref RangeRequests);
                    }
                }
                else if(first[1]=="/")
                {
                    mime="text/html; charset=utf-8";
                    data=Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>Owned AAC probe</title><script>window.events=[];window.a=document.createElement('audio');a.muted=true;a.preload='auto';a.src='/owned.m4a';['loadedmetadata','canplay','playing','pause','waiting','error','ended'].forEach(n=>a.addEventListener(n,()=>events.push({event:n,time:a.currentTime})));document.addEventListener('DOMContentLoaded',()=>document.body.appendChild(a));</script><body></body>");
                }
                else
                {
                    byte[] missing=Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");await stream.WriteAsync(missing,0,missing.Length);return;
                }
                if(end<0)end=data.LongLength-1;
                // The owned fixture accepts the native browser's usual open-ended range.
                string headers="HTTP/1.1 "+(partial?"206 Partial Content":"200 OK")+"\r\nContent-Type: "+mime+"\r\nAccept-Ranges: bytes\r\nContent-Length: "+(end-start+1)+"\r\nCache-Control: no-store\r\nConnection: close\r\n";
                if(partial)headers+="Content-Range: bytes "+start+"-"+end+"/"+data.LongLength+"\r\n";
                byte[] response=Encoding.ASCII.GetBytes(headers+"\r\n");await stream.WriteAsync(response,0,response.Length);
                if(!onlyHead){await stream.WriteAsync(data,(int)start,(int)(end-start+1));Interlocked.Add(ref BytesServed,end-start+1);}
            }
        }
        catch(Exception error){lock(Errors)Errors.Add(error.ToString());}
    }
    public void Dispose(){disposed=true;listener.Stop();Task[] pending;lock(requests)pending=requests.ToArray();try{Task.WaitAll(pending,3000);}catch(AggregateException){}}
}

internal static class WebViewAudioProbe
{
    private delegate bool WindowCallback(IntPtr window,IntPtr parameter);
    [DllImport("user32.dll")]private static extern bool EnumWindows(WindowCallback callback,IntPtr parameter);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
    private static bool Visible(int processId){bool result=false;EnumWindows(delegate(IntPtr w,IntPtr p){uint id;GetWindowThreadProcessId(w,out id);if(id==processId&&IsWindowVisible(w))result=true;return true;},IntPtr.Zero);return result;}
    private static readonly Dictionary<string,object> report=new Dictionary<string,object>();
    private static readonly List<object> samples=new List<object>();
    private const string Snapshot="(()=>({src:a.src,currentSrc:a.currentSrc,time:a.currentTime,duration:Number.isFinite(a.duration)?a.duration:null,paused:a.paused,ended:a.ended,muted:a.muted,readyState:a.readyState,networkState:a.networkState,error:a.error?{code:a.error.code,message:a.error.message}:null,playState:window.playState||null,events:events.slice(),buffered:[...Array(a.buffered.length)].map((_,i)=>[a.buffered.start(i),a.buffered.end(i)])}))()";
    private static async Task Run(string fixture,string output)
    {
        byte[] bytes=File.ReadAllBytes(fixture);
        using(var digest=SHA256.Create())report["ownedFixtureSha256"]=BitConverter.ToString(digest.ComputeHash(bytes)).Replace("-","");
        report["ownedFixtureBytes"]=bytes.Length;
        using(var server=new OwnedAudioServer(bytes))using(var browser=new ChromeSession())
        {
            string profile=Path.Combine(output,"Profile");await browser.StartAsync(profile,true,CancellationToken.None);
            var host=(Process)typeof(ChromeSession).GetField("browserProcess",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(browser);
            var ready=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(profile,"YrtBrowserHost.ready.json")));
            int nativeId=Convert.ToInt32(ready["browserProcessId"]);report["runtimeVersion"]=ready["runtimeVersion"];
            bool visible=Visible(host.Id)||Visible(nativeId);
            await browser.NavigateAsync(server.Url,CancellationToken.None);
            DateTime deadline=DateTime.UtcNow.AddSeconds(15);bool initialized=false;
            while(DateTime.UtcNow<deadline)
            {
                object readyValue=await browser.EvaluateAsync("typeof a!=='undefined'&&document.readyState==='complete'",CancellationToken.None);
                if(readyValue is bool&&(bool)readyValue){initialized=true;break;}await Task.Delay(100);
            }
            if(!initialized)throw new TimeoutException("Owned local audio page did not initialize.");
            report["canPlayType"]=await browser.EvaluateAsync("({aac:a.canPlayType('audio/mp4; codecs=\"mp4a.40.2\"'),mp4:a.canPlayType('audio/mp4')})",CancellationToken.None);
            report["playResult"]=await browser.EvaluateAsync("(()=>{a.muted=true;window.playState={invoked:true};a.play().then(()=>window.playState={ok:true}).catch(e=>window.playState={ok:false,name:e.name,message:e.message});return window.playState})()",CancellationToken.None);
            double first=-1,max=0;bool ended=false,mediaError=false,allMuted=true;DateTime sampleEnd=DateTime.UtcNow.AddSeconds(12);
            while(DateTime.UtcNow<sampleEnd)
            {
                var snapshot=(Dictionary<string,object>)await browser.EvaluateAsync(Snapshot,CancellationToken.None);samples.Add(snapshot);
                double current=Convert.ToDouble(snapshot["time"],CultureInfo.InvariantCulture);if(first<0)first=current;max=Math.Max(max,current);
                allMuted&=Convert.ToBoolean(snapshot["muted"]);mediaError|=snapshot["error"]!=null;ended=Convert.ToBoolean(snapshot["ended"]);visible|=Visible(host.Id)||Visible(nativeId);
                if(ended||mediaError)break;await Task.Delay(200);
            }
            report["currentTimeFirst"]=first;report["currentTimeMaximum"]=max;report["advancedSeconds"]=max-first;report["ended"]=ended;report["allSamplesMuted"]=allMuted;report["visibleWindowObserved"]=visible;report["nativeMediaError"]=mediaError;
            report["passed"]=max-first>2.0&&ended&&!mediaError&&allMuted&&!visible;
            report["httpRequests"]=server.Requests;report["httpRangeRequests"]=server.RangeRequests;report["bytesServed"]=server.BytesServed;
            lock(server.RequestLog)report["httpRequestLog"]=server.RequestLog.ToArray();lock(server.Errors)report["httpErrors"]=server.Errors.ToArray();
            await browser.EvaluateAsync("a.pause();a.removeAttribute('src');a.load();true",CancellationToken.None);
        }
    }
    private static int Main(string[] args)
    {
        string output=Path.GetFullPath(args[1]);Directory.CreateDirectory(output);report["schemaVersion"]=1;report["kind"]="Actual muted HTMLAudioElement AAC/M4A decoding through the unchanged app-shipped fixed WebView2 host";report["externalWebsiteCallsRequested"]=false;report["virtualMachineAcceptancePerformed"]=false;
        try{Run(Path.GetFullPath(args[0]),output).GetAwaiter().GetResult();}catch(Exception e){report["passed"]=false;report["error"]=e.ToString();}
        report["samples"]=samples;string file=Path.Combine(output,"WebViewAudioProbe.json");File.WriteAllText(file,new JavaScriptSerializer{MaxJsonLength=1024*1024}.Serialize(report),new UTF8Encoding(false));
        Console.WriteLine(new JavaScriptSerializer().Serialize(new {passed=report["passed"],samples=samples.Count,reportPath=file,error=report.ContainsKey("error")?report["error"]:null}));return (bool)report["passed"]?0:1;
    }
}
