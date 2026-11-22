// YRT-GPT. Download choices describe real audio containers and codecs.
using System;

namespace YrtMusic
{
    public enum AudioFormat { Mp3, Flac, Wav, M4a, Aac, Ogg }

    public static class AudioFormats
    {
        public static AudioFormat[] All { get { return new[] { AudioFormat.Mp3, AudioFormat.Flac, AudioFormat.Wav, AudioFormat.M4a, AudioFormat.Aac, AudioFormat.Ogg }; } }
        public static string Name(AudioFormat format) { return Extension(format).Substring(1).ToUpperInvariant(); }
        public static string Extension(AudioFormat format)
        {
            switch (format)
            {
                case AudioFormat.Mp3: return ".mp3"; case AudioFormat.Flac: return ".flac";
                case AudioFormat.Wav: return ".wav"; case AudioFormat.M4a: return ".m4a";
                case AudioFormat.Aac: return ".aac"; case AudioFormat.Ogg: return ".ogg";
                default: throw new ArgumentOutOfRangeException("format");
            }
        }
        public static AudioFormat Parse(string value)
        {
            value = (value ?? "").Trim().TrimStart('.');
            foreach (AudioFormat candidate in All) if (String.Equals(value, Name(candidate), StringComparison.OrdinalIgnoreCase)) return candidate;
            throw new ArgumentException("Select a supported download format.", "value");
        }
        internal static string EncodingArguments(AudioFormat format, Mp3EncodingOptions mp3Encoding, int sourceSampleRate)
        {
            switch (format)
            {
                case AudioFormat.Mp3: return mp3Encoding.EncodingArguments(sourceSampleRate);
                case AudioFormat.Flac: return "-c:a flac -compression_level 5 -f flac";
                case AudioFormat.Wav: return "-c:a pcm_s16le -rf64 auto -f wav";
                case AudioFormat.M4a: return "-c:a aac -b:a 192k -movflags +faststart -f ipod";
                case AudioFormat.Aac: return "-c:a aac -b:a 192k -f adts";
                // FFmpeg's native Vorbis encoder is available in every shipped architecture.
                // It accepts stereo; mono is duplicated without dropping its original samples.
                case AudioFormat.Ogg: return "-c:a vorbis -strict experimental -ac 2 -q:a 5 -f ogg";
                default: throw new ArgumentOutOfRangeException("format");
            }
        }
        internal static bool Matches(AudioFormat format, string container, string codec)
        {
            switch (format)
            {
                case AudioFormat.Mp3: return HasContainer(container, "mp3") && codec == "mp3";
                case AudioFormat.Flac: return HasContainer(container, "flac") && codec == "flac";
                case AudioFormat.Wav: return HasContainer(container, "wav") && codec != null && codec.StartsWith("pcm_", StringComparison.Ordinal);
                case AudioFormat.M4a: return HasContainer(container, "mov") && (codec == "aac" || codec == "alac");
                case AudioFormat.Aac: return HasContainer(container, "aac") && codec == "aac";
                case AudioFormat.Ogg: return HasContainer(container, "ogg") && codec == "vorbis";
                default: return false;
            }
        }
        private static bool HasContainer(string value, string expected)
        { foreach (string part in (value ?? "").Split(',')) if (part == expected) return true; return false; }
    }
}
