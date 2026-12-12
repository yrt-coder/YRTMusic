using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal static class WindowsAudioSessionBranding
    {
        private const string DisplayName = "YRT音乐";
        private static readonly string IconPath = typeof(WindowsAudioSessionBranding).Assembly.Location + ",0";
        private static readonly int[] RetryDelays = { 0, 150, 300, 600, 1000 };

        internal static void ApplyToHost(Func<bool> isCurrent)
        {
            ApplyDuringPlayback(() => Task.FromResult(new[] { GetCurrentProcessId() }), isCurrent);
        }

        internal static void ApplyDuringPlayback(Func<Task<uint[]>> getOwnedProcesses, Func<bool> isCurrent)
        {
            Task.Run(async delegate
            {
                try
                {
                    foreach (int delay in RetryDelays)
                    {
                        if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);
                        if (!isCurrent()) return;
                        uint[] owned = await getOwnedProcesses().ConfigureAwait(false);
                        if (owned.Length != 0 && isCurrent() &&
                            ApplyToActiveRenderDevices(new HashSet<uint>(owned), isCurrent)) return;
                    }
                }
                catch
                {
                    // Session metadata is optional and must never interrupt playback.
                }
            });
        }

        private static bool ApplyToActiveRenderDevices(HashSet<uint> owned, Func<bool> isCurrent)
        {
            IDeviceEnumerator devices = null;
            IDeviceCollection renderDevices = null;
            try
            {
                devices = (IDeviceEnumerator)new MMDeviceEnumerator();
                uint count;
                if (devices.EnumAudioEndpoints(0, 1, out renderDevices) < 0 ||
                    renderDevices == null || renderDevices.GetCount(out count) < 0) return false;

                bool applied = false;
                for (uint index = 0; index < count && isCurrent(); index++)
                {
                    IDevice device = null;
                    try
                    {
                        if (renderDevices.Item(index, out device) >= 0 && device != null)
                            applied |= ApplyToDevice(device, owned, isCurrent);
                    }
                    finally { Release(device); }
                }
                return applied;
            }
            finally
            {
                Release(renderDevices);
                Release(devices);
            }
        }

        private static bool ApplyToDevice(IDevice device, HashSet<uint> owned, Func<bool> isCurrent)
        {
            object service = null;
            ISessionEnumerator sessions = null;
            try
            {
                Guid managerId = typeof(ISessionManager2).GUID;
                if (device.Activate(ref managerId, 23, IntPtr.Zero, out service) < 0) return false;
                var manager = service as ISessionManager2;
                int count;
                if (manager == null || manager.GetSessionEnumerator(out sessions) < 0 ||
                    sessions == null || sessions.GetCount(out count) < 0) return false;

                bool applied = false;
                for (int index = 0; index < count && isCurrent(); index++)
                {
                    object entry = null;
                    try
                    {
                        if (sessions.GetSession(index, out entry) < 0) continue;
                        var session = entry as ISessionControl2;
                        uint process;
                        int state;
                        // A multi-process session reports its initial creator. Only brand sessions created by our own processes.
                        if (session == null || session.GetProcessId(out process) < 0 || process == 0 || !owned.Contains(process) ||
                            session.GetState(out state) < 0 || state != 1 || !isCurrent()) continue;
                        Guid context = Guid.Empty;
                        int nameResult = session.SetDisplayName(DisplayName, ref context);
                        int iconResult = session.SetIconPath(IconPath, ref context);
                        applied |= nameResult >= 0 && iconResult >= 0;
                    }
                    finally { Release(entry); }
                }
                return applied;
            }
            finally
            {
                Release(sessions);
                Release(service);
            }
        }

        private static void Release(object value)
        {
            if (value != null) Marshal.ReleaseComObject(value);
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint stateMask, out IDeviceCollection devices);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(ref Guid sessionId, uint flags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(ref Guid sessionId, uint flags, out IntPtr volume);
            [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr value);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid context);
            [PreserveSig] int GetIconPath(out IntPtr value);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid context);
            [PreserveSig] int GetGroupingParam(out Guid grouping);
            [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
            [PreserveSig] int GetSessionIdentifier(out IntPtr value);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr value);
            [PreserveSig] int GetProcessId(out uint pid);
        }
    }
}
