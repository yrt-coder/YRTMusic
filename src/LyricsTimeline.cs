// YRT-GPT. Parse LRC timestamps for display and preserve untimed lyric text.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace YrtMusic
{
    internal sealed class LyricsTimeline
    {
        private static readonly Regex Timestamp = new Regex(
            @"\[([0-9]{1,3}):([0-5][0-9])(?:[.:]([0-9]{1,3}))?\]", RegexOptions.CultureInvariant);
        private static readonly Regex Offset = new Regex(
            @"^\[offset:\s*([+-]?[0-9]+)\s*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Metadata = new Regex(
            @"^\[(?:ar|ti|al|au|by|offset|re|ve|length):[^\]]*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private const int MaximumBytes = 1024 * 1024;
        private const int MaximumCues = 6000;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Encoding StrictGb18030 = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        private readonly int[] cueTimes;
        private readonly int[] cuePositions;
        private readonly int[] cueLengths;

        private LyricsTimeline(string text, int[] times, int[] positions, int[] lengths)
        {
            Text = text;
            cueTimes = times;
            cuePositions = positions;
            cueLengths = lengths;
        }

        internal string Text { get; private set; }
        internal bool HasTiming { get { return cueTimes.Length != 0; } }
        internal int CueCount { get { return cueTimes.Length; } }
        internal int CueStart(int index) { return cuePositions[index]; }
        internal int CueLength(int index) { return cueLengths[index]; }
        internal double CueTime(int index) { return cueTimes[index] / 1000.0; }

        internal bool HasSameContent(LyricsTimeline other)
        {
            return other != null && String.Equals(Text, other.Text, StringComparison.Ordinal) &&
                cueTimes.SequenceEqual(other.cueTimes) && cuePositions.SequenceEqual(other.cuePositions) &&
                cueLengths.SequenceEqual(other.cueLengths);
        }

        internal LyricsTimeline WithCompactCueSpacing()
        {
            if (cuePositions.Length < 2) return this;
            var text = new StringBuilder(Text.Length);
            var positions = new int[cuePositions.Length];
            int previous = 0;
            for (int index = 0; index < cuePositions.Length; index++)
            {
                int start = cuePositions[index];
                int end = start;
                if (start >= previous + 2 && Text[start - 2] == '\n' && Text[start - 1] == '\n') end--;
                text.Append(Text, previous, end - previous);
                positions[index] = text.Length;
                previous = start;
            }
            text.Append(Text, previous, Text.Length - previous);
            return new LyricsTimeline(text.ToString(), cueTimes, positions, cueLengths);
        }

        internal int CueAtCharacter(int position)
        {
            int index = Array.BinarySearch(cuePositions, position);
            if (index >= 0) return index;
            index = ~index;
            if (index == 0) return 0;
            if (index == cuePositions.Length) return index - 1;
            int prevEnd = cuePositions[index - 1] + cueLengths[index - 1];
            return position - prevEnd <= cuePositions[index] - position ? index - 1 : index;
        }

        internal int CueAt(double position)
        {
            if (Double.IsNaN(position) || position < 0 || !HasTiming) return -1;
            int milliseconds = (int)Math.Min(Int32.MaxValue, position * 1000);
            int index = Array.BinarySearch(cueTimes, milliseconds);
            return index >= 0 ? index : ~index - 1;
        }

        internal static LyricsTimeline Read(string path, string format)
        {
            byte[] bytes;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length < 1 || file.Length > MaximumBytes) return null;
                bytes = new byte[(int)file.Length];
                int filled = 0;
                while (filled < bytes.Length)
                {
                    int read = file.Read(bytes, filled, bytes.Length - filled);
                    if (read == 0) return null;
                    filled += read;
                }
            }
            return Parse(DecodeLocalLyrics(bytes).TrimStart('\uFEFF'), format);
        }

        private static string DecodeLocalLyrics(byte[] bytes)
        {
            if (bytes.Length > 1 && bytes[0] == 0xff && bytes[1] == 0xfe)
                return new UnicodeEncoding(false, true, true).GetString(bytes);
            if (bytes.Length > 1 && bytes[0] == 0xfe && bytes[1] == 0xff)
                return new UnicodeEncoding(true, true, true).GetString(bytes);
            if (bytes.Length > 2 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
                return StrictUtf8.GetString(bytes);
            try { return StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException) { return StrictGb18030.GetString(bytes); }
        }

        internal static LyricsTimeline Parse(string input, string format)
        {
            if (String.IsNullOrWhiteSpace(input) || input.Length > ExperimentalLyricsParser.MaximumCharacters ||
                input.IndexOf('\0') >= 0) return null;
            string normalized = input.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (!String.Equals(format, "lrc", StringComparison.OrdinalIgnoreCase)) return Plain(normalized);
            var cues = new SortedDictionary<int, List<string>>();
            var untimed = new List<string>();
            int offset = 0;
            int cueCount = 0;
            int projectedLength = 0;
            foreach (string raw in normalized.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                Match offsetMatch = Offset.Match(line);
                int parsedOffset;
                if (offsetMatch.Success && Int32.TryParse(offsetMatch.Groups[1].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out parsedOffset))
                    offset = parsedOffset;
                if (Metadata.IsMatch(line)) continue;

                var starts = new List<int>();
                int cursor = 0;
                for (Match match = Timestamp.Match(line); match.Success && match.Index == cursor; match = match.NextMatch())
                {
                    starts.Add(TimeInMilliseconds(match));
                    if (++cueCount > MaximumCues) return null;
                    cursor += match.Length;
                }
                string lyric = line.Substring(cursor).Trim();
                if (lyric.Length == 0) continue;
                // One line can have many timestamps; bound its expanded display size.
                long addedLength = (long)Math.Max(1, starts.Count) * (lyric.Length + 2);
                if (addedLength > ExperimentalLyricsParser.MaximumCharacters - projectedLength) return null;
                projectedLength += (int)addedLength;
                if (starts.Count == 0) { untimed.Add(lyric); continue; }
                foreach (int start in starts)
                {
                    List<string> lines;
                    if (!cues.TryGetValue(start, out lines)) cues.Add(start, lines = new List<string>());
                    if (!lines.Contains(lyric)) lines.Add(lyric);
                }
            }

            if (cues.Count == 0) return Plain(String.Join("\n", untimed));
            var text = new StringBuilder();
            var times = new List<int>();
            var positions = new List<int>();
            var lengths = new List<int>();
            foreach (var group in cues)
            {
                int time = (int)Math.Max(0, Math.Min(Int32.MaxValue, (long)group.Key + offset));
                string lyrics = String.Join("\n", group.Value);
                if (text.Length > 0) text.Append("\n\n");
                if (times.Count != 0 && times[times.Count - 1] == time)
                    lengths[lengths.Count - 1] = text.Length - positions[positions.Count - 1] + lyrics.Length;
                else
                {
                    times.Add(time);
                    positions.Add(text.Length);
                    lengths.Add(lyrics.Length);
                }
                text.Append(lyrics);
            }
            if (untimed.Count != 0) text.Append("\n\n").Append(String.Join("\n", untimed));
            return new LyricsTimeline(text.ToString(), times.ToArray(), positions.ToArray(), lengths.ToArray());
        }

        private static LyricsTimeline Plain(string text)
        {
            return String.IsNullOrWhiteSpace(text) ? null :
                new LyricsTimeline(text, new int[0], new int[0], new int[0]);
        }

        private static int TimeInMilliseconds(Match match)
        {
            return Int32.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 60000 +
                Int32.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 1000 +
                Int32.Parse(match.Groups[3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
        }
    }
}
