using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using YrtMusic;

internal static class AudioProxyFallbackAcceptance
{
    private static readonly BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private static int checks;

    private static void Require(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        checks++;
        Console.WriteLine("PASS " + description);
    }

    private static int Main()
    {
        try { return Run(); }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error.Message);
            return 1;
        }
    }

    private static int Run()
    {
        var type = typeof(AudioSources).Assembly.GetType("YrtMusic.WindowsAudioProxy");
        Require(type != null, "Windows local audio proxy fallback exists");
        var select = type.GetMethod("CanUseFlClash", Static);
        Func<string, bool, IPAddress[], bool> supports = (url, player, answers) =>
            (bool)select.Invoke(null, select.GetParameters().Length == 3 ? new object[] { new Uri(url), player, answers } :
                new object[] { new Uri(url), player, answers, false });
        Func<string, IPAddress[], bool> supportsYouTube = (url, answers) =>
            select.GetParameters().Length == 4 && (bool)select.Invoke(null, new object[] { new Uri(url), false, answers, true });
        var fake = IPAddress.Parse("198.18.0.42");
        var publicAddress = IPAddress.Parse("1.1.1.1");
        var privateAddress = IPAddress.Parse("192.168.0.42");
        const string valid = "https://car-bj.kuwo.cn/audio.mp3";
        Require(supports(valid, true, new[] { fake }), "Gequhai Kuwo source with synthetic DNS can locate the local proxy");
        Require(supports("http://car-er.kuwo.cn/audio.aac", true, new[] { fake }), "Plain HTTP provider uses the same policy");
        Require(!supports(valid, false, new[] { fake }), "Arbitrary audio links cannot opt in to the provider fallback");
        Require(!supports("https://kuwo.cn.other.example/audio.mp3", true, new[] { fake }), "Lookalike host cannot use the fallback");
        Require(!supports("https://car-bj.kuwo.cn:1234/audio.mp3", true, new[] { fake }), "Custom origin ports are excluded");
        Require(!supports(valid, true, new[] { publicAddress }), "Normal public resolution does not invoke fallback");
        Require(!supports(valid, true, new[] { fake, privateAddress }), "Mixed synthetic and private resolution does not invoke fallback");
        Require(!supports(valid, true, new IPAddress[0]), "Empty DNS answers do not invoke fallback");

        const string youtubeMedia = "https://rr1.fixture.googlevideo.com/videoplayback";
        Require(supportsYouTube(youtubeMedia, new[] { fake }), "Resolved YouTube audio with synthetic DNS can locate the local proxy");
        Require(supportsYouTube("https://www.youtube.com/", new[] { fake }), "YouTube worker with synthetic DNS can locate the same proxy");
        Require(!supports(youtubeMedia, false, new[] { fake }), "An arbitrary audio link to GoogleVideo cannot opt in");
        Require(!supportsYouTube("https://rr1.googlevideo.com.other.example/videoplayback", new[] { fake }), "YouTube provider lookalikes cannot use the fallback");
        Require(!supportsYouTube("http://rr1.googlevideo.com/videoplayback", new[] { fake }), "YouTube media fallback requires HTTPS");
        Require(!supportsYouTube(youtubeMedia, new[] { publicAddress }), "YouTube public DNS uses normal Windows policy");

        var proxyOnly = typeof(AudioSources).GetMethod("YouTubeProxyOnlyAnswers", Static);
        Func<IPAddress[], IPAddress[]> selectProxyOnly = answers => (IPAddress[])proxyOnly.Invoke(null, new object[] { answers });
        var teredo = IPAddress.Parse("2001::c73b:962c");
        IPAddress[] selected = selectProxyOnly(new[] { teredo, fake });
        Require(selected != null && selected.Length == 1 && selected[0].Equals(fake) && supportsYouTube(youtubeMedia, selected),
            "Mixed Teredo and fake IPv4 can use the verified proxy with only the synthetic IPv4");
        Require(selectProxyOnly(new[] { privateAddress, teredo, fake }) == null, "Real private DNS answers remain rejected");
        Require(selectProxyOnly(new[] { teredo, publicAddress }) == null, "A Teredo response never enables direct access");
        Require(selectProxyOnly(new[] { fake, IPAddress.IPv6Loopback }) == null, "The proxy-only rule excludes other IPv6 ranges");

        var read = type.GetMethod("ReadMixedPort", Static);
        Func<string[], int> port = lines => (int)read.Invoke(null, new object[] { lines });
        Require(port(new[] { "  mixed-port: 9000", "mixed-port: 17896 # local profile port" }) == 17896, "Configured non-default top-level port is used");
        Require(port(new[] { "mixed-port: 0" }) == 0, "A disabled mixed port is respected");
        Require(port(new[] { "  mixed-port: 7890", "port: 7890", "mixed-port: 99999" }) == 0, "Nested and invalid port values do not select a listener");

        var registered = type.GetMethod("HasFlClashListener", Static);
        var endpoint = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        try
        {
            endpoint.Start();
            Require(!(bool)registered.Invoke(null, new object[] { ((IPEndPoint)endpoint.LocalEndpoint).Port }), "Unrelated listening process on loopback is not selected");
        }
        finally { endpoint.Stop(); }

        Console.WriteLine("Passed {0} policy checks", checks);
        return 0;
    }
}
