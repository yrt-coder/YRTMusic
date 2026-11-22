// YRT-GPT. Build-time architecture pins; no installed-browser or PATH fallback.
namespace YrtMusic
{
    internal static class ArchitectureConfig
    {
#if YRT_X86
        internal const string Name = "x86";
        internal const string JavaScriptRuntime = "node";
        internal const string JavaScriptExecutable = "node.exe";
        internal const long WebViewLoaderLength = 155528;
        internal const string WebViewLoaderSha256 = "1D348D3C0A5CB0D985389B68A0FD9BF966C2AED65F5E44BBC0233739B7A57F9E";
#elif YRT_ARM64
        internal const string Name = "arm64";
        internal const string JavaScriptRuntime = "deno";
        internal const string JavaScriptExecutable = "deno.exe";
        internal const long WebViewLoaderLength = 180104;
        internal const string WebViewLoaderSha256 = "05429881D918FD64A3FE4955155C1AF79E66D7B7D944034467874F420BC2265A";
#else
        internal const string Name = "x64";
        internal const string JavaScriptRuntime = "deno";
        internal const string JavaScriptExecutable = "deno.exe";
        internal const long WebViewLoaderLength = 194912;
        internal const string WebViewLoaderSha256 = "D3FCE90BDEECB08596E377DEA6A316354DD8949E32FF09B89D51BE00C14E21B6";
#endif
        internal const string WebViewRuntimeDirectory = "Microsoft.WebView2.FixedVersionRuntime.156.0.4314.58." + Name;
    }
}
