// YRT-GPT. Online videos use the controls of the official YouTube player.
using System;
using System.Net;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private static string BuildYouTubeVideoDocument(string videoId, string nonce)
        {
            string embed = "https://www.youtube.com/embed/" + Uri.EscapeDataString(videoId) +
                "?enablejsapi=1&controls=1&fs=1&origin=" + Uri.EscapeDataString(YouTubeVideoOrigin);
            string escapedNonce = WebUtility.HtmlEncode(nonce);
            return "<!doctype html><html lang='" + WebUtility.HtmlEncode(I18n.Language) + "'><head>" +
                "<meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>" +
                "<title>YRT Music · YouTube</title><style nonce='" + escapedNonce + "'>" + YouTubeVideoStyle + "</style></head>" +
                "<body><main id='video-shell'><iframe id='youtube-player' title='YouTube video player' src='" +
                WebUtility.HtmlEncode(embed) + "' referrerpolicy='strict-origin-when-cross-origin'" +
                " allow='autoplay; encrypted-media; fullscreen; picture-in-picture' allowfullscreen></iframe>" +
                "<p id='video-message' role='status' data-unavailable='" +
                VideoText("The YouTube video could not be loaded in this window.") + "' data-embedding-blocked='" +
                VideoText("YouTube does not allow this video to be played in an embedded player.") + "' hidden></p></main>" +
                "<script nonce='" + escapedNonce + "'>" + YouTubeVideoScript + "</script>" +
                "<script async src='https://www.youtube.com/iframe_api'></script></body></html>";
        }

        private static string VideoText(string key) { return WebUtility.HtmlEncode(I18n.T(key)); }

        private const string YouTubeVideoStyle = @"
            html,body{width:100%;height:100%;margin:0;background:#0f1113;color:#f3f7f5;
                font:14px 'Segoe UI','Microsoft YaHei UI',sans-serif;}
            #video-shell{height:100%;display:grid;grid-template-rows:minmax(200px,1fr) auto;}
            iframe{display:block;width:100%;height:100%;border:0;background:#0f1113;}
            #video-message{margin:0;padding:10px 14px;background:#1a2022;}
        ";

        private const string YouTubeVideoScript = @"
            (() => {
                const message = document.getElementById('video-message');
                let player, ready = false, state = -1, error = null;
                const read = (method, fallback) => ready ? player[method]() : fallback;
                window.yrtMv = Object.freeze({
                    get ready(){ return ready; }, get state(){ return state; }, get error(){ return error; },
                    position: () => read('getCurrentTime', 0),
                    duration: () => read('getDuration', 0),
                    speed: () => read('getPlaybackRate', 1),
                    volume: () => read('getVolume', 100),
                    muted: () => read('isMuted', false)
                });
                window.onYouTubeIframeAPIReady = () => {
                    player = new YT.Player('youtube-player', { events: {
                        onReady: event => {
                            player = event.target;
                            ready = true;
                            state = read('getPlayerState', -1);
                            error = null;
                            message.hidden = true;
                        },
                        onStateChange: event => { state = event.data; },
                        onError: event => {
                            error = event.data;
                            ready = false;
                            message.textContent = error === 101 || error === 150
                                ? message.dataset.embeddingBlocked : message.dataset.unavailable;
                            message.hidden = false;
                        }
                    }});
                };
            })();
        ";
    }
}

