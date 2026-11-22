// YRT-GPT. Explicit MP3 settings use the built-in FFmpeg/LAME component.
using System;
using System.Globalization;

namespace YrtMusic
{
    public enum Mp3EncodingMode { Automatic, Cbr, Vbr }
    public enum Mp3TagMode { Automatic, Id3v1, Id3v23, Id3v24, None }

    public sealed class Mp3EncodingOptions
    {
        private static readonly int[] SupportedBitrates = { 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
        public static readonly Mp3EncodingOptions Default = new Mp3EncodingOptions(Mp3EncodingMode.Automatic, 192, 2);
        public static int[] BitratesKbps { get { return (int[])SupportedBitrates.Clone(); } }
        public Mp3EncodingMode Mode { get; private set; }
        public int BitrateKbps { get; private set; }
        public int Quality { get; private set; }
        public Mp3TagMode TagMode { get; private set; }

        public Mp3EncodingOptions(Mp3EncodingMode mode, int bitrateKbps, int quality)
            : this(mode, bitrateKbps, quality, Mp3TagMode.Automatic) { }

        public Mp3EncodingOptions(Mp3EncodingMode mode, int bitrateKbps, int quality, Mp3TagMode tagMode)
        {
            Mode = Enum.IsDefined(typeof(Mp3EncodingMode), mode) ? mode : Mp3EncodingMode.Automatic;
            BitrateKbps = Array.IndexOf(SupportedBitrates, bitrateKbps) >= 0 ? bitrateKbps : 192;
            Quality = quality >= 0 && quality <= 9 ? quality : 2;
            TagMode = Enum.IsDefined(typeof(Mp3TagMode), tagMode) ? tagMode : Mp3TagMode.Automatic;
        }

        internal bool SupportsAttachedArtwork
        {
            get { return TagMode != Mp3TagMode.None && TagMode != Mp3TagMode.Id3v1; }
        }

        internal string TagArguments()
        {
            switch (TagMode)
            {
                case Mp3TagMode.Id3v1: return " -id3v2_version 0 -write_id3v1 1";
                case Mp3TagMode.Id3v23: return " -id3v2_version 3";
                case Mp3TagMode.Id3v24: return " -id3v2_version 4";
                case Mp3TagMode.None: return " -id3v2_version 0 -write_id3v1 0";
                default: return "";
            }
        }

        internal string EncodingArguments(int sourceSampleRate)
        {
            string rateControl;
            if (Mode == Mp3EncodingMode.Cbr)
            {
                // MPEG-1 supports every offered CBR rate. Retain the source rate when it is already MPEG-1 compatible.
                int sampleRate = sourceSampleRate == 32000 || sourceSampleRate == 48000 ? sourceSampleRate : 44100;
                rateControl = "-b:a " + BitrateKbps.ToString(CultureInfo.InvariantCulture) + "k -ar " + sampleRate.ToString(CultureInfo.InvariantCulture);
            }
            else rateControl = "-q:a " + (Mode == Mp3EncodingMode.Vbr ? Quality : 2).ToString(CultureInfo.InvariantCulture);
            return "-c:a libmp3lame " + rateControl + TagArguments() + " -write_xing 1 -f mp3";
        }
    }
}
