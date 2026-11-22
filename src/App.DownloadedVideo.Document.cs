using System;
using System.IO;
using System.Net;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private static void ServeDownloadedVideoDocument(CoreWebView2 browser, CoreWebView2Environment environment,
            string documentUrl, string mediaUrl)
        {
            string nonce = Guid.NewGuid().ToString("N");
            string headers = "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n" +
                "X-Content-Type-Options: nosniff\r\n" +
                "Content-Security-Policy: default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; " +
                "media-src 'self'; style-src 'nonce-" + nonce + "'; script-src 'nonce-" + nonce + "'";
            string html = "<!doctype html><html lang='" + WebUtility.HtmlEncode(I18n.Language) + "'><head>" +
                "<meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>" +
                "<title>YRT Music</title><style nonce='" + nonce + "'>" +
                "html,body{width:100%;height:100%;margin:0;background:#111;color:#fff;font:16px system-ui,sans-serif}" +
                "body{display:grid;place-items:center}video{width:100vw;height:100vh;object-fit:contain}p{margin:16px;text-align:center}" +
                "</style></head><body>" +
                "<video id='saved-video' aria-label='" + VideoText("Music video") +
                "' controls autoplay playsinline preload='metadata' controlslist='nodownload noremoteplayback' disablepictureinpicture src='" +
                WebUtility.HtmlEncode(mediaUrl) + "'></video>" +
                "<p id='saved-video-error' role='status' hidden>" + VideoText("The downloaded video could not be played.") + "</p>" +
                "<script nonce='" + nonce + "'>" +
                "const video = document.getElementById('saved-video');const error = document.getElementById('saved-video-error');" +
                "function showError(){video.hidden=true;error.hidden=false;}video.addEventListener('error',showError);" +
                "if(video.error)showError();" +
                "</script></body></html>";
            byte[] document = Encoding.UTF8.GetBytes(html);
            browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            browser.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs args)
            {
                string requested = args.Request.Uri;
                string method = args.Request.Method;
                // Media stays on the same loopback authority and uses its existing byte-range transport.
                if (args.ResourceContext == CoreWebView2WebResourceContext.Media &&
                    String.Equals(requested, mediaUrl, StringComparison.Ordinal) &&
                    (method == "GET" || method == "HEAD")) return;
                bool documentRequest = args.ResourceContext == CoreWebView2WebResourceContext.Document &&
                    method == "GET" && String.Equals(requested, documentUrl, StringComparison.Ordinal);
                args.Response = documentRequest
                    ? environment.CreateWebResourceResponse(new MemoryStream(document, false), 200, "OK", headers)
                    : environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Cache-Control: no-store");
            };
        }
    }
}
