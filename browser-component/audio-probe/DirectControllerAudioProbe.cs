using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal static class DirectControllerAudioProbe
{
    private static readonly Dictionary<string,object> result=new Dictionary<string,object>();
    private static readonly List<object> samples=new List<object>();
    private static readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=1024*1024};
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
    private static async Task<Dictionary<string,object>> Evaluate(CoreWebView2 core,string script)
    {return json.Deserialize<Dictionary<string,object>>(await core.ExecuteScriptAsync(script));}
    private static async Task Run(Form owner,string fixture,string output,string runtime)
    {
        CoreWebView2Controller controller=null;
        try
        {
            var options=new CoreWebView2EnvironmentOptions();options.AdditionalBrowserArguments="--disable-background-networking --disable-component-update --disable-sync";
            var environment=await CoreWebView2Environment.CreateAsync(runtime,Path.Combine(output,"PrivateProfile"),options);
            var privateOptions=environment.CreateCoreWebView2ControllerOptions();privateOptions.IsInPrivateModeEnabled=true;
            controller=await environment.CreateCoreWebView2ControllerAsync(owner.Handle,privateOptions);
            controller.Bounds=new Rectangle(0,0,640,480);controller.IsVisible=true;
            var core=controller.CoreWebView2;core.Settings.AreHostObjectsAllowed=false;
            result["inPrivate"]=core.Profile.IsInPrivateModeEnabled;result["runtimeVersion"]=environment.BrowserVersionString;
            using(var server=new OwnedAudioServer(File.ReadAllBytes(fixture)))
            {
                core.Navigate(server.Url);
                DateTime readyEnd=DateTime.UtcNow.AddSeconds(15);
                while(DateTime.UtcNow<readyEnd)
                {
                    var ready=await Evaluate(core,"({ok:typeof a!=='undefined'&&document.readyState==='complete'})");
                    if(Convert.ToBoolean(ready["ok"]))break;await Task.Delay(100);
                }
                result["playResult"]=await Evaluate(core,"(()=>{a.muted=true;window.playState={invoked:true};a.play().then(()=>window.playState={ok:true}).catch(e=>window.playState={ok:false,name:e.name,message:e.message});return {invoked:true,visibility:document.visibilityState,aac:a.canPlayType('audio/mp4; codecs=\"mp4a.40.2\"')}})()");
                double first=-1,max=0;bool ended=false,error=false,muted=true;DateTime deadline=DateTime.UtcNow.AddSeconds(12);
                while(DateTime.UtcNow<deadline)
                {
                    var state=await Evaluate(core,"({time:a.currentTime,duration:Number.isFinite(a.duration)?a.duration:null,muted:a.muted,ended:a.ended,paused:a.paused,ready:a.readyState,network:a.networkState,error:a.error?{code:a.error.code,message:a.error.message}:null,playState:window.playState,events:events.slice(),visibility:document.visibilityState})");
                    samples.Add(state);double time=Convert.ToDouble(state["time"]);if(first<0)first=time;max=Math.Max(max,time);ended=Convert.ToBoolean(state["ended"]);error|=state["error"]!=null;muted&=Convert.ToBoolean(state["muted"]);
                    if(ended||error)break;await Task.Delay(200);
                }
                result["advancedSeconds"]=max-first;result["maximumTime"]=max;result["ended"]=ended;result["mediaError"]=error;result["allMuted"]=muted;result["ownerVisible"]=IsWindowVisible(owner.Handle);result["httpRequests"]=server.Requests;result["httpRangeRequests"]=server.RangeRequests;result["bytesServed"]=server.BytesServed;lock(server.RequestLog)result["requests"]=server.RequestLog.ToArray();lock(server.Errors)result["serverErrors"]=server.Errors.ToArray();
                result["passed"]=max-first>2&&ended&&!error&&muted&&!IsWindowVisible(owner.Handle)&&core.Profile.IsInPrivateModeEnabled;
                await core.ExecuteScriptAsync("a.pause();a.removeAttribute('src');a.load();true");
            }
        }
        catch(Exception e){result["passed"]=false;result["error"]=e.ToString();}
        finally
        {
            if(controller!=null)controller.Close();result["samples"]=samples;result["virtualMachineAcceptancePerformed"]=false;result["externalWebsitesRequested"]=false;
            string report=Path.Combine(output,"DirectControllerAudioProbe.json");File.WriteAllText(report,json.Serialize(result),new UTF8Encoding(false));Console.WriteLine(json.Serialize(new{passed=result["passed"],samples=samples.Count,path=report}));Application.ExitThread();
        }
    }
    [STAThread]private static int Main(string[] args)
    {
        string output=Path.GetFullPath(args[1]);Directory.CreateDirectory(output);
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        using(var owner=new Form{ShowInTaskbar=false})
        {
            IntPtr handle=owner.Handle;owner.BeginInvoke(new Action(async delegate{await Run(owner,Path.GetFullPath(args[0]),output,Path.GetFullPath(args[2]));}));Application.Run();
        }
        return result.ContainsKey("passed")&&(bool)result["passed"]?0:1;
    }
}
