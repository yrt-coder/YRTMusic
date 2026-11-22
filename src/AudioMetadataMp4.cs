// YRT-GPT. Keep iTunes-compatible fields and additional original text tags together.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace YrtMusic
{
    internal static class AudioMetadataMp4
    {
        private const int MaximumMoovBytes = 64 * 1024 * 1024;
        private sealed class Atom { internal int Offset, Size, Header; internal string Type; }

        internal static void Preserve(string file, IDictionary<string, string> tags, CancellationToken token)
        {
            if (tags.Count == 0) return;
            string temporary = file + ".mp4tags";
            bool owned = false;
            try
            {
                using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    token.ThrowIfCancellationRequested(); long position = 0, moovAt = -1, moovSize = 0;
                    while (position < input.Length)
                    {
                        input.Position = position; byte[] header = Read(input, 8); long size = U32(header, 0); string type = Encoding.ASCII.GetString(header, 4, 4); int headerSize = 8;
                        if (size == 1) { size = checked((long)U64(Read(input, 8), 0)); headerSize = 16; }
                        else if (size == 0) size = input.Length - position;
                        if (size < headerSize || size > input.Length - position) throw Invalid();
                        if (type == "moov") { if (moovAt >= 0 || size > MaximumMoovBytes) throw Invalid(); moovAt = position; moovSize = size; }
                        position = checked(position + size);
                    }
                    if (moovAt < 0) throw Invalid();
                    input.Position = moovAt; byte[] original = Read(input, checked((int)moovSize));
                    byte[] changed = AddMetadata(original, tags);
                    if (changed.Length > MaximumMoovBytes) throw Invalid();
                    long delta = changed.Length - moovSize;
                    if (input.Length + delta > AudioConversionService.MaximumOutputBytes) throw Invalid();
                    AdjustOffsets(changed, 0, changed.Length, checked(moovAt + moovSize), delta);
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        owned = true;
                        input.Position = 0; Copy(input, output, moovAt, token); output.Write(changed, 0, changed.Length);
                        input.Position = moovAt + moovSize; Copy(input, output, input.Length - input.Position, token); output.Flush(true);
                    }
                }
                token.ThrowIfCancellationRequested(); File.Replace(temporary, file, null); owned = false;
            }
            finally { if (owned && File.Exists(temporary)) File.Delete(temporary); }
        }
        private static byte[] AddMetadata(byte[] moov, IDictionary<string, string> tags)
        {
            var extra = new MemoryStream();
            foreach (var entry in tags)
            {
                if (entry.Key.Equals("major_brand", StringComparison.OrdinalIgnoreCase) || entry.Key.Equals("minor_version", StringComparison.OrdinalIgnoreCase) || entry.Key.Equals("compatible_brands", StringComparison.OrdinalIgnoreCase) || entry.Key.Equals("encoder", StringComparison.OrdinalIgnoreCase) || entry.Key.Equals("metadata_block_picture", StringComparison.OrdinalIgnoreCase)) continue;
                byte[] mean = FullBoxText("com.apple.iTunes"), name = FullBoxText(entry.Key), text = Encoding.UTF8.GetBytes(entry.Value);
                byte[] data = new byte[checked(text.Length + 8)]; data[3] = 1; Buffer.BlockCopy(text, 0, data, 8, text.Length);
                byte[] item = Box("----", Join(Box("mean", mean), Box("name", name), Box("data", data))); extra.Write(item, 0, item.Length);
                if (extra.Length > MaximumMoovBytes / 2) throw Invalid();
            }
            using (extra)
            {
                if ((long)moov.Length + extra.Length + 128 > MaximumMoovBytes) throw Invalid();
                return RewriteMetadata(moov, "moov", extra.ToArray());
            }
        }
        private static byte[] RewriteMetadata(byte[] container, string type, byte[] extra)
        {
            Atom own = Parse(container, 0, container.Length); if (own.Type != type || own.Size != container.Length) throw Invalid();
            int prefix = type == "meta" ? 4 : 0; string wanted = type == "moov" ? "udta" : type == "udta" ? "meta" : "ilst";
            var payload = new MemoryStream(); payload.Write(container, own.Header, prefix); int at = own.Header + prefix; bool found = false;
            while (at < container.Length)
            {
                Atom atom = Parse(container, at, container.Length); byte[] bytes = Slice(container, at, atom.Size);
                if (atom.Type == wanted && !found)
                {
                    found = true;
                    if (wanted == "ilst") bytes = Box("ilst", Join(Slice(bytes, atom.Header, bytes.Length - atom.Header), extra));
                    else bytes = RewriteMetadata(bytes, wanted, extra);
                }
                payload.Write(bytes, 0, bytes.Length); at += atom.Size;
            }
            if (!found)
            {
                byte[] bytes = Box("ilst", extra);
                if (wanted != "ilst")
                {
                    byte[] handler = new byte[25]; Buffer.BlockCopy(Encoding.ASCII.GetBytes("mdirappl"), 0, handler, 8, 8);
                    bytes = Box("meta", Join(new byte[4], Box("hdlr", handler), bytes));
                    if (wanted == "udta") bytes = Box("udta", bytes);
                }
                payload.Write(bytes, 0, bytes.Length);
            }
            using (payload) return Box(type, payload.ToArray());
        }
        private static void AdjustOffsets(byte[] bytes, int begin, int end, long movedBoundary, long delta)
        {
            int at = begin;
            while (at < end)
            {
                Atom atom = Parse(bytes, at, end); int payload = at + atom.Header;
                if (atom.Type == "stco" || atom.Type == "co64")
                {
                    if (atom.Size < atom.Header + 8) throw Invalid(); uint count = U32(bytes, payload + 4); int width = atom.Type == "stco" ? 4 : 8;
                    if (count > (atom.Size - atom.Header - 8) / width) throw Invalid();
                    for (uint index = 0; index < count; index++)
                    {
                        int entry = checked(payload + 8 + (int)index * width); ulong old = width == 4 ? U32(bytes, entry) : U64(bytes, entry);
                        if (old < (ulong)movedBoundary) continue;
                        ulong updated = checked((ulong)(checked((long)old + delta)));
                        if (width == 4) { if (updated > UInt32.MaxValue) throw Invalid(); Put32(bytes, entry, (uint)updated); }
                        else Put64(bytes, entry, updated);
                    }
                }
                else if (atom.Type == "moov" || atom.Type == "trak" || atom.Type == "mdia" || atom.Type == "minf" || atom.Type == "stbl" || atom.Type == "edts" || atom.Type == "dinf" || atom.Type == "udta") AdjustOffsets(bytes, payload, at + atom.Size, movedBoundary, delta);
                else if (atom.Type == "meta") { if (atom.Size < atom.Header + 4) throw Invalid(); AdjustOffsets(bytes, payload + 4, at + atom.Size, movedBoundary, delta); }
                at += atom.Size;
            }
        }
        private static Atom Parse(byte[] data, int at, int end)
        {
            if (at < 0 || end > data.Length || end - at < 8) throw Invalid(); long size = U32(data, at); int header = 8;
            if (size == 1) { if (end - at < 16) throw Invalid(); size = checked((long)U64(data, at + 8)); header = 16; }
            else if (size == 0) size = end - at;
            if (size < header || size > end - at) throw Invalid();
            return new Atom { Offset = at, Size = checked((int)size), Header = header, Type = Encoding.ASCII.GetString(data, at + 4, 4) };
        }
        private static byte[] FullBoxText(string value) { byte[] text = Encoding.UTF8.GetBytes(value), result = new byte[text.Length + 4]; Buffer.BlockCopy(text, 0, result, 4, text.Length); return result; }
        private static byte[] Box(string type, byte[] payload) { if (payload.Length > MaximumMoovBytes - 8) throw Invalid(); byte[] result = new byte[checked(payload.Length + 8)]; Put32(result, 0, checked((uint)result.Length)); Buffer.BlockCopy(Encoding.ASCII.GetBytes(type), 0, result, 4, 4); Buffer.BlockCopy(payload, 0, result, 8, payload.Length); return result; }
        private static byte[] Join(params byte[][] parts) { int size = 0; foreach (byte[] part in parts) size = checked(size + part.Length); if (size > MaximumMoovBytes) throw Invalid(); byte[] result = new byte[size]; int at = 0; foreach (byte[] part in parts) { Buffer.BlockCopy(part, 0, result, at, part.Length); at += part.Length; } return result; }
        private static byte[] Slice(byte[] bytes, int start, int count) { byte[] result = new byte[count]; Buffer.BlockCopy(bytes, start, result, 0, count); return result; }
        private static byte[] Read(Stream input, int count) { byte[] result = new byte[count]; int at = 0; while (at < count) { int read = input.Read(result, at, count - at); if (read == 0) throw Invalid(); at += read; } return result; }
        private static void Copy(Stream input, Stream output, long length, CancellationToken token) { byte[] buffer = new byte[65536]; while (length > 0) { token.ThrowIfCancellationRequested(); int read = input.Read(buffer, 0, (int)Math.Min(length, buffer.Length)); if (read == 0) throw Invalid(); output.Write(buffer, 0, read); length -= read; } }
        private static uint U32(byte[] bytes, int at) { return ((uint)bytes[at] << 24) | ((uint)bytes[at + 1] << 16) | ((uint)bytes[at + 2] << 8) | bytes[at + 3]; }
        private static ulong U64(byte[] bytes, int at) { return ((ulong)U32(bytes, at) << 32) | U32(bytes, at + 4); }
        private static void Put32(byte[] bytes, int at, uint value) { bytes[at] = (byte)(value >> 24); bytes[at + 1] = (byte)(value >> 16); bytes[at + 2] = (byte)(value >> 8); bytes[at + 3] = (byte)value; }
        private static void Put64(byte[] bytes, int at, ulong value) { Put32(bytes, at, (uint)(value >> 32)); Put32(bytes, at + 4, (uint)value); }
        private static InvalidDataException Invalid() { return new InvalidDataException("The M4A metadata could not be preserved safely."); }
    }
}
