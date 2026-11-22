// YRT-GPT. Retrieve lyrics evidence from the exact video's original description.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class YouTubeClient
    {
        internal async Task<string> GetOriginalLyricsDescriptionAsync(MusicItem item, CancellationToken token)
        {
            string id = ItemId(item); Dictionary<string, object> metadata = null;
            // Deliberately request no captions, subtitle files, audio, playlists, credentials or plugins.
            await InvokeAsync(new[] { "--no-playlist", "--dump-single-json", "--no-write-subs", "--no-write-auto-subs", Canonical(id) }, true, 45000, 8 * 1024 * 1024, 8 * 1024 * 1024, token,
                delegate(string line) { if (metadata != null) throw Failure("InvalidResponse", "YouTube returned unexpected metadata."); metadata = Json(line); }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (metadata == null || Text(metadata, "id") != id) throw Failure("InvalidResponse", "YouTube returned metadata for another track.");
            string description = Text(metadata, "description");
            if (description != null && description.Length > ExperimentalLyricsParser.MaximumCharacters) throw Failure("OutputLimit", "The original YouTube description exceeded its supported size.");
            return description;
        }
    }
}
