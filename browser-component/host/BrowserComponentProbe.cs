using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

namespace YrtMusic { internal static class I18n { public static string T(string s, params object[] args) { return args.Length == 0 ? s : String.Format(s,args); } } }

internal static class BrowserComponentProbe
{
    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    private static readonly List<object> checks = new List<object>();
    private static readonly Dictionary<string,object> report = new Dictionary<string,object>();
    private static void Check(string name, bool pass)
    {
        checks.Add(new {name=name,passed=pass});
        if (!pass) throw new InvalidOperationException(name);
    }
    private static bool VisibleWindow(int pid)
    {
        bool found = false;
        EnumWindows(delegate(IntPtr window,IntPtr data){uint owner;GetWindowThreadProcessId(window,out owner);if(owner==pid&&IsWindowVisible(window))found=true;return true;},IntPtr.Zero);
        return found;
    }
    private static async Task<Dictionary<string,object>> Command(ChromeSession browser, string method, Dictionary<string,object> args)
    {
        var m=typeof(ChromeSession).GetMethod("CommandAsync",BindingFlags.Instance|BindingFlags.NonPublic);
        string page=(string)typeof(ChromeSession).GetField("pageSession",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(browser);
        var t=(Task<Dictionary<string,object>>)m.Invoke(browser,new object[]{method,args,page,CancellationToken.None,15000});
        return await t;
    }
    private static async Task<Dictionary<string,object>> Wait(ChromeSession browser,string script,Func<Dictionary<string,object>,bool> predicate,int seconds)
    {
        DateTime deadline=DateTime.UtcNow.AddSeconds(seconds);
        Dictionary<string,object> last=null;
        while(DateTime.UtcNow<deadline)
        {
            last=await browser.EvaluateAsync(script,CancellationToken.None) as Dictionary<string,object>;
            if(last!=null&&predicate(last))return last;
            await Task.Delay(200);
        }
        report["lastPageState"]=last == null ? null : new {url=last.ContainsKey("url")?last["url"]:null, title=last.ContainsKey("title")?last["title"]:null, htmlLength=last.ContainsKey("html")?Convert.ToString(last["html"]).Length:0};
        throw new TimeoutException("Website metadata did not reach the expected normal page state.");
    }
    private static bool Alive(int id)
    {
        try{using(var p=Process.GetProcessById(id))return !p.HasExited;}catch(ArgumentException){return false;}
    }
    private static async Task DownloadFixture(ChromeSession session,string root)
    {
        byte[] expected=new byte[131072];for(int i=0;i<expected.Length;i++)expected[i]=(byte)(i%251);
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;
        Task server=Task.Run(async delegate
        {
            using(var client=await listener.AcceptTcpClientAsync())using(var stream=client.GetStream())
            {
                var request=new MemoryStream();byte[] single=new byte[1];
                while(request.Length<16384)
                {
                    int n=await stream.ReadAsync(single,0,1);if(n==0)throw new IOException("Fixture request closed.");request.Write(single,0,n);
                    byte[] raw=request.ToArray();int k=raw.Length;if(k>=4&&raw[k-4]==13&&raw[k-3]==10&&raw[k-2]==13&&raw[k-1]==10)break;
                }
                byte[] header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=\"yrt-owned-fixture.bin\"\r\nContent-Length: "+expected.Length+"\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header,0,header.Length);await stream.WriteAsync(expected,0,expected.Length);await stream.FlushAsync();
            }
        });
        try
        {
            using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                ChromeDownload result=await session.DownloadAsync("http://127.0.0.1:"+port+"/fixture",Path.Combine(root,"OwnedFixtureDownload"),deadline.Token);
                byte[] actual=File.ReadAllBytes(result.FullPath);bool match=actual.Length==expected.Length;
                for(int i=0;match&&i<expected.Length;i++)if(actual[i]!=expected[i])match=false;
                Check("Explicit browser download saves exact owned fixture bytes",match&&result.Bytes==expected.Length);
            }
            await server;
        }
        finally{listener.Stop();}
    }
    private static async Task Run(string root)
    {
        string component=ChromeSession.BrowserComponentDirectory;
        Check("Executable is only the packaged helper",ChromeSession.BrowserExecutablePath==Path.Combine(component,"YrtBrowserHost.exe"));
        string profile=Path.Combine(root,"profile-"+Guid.NewGuid().ToString("N"));
        int hostId=0,browserId=0;
        using(var session=new ChromeSession())
        {
            var timer=Stopwatch.StartNew();
            await session.StartAsync(profile,true,CancellationToken.None);
            report["startupMs"]=timer.ElapsedMilliseconds;
            Check("Session is running in background",session.IsRunning&&session.IsBackground);
            var process=(Process)typeof(ChromeSession).GetField("browserProcess",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(session);
            hostId=process.Id;
            Check("Actual launched process is the packaged helper",String.Equals(process.MainModule.FileName,ChromeSession.BrowserExecutablePath,StringComparison.OrdinalIgnoreCase));
            Check("Hidden helper has no visible window",!VisibleWindow(hostId));
            var ready=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(profile,"YrtBrowserHost.ready.json")));
            report["runtimeReady"]=ready;
            browserId=Convert.ToInt32(ready["browserProcessId"]);
            Check("Runtime does not fall back to an installed browser",!(bool)ready["installedRuntimeFallback"]);
            Check("Actual runtime is the packaged fixed runtime",Convert.ToString(ready["runtimeExecutable"]).StartsWith(Path.Combine(component,"Runtime")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
            Check("Runtime version is pinned",Convert.ToString(ready["runtimeVersion"]).StartsWith("156.0.4314.58",StringComparison.Ordinal));
            Check("Runtime has no visible window",!VisibleWindow(browserId));
            Check("Dedicated profile is used",String.Equals(Convert.ToString(ready["profileDirectory"]),Path.GetFullPath(profile),StringComparison.OrdinalIgnoreCase));
            report["userAgent"]=await session.EvaluateAsync("navigator.userAgent",CancellationToken.None);
            using(var duplicate=new ChromeSession())
            {
                bool rejected=false;
                try{await duplicate.StartAsync(profile,true,CancellationToken.None);}catch(InvalidOperationException){rejected=true;}
                Check("Concurrent profile reuse is rejected",rejected);
            }
            await session.NavigateAsync("https://www.gequhai.com/",CancellationToken.None);
            const string snapshot="(()=>({url:location.href,title:document.title,ready:document.readyState,input:!!document.querySelector('#s-input,#s-input-line'),rows:[...document.querySelectorAll('table tbody tr')].map(t=>{let a=t.querySelector('a[href^=\"/play/\"]'),d=t.querySelectorAll('td');return a?{title:a.textContent.trim(),artist:d.length>2?d[2].textContent.trim():'',url:a.href}:null}).filter(Boolean)}))()";
            var home=await Wait(session,snapshot,d=>Convert.ToBoolean(d["input"])&&Convert.ToString(d["ready"])=="complete",45);
            report["siteHomeTitle"]=home["title"];
            Check("Normal Gequhai home search controls loaded",Convert.ToBoolean(home["input"]));
            object submitted=await session.EvaluateAsync("(()=>{const i=document.querySelector('#s-input,#s-input-line'),b=document.querySelector('#s-btn,#s-btn-line');if(!i||!b)return false;i.value='beyond';i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}));b.click();return true;})()",CancellationToken.None);
            Check("Search uses the normal website controls",submitted is bool&&(bool)submitted);
            var search=await Wait(session,snapshot,d=>Convert.ToString(d["url"]).Contains("/search")&&((object[])d["rows"]).Length>0,45);
            var rows=(object[])search["rows"];
            report["searchMetadata"]=search;
            Check("Real search returns song metadata",rows.Length>0);
            Check("Real row includes song source URL",Convert.ToString(((Dictionary<string,object>)rows[0])["url"]).StartsWith("https://www.gequhai.com/play/",StringComparison.Ordinal));
            Check("Website activity did not show the helper",!VisibleWindow(hostId)&&!VisibleWindow(browserId));
            await DownloadFixture(session,root);
            Check("Fixture download did not show a standalone browser window",!VisibleWindow(hostId)&&!VisibleWindow(browserId));
            // Read the runtime's own embedded credits without opening any system browser.
            await Command(session,"Page.navigate",new Dictionary<string,object>{{"url","edge://credits"}});
            var credits=await Wait(session,"({url:location.href,text:document.body?document.body.innerText:'',html:document.documentElement?document.documentElement.outerHTML:''})",d=>Convert.ToString(d["html"]).Length>50000&&Convert.ToString(d["html"]).Contains("Redistribution"),20);
            string text=Convert.ToString(credits["text"]);
            Check("Actual runtime embeds complete third-party notices",text.Contains("Chromium")&&!text.Contains("sample credits page"));
            string creditsHtml=Convert.ToString(credits["html"]);
            File.WriteAllText(Path.Combine(component,"Licenses","Runtime-Credits.original.html"),creditsHtml,new UTF8Encoding(false));
            string offline=creditsHtml.Replace("</head>","<style>.license{display:block!important;}pre{white-space:pre-wrap!important;}</style></head>");
            File.WriteAllText(Path.Combine(component,"Licenses","THIRD_PARTY_NOTICES.html"),offline,new UTF8Encoding(false));
            report["runtimeCreditsHtmlCharacters"]=creditsHtml.Length;
            session.Dispose();
            Check("Helper exits on session disposal",!Alive(hostId));
        }
        DateTime exitDeadline=DateTime.UtcNow.AddSeconds(10);
        while(Alive(browserId)&&DateTime.UtcNow<exitDeadline)await Task.Delay(100);
        Check("Fixed runtime exits after helper shutdown",!Alive(browserId));
        string manifest=Path.Combine(component,"Component.json"),hidden=manifest+".probe-hidden";
        try
        {
            File.Move(manifest,hidden);
            bool rejected=false;
            try{string ignored=ChromeSession.BrowserExecutablePath;}catch(FileNotFoundException){rejected=true;}
            Check("Missing component never falls back to installed Chrome",rejected);
        }
        finally{if(File.Exists(hidden))File.Move(hidden,manifest);}
        using(var canceled=new ChromeSession())using(var cts=new CancellationTokenSource())
        {
            cts.Cancel();bool rejected=false;string unused=Path.Combine(root,"canceled-profile");
            try{await canceled.StartAsync(unused,true,cts.Token);}catch(OperationCanceledException){rejected=true;}
            Check("Pre-canceled start does not create a profile",rejected&&!Directory.Exists(unused));
        }
        report["passed"]=true;
    }
    private static int Main(string[] args)
    {
        string root=Path.GetFullPath(args[0]);Directory.CreateDirectory(root);
        report["schemaVersion"]=1;report["scope"]="Actual hidden WebView2/CDP/Gequhai metadata and local owned-byte fixture download. No visible GUI, audio playback, music download, profile-cookie import, administrator request or certificate import.";
        report["virtualMachineAcceptancePerformed"]=false;
        try{Run(root).GetAwaiter().GetResult();}catch(Exception e){report["passed"]=false;report["error"]=e.ToString();}
        report["checks"]=checks;
        string json=new JavaScriptSerializer{MaxJsonLength=16*1024*1024}.Serialize(report);
        File.WriteAllText(Path.Combine(root,"BrowserComponentProbe.json"),json,new UTF8Encoding(false));
        Console.WriteLine(new JavaScriptSerializer().Serialize(new {passed=report["passed"],checks=checks.Count,reportPath=Path.Combine(root,"BrowserComponentProbe.json"),error=report.ContainsKey("error")?report["error"]:null}));
        return (bool)report["passed"]?0:1;
    }
}
