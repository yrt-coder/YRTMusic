// YRT-GPT. Owned offline executable fixture; never contacts a network.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
internal static class FakeYouTubeWorker
{
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if(args.Contains("--fixture-child")){Thread.Sleep(60000);return 0;}
        string last=args.LastOrDefault()??""; string query=last.StartsWith("ytsearch",StringComparison.Ordinal)?last.Substring(last.IndexOf(':')+1):"";
        if(query=="spawn-child")
        {
            Process child=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--fixture-child"){UseShellExecute=false,CreateNoWindow=true});
            File.WriteAllText("child.pid",child.Id.ToString());Thread.Sleep(60000);return 0;
        }
        if(query=="stall"){Thread.Sleep(60000);return 0;}
        if(query=="rate"){Console.Error.WriteLine("ERROR: HTTP Error 429 at https://fixture.invalid/?token=synthetic-do-not-expose");return 1;}
        if(query=="proxy"){Console.Error.WriteLine("ERROR: HTTP Error 407 Proxy Authentication Required");return 1;}
        if(query=="signin"){Console.Error.WriteLine("ERROR: Sign in to confirm you are not a bot");return 1;}
        if(query=="unavailable"){Console.Error.WriteLine("ERROR: Video unavailable");return 1;}
        if(query=="null"){Console.WriteLine("null");return 0;}
        if(query=="oversize"){Console.Write(new string('x',600000));return 0;}
        if(query=="invalidutf8"){Stream output=Console.OpenStandardOutput();output.Write(new byte[]{255,255,10},0,3);return 0;}
        if(query.Length>0)
        {
            Write(new{id="AAAAAAAAAAA",title=query.StartsWith("quote")?query:"First fixture song",channel="Fixture channel",duration=290});
            if(query=="partial-rate"){Console.Error.WriteLine("ERROR: HTTP Error 429");return 1;}
            Write(new{id="AAAAAAAAAAA",title="duplicate",channel="Fixture channel",duration=290});
            Write(new{id="IIIIIIIIIII",title="第二首歌曲",channel="Fixture channel",duration=185});return 0;
        }
        string id=last.Contains("v=")?last.Substring(last.IndexOf("v=")+2):"AAAAAAAAAAA";
        string counter="count-"+id+".txt";int count=File.Exists(counter)?Int32.Parse(File.ReadAllText(counter)):0;File.WriteAllText(counter,(count+1).ToString());
        object headers=id=="CCCCCCCCCCC"?(object)new System.Collections.Generic.Dictionary<string,string>{{"User-Agent","bad\r\nvalue"}}:new System.Collections.Generic.Dictionary<string,string>{{"User-Agent","Fixture"},{"Authorization","never-forward"},{"Cookie","never-forward"}};
        string host=id=="EEEEEEEEEEE"?"fixture.invalid":"fixture.googlevideo.com";
        long expiry=id=="GGGGGGGGGGG"?1L:(long)(DateTime.UtcNow.AddHours(1)-new DateTime(1970,1,1)).TotalSeconds;
        Write(new{id=id,title="Direct fixture song",channel="Fixture channel",duration=290,vcodec="none",ext="m4a",acodec=id=="DDDDDDDDDDD"?"opus":"mp4a.40.2",protocol=id=="BBBBBBBBBBB"?"m3u8_native":"https",format_id="140",filesize=id=="FFFFFFFFFFF"?600000000:123456,url="https://"+host+"/videoplayback?token=synthetic-do-not-log&expire="+expiry,http_headers=headers});return 0;
    }
    static void Write(object value){Console.WriteLine(new JavaScriptSerializer().Serialize(value));}
}
