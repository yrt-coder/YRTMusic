// YRT-GPT. One production-client metadata call; no media stream is opened.
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using YrtMusic;
internal static class ActualClientMetadata
{
    static string Hash(string path){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","");}
    static int Main(string[] args)
    {
        bool passed=false;string error=null,code=null,format=null,mime=null,extension=null;long? length=null;double duration=0;int headers=0;var clock=Stopwatch.StartNew();
        try
        {
            using(var client=new YouTubeClient(args[0]))using(var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(75)))
            {
                var item=new MusicItem{ProviderId="youtube",SourceId="XswwGN-eIs0",SourcePage="https://www.youtube.com/watch?v=XswwGN-eIs0",Title="One Love",Artist="ARASHI"};
                var audio=client.ResolveAsync(item,cancel.Token).GetAwaiter().GetResult();format=audio.FormatId;mime=audio.MimeType;extension=audio.Extension;length=audio.Length;duration=audio.DurationSeconds;headers=audio.Headers.Count;passed=audio.Url!=null&&mime=="audio/mp4"&&extension=="m4a"&&duration==290;
            }
        }
        catch(YouTubeSourceException e){error=e.Message;code=e.Code;}catch(Exception e){error=e.GetType().Name;}
        var report=new{editor="YRT-GPT",passed=passed,sourceId="XswwGN-eIs0",formatId=format,mimeType=mime,extension=extension,length=length,durationSeconds=duration,forwardedHeaderCount=headers,elapsedMilliseconds=clock.ElapsedMilliseconds,clientSha256=Hash(args[2]),manifestSha256=Hash(Path.Combine(args[0],"component-manifest.json")),mediaRequested=false,audioDownloaded=false,browserStarted=false,cookiesUsed=false,mediaUrlsPersisted=false,errorCode=code,error=error};
        File.WriteAllText(args[1],new JavaScriptSerializer().Serialize(report),new UTF8Encoding(false));Console.WriteLine("Passed="+passed+"; format="+format+"; errorCode="+code+"; elapsedMs="+clock.ElapsedMilliseconds);return passed?0:1;
    }
}
