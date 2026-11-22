// YRT-GPT. One metadata-only production search; records progressive timing, no URLs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using YrtMusic;
internal static class ActualSearchBenchmark
{
    static string Hash(string path){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","");}
    static int Main(string[] args)
    {
        var clock=Stopwatch.StartNew();var timings=new List<long>();int count=0;bool passed=false;string errorCode=null,error=null;
        try
        {
            using(var client=new YouTubeClient(args[0]))using(var token=new CancellationTokenSource(TimeSpan.FromSeconds(100)))
            {
                var items=client.SearchAsync("ARASHI One Love",20,token.Token,item=>timings.Add(clock.ElapsedMilliseconds)).GetAwaiter().GetResult();count=items.Count;passed=count==20;
            }
        }
        catch(YouTubeSourceException failure){errorCode=failure.Code;error=failure.Message;}catch(Exception failure){error=failure.GetType().Name;}
        var report=new{editor="YRT-GPT",passed=passed,requestedLimit=20,resultCount=count,firstResultMilliseconds=timings.Count>0?(long?)timings[0]:null,twentiethResultMilliseconds=timings.Count>=20?(long?)timings[19]:null,totalMilliseconds=clock.ElapsedMilliseconds,callbackMilliseconds=timings,clientSourceSha256=Hash(args[2]),manifestSha256=Hash(Path.Combine(args[0],"component-manifest.json")),mediaRequested=false,audioDownloaded=false,cookiesUsed=false,rawUrlsPersisted=false,errorCode=errorCode,error=error};
        File.WriteAllText(args[1],new JavaScriptSerializer().Serialize(report),new UTF8Encoding(false));Console.WriteLine("Passed="+passed+"; count="+count+"; firstMs="+(timings.Count>0?timings[0].ToString():"none")+"; totalMs="+clock.ElapsedMilliseconds+"; errorCode="+errorCode);return passed?0:1;
    }
}
