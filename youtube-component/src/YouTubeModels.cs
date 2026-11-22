// YRT-GPT. Provider descriptors remain in memory and contain no browser credentials.
using System;
using System.Collections.Generic;
using System.IO;

namespace YrtMusic
{
    public sealed class YouTubeAudioDescriptor
    {
        public string Url { get; internal set; }
        public Dictionary<string, string> Headers { get; internal set; }
        public string FormatId { get; internal set; }
        public string MimeType { get; internal set; }
        public long? Length { get; internal set; }
        public double DurationSeconds { get; internal set; }
        public string Extension { get; internal set; }
        internal DateTime ExpiresUtc;
        internal YouTubeAudioDescriptor Copy()
        {
            return new YouTubeAudioDescriptor { Url = Url, Headers = new Dictionary<string, string>(Headers, StringComparer.OrdinalIgnoreCase), FormatId = FormatId, MimeType = MimeType, Length = Length, DurationSeconds = DurationSeconds, Extension = Extension, ExpiresUtc = ExpiresUtc };
        }
    }

    public sealed class YouTubeSourceException : IOException
    {
        public string Code { get; private set; }
        public YouTubeSourceException(string code, string message) : base(message) { Code = code; }
    }
}
