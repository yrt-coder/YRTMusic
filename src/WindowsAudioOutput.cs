// YRT-GPT. Read the default playback endpoint's configured shared-mode device format.
using System;
using System.Runtime.InteropServices;

namespace YrtMusic
{
    internal sealed class WindowsAudioOutput
    {
        public string Name { get; private set; }
        public int? SampleRate { get; private set; }
        public int? BitDepth { get; private set; }
        public int? ChannelCount { get; private set; }

        private static readonly Guid EnumeratorClass = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly PropertyKey FriendlyName = new PropertyKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
        private static readonly PropertyKey DeviceFormat = new PropertyKey("F19F064D-082C-4E27-BC73-6882A1BB8E4C", 0);

        internal static WindowsAudioOutput ReadDefault()
        {
            IDeviceEnumerator enumerator = null;
            IDevice device = null;
            IPropertyStore properties = null;
            try
            {
                enumerator = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClass, true));
                enumerator.GetDefaultAudioEndpoint(0, 0, out device); // eRender, eConsole
                device.OpenPropertyStore(0, out properties); // STGM_READ
                var output = new WindowsAudioOutput();
                PropertyKey name = FriendlyName, format = DeviceFormat;
                PropVariant value = default(PropVariant);
                try
                {
                    if (properties.GetValue(ref name, out value) >= 0 && value.Type == VarEnum.VT_LPWSTR)
                        output.Name = Marshal.PtrToStringUni(value.Pointer);
                }
                finally { PropVariantClear(ref value); }
                try
                {
                    if (properties.GetValue(ref format, out value) >= 0 && value.Type == VarEnum.VT_BLOB)
                        output.ReadWaveFormat(value.Data);
                }
                finally { PropVariantClear(ref value); }
                return output;
            }
            catch (COMException) { return null; }
            finally
            {
                if (properties != null) Marshal.ReleaseComObject(properties);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        private void ReadWaveFormat(Blob blob)
        {
            if (blob.ByteCount < 16 || blob.Bytes == IntPtr.Zero) return;
            int formatTag = (ushort)Marshal.ReadInt16(blob.Bytes, 0);
            int channels = (ushort)Marshal.ReadInt16(blob.Bytes, 2);
            int rate = Marshal.ReadInt32(blob.Bytes, 4);
            int bits = (ushort)Marshal.ReadInt16(blob.Bytes, 14);
            // WAVEFORMATEXTENSIBLE can use a larger sample container than its valid bit depth.
            if (formatTag == 0xfffe && blob.ByteCount >= 40 && (ushort)Marshal.ReadInt16(blob.Bytes, 16) >= 22)
            {
                int validBits = (ushort)Marshal.ReadInt16(blob.Bytes, 18);
                if (validBits > 0 && validBits <= bits) bits = validBits;
            }
            if (channels > 0) ChannelCount = channels;
            if (rate > 0) SampleRate = rate;
            if (bits > 0) BitDepth = bits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            internal Guid FormatId;
            internal int PropertyId;
            internal PropertyKey(string formatId, int propertyId)
            {
                FormatId = new Guid(formatId);
                PropertyId = propertyId;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Blob
        {
            internal uint ByteCount;
            internal IntPtr Bytes;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct PropVariant
        {
            [FieldOffset(0)] private ushort type;
            [FieldOffset(8)] internal IntPtr Pointer;
            [FieldOffset(8)] internal Blob Data;
            internal VarEnum Type { get { return (VarEnum)type; } }
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid iid, int context, IntPtr parameters, out IntPtr instance);
            void OpenPropertyStore(int mode, out IPropertyStore properties);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out int count);
            void GetAt(int index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }
    }
}
