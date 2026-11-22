// YRT-GPT. WebView2 player options resolved when the app starts.
using System;
using Microsoft.Web.WebView2.Core;

namespace YrtMusic
{
    internal static class WebMediaAcceleration
    {
        internal static bool UseSoftwareRendering { get; set; }

        internal static CoreWebView2EnvironmentOptions CreateOptions(string defaultArguments)
        {
            if (!UseSoftwareRendering && String.IsNullOrEmpty(defaultArguments)) return null;
            string arguments = defaultArguments ?? "";
            if (UseSoftwareRendering) arguments = (arguments + " --disable-gpu").Trim();
            return new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = arguments };
        }
    }
}
