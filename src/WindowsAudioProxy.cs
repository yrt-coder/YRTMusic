// YRT-GPT. Detect the mixed HTTP proxy of the current user's running FlClash client.
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace YrtMusic
{
    internal static class WindowsAudioProxy
    {
        private const int InsufficientBuffer = 122;
        private const int AddressFamilyIpv4 = 2;
        private const int ListenerTable = 3;

        internal static Uri FindFlClash(Uri target, bool gequhaiPlayer, IPAddress[] answers, bool youtube = false)
        {
            if (!CanUseFlClash(target, gequhaiPlayer, answers, youtube)) return null;
            try
            {
                using (var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    // A configured manual proxy or PAC can intentionally direct an address outside its proxy.
                    if (settings != null && (Equals(settings.GetValue("ProxyEnable"), 1) ||
                        !String.IsNullOrWhiteSpace(settings.GetValue("AutoConfigURL") as string))) return null;
                }

                string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "com.follow", "clash", "config.yaml");
                if (!File.Exists(config)) return null;
                if (!UsesFlClashTunnel(answers)) return null;
                int port = ReadMixedPort(File.ReadLines(config).Take(256));
                return port > 0 && HasFlClashListener(port)
                    ? new UriBuilder("http", IPAddress.Loopback.ToString(), port).Uri
                    : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        private static bool CanUseFlClash(Uri target, bool gequhaiPlayer, IPAddress[] answers, bool youtube)
        {
            if ((!gequhaiPlayer && !youtube) || !target.IsDefaultPort || answers.Length == 0 ||
                !answers.All(AudioSources.FakeProxyAddress)) return false;
            string host = target.IdnHost.TrimEnd('.');
            if (youtube)
                return target.Scheme == "https" && (String.Equals(host, "www.youtube.com", StringComparison.OrdinalIgnoreCase) ||
                    AudioSources.IsYouTubeMediaOrigin(target));
            return host.EndsWith(".kuwo.cn", StringComparison.OrdinalIgnoreCase);
        }

        private static int ReadMixedPort(IEnumerable<string> lines)
        {
            const string key = "mixed-port:";
            foreach (string line in lines)
            {
                if (!line.StartsWith(key, StringComparison.Ordinal)) continue;
                string setting = line.Substring(key.Length);
                int comment = setting.IndexOf('#');
                if (comment >= 0) setting = setting.Substring(0, comment);
                int port;
                return Int32.TryParse(setting.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
                    port > 0 && port <= UInt16.MaxValue ? port : 0;
            }
            return 0;
        }

        private static bool UsesFlClashTunnel(IPAddress[] answers)
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    !String.Equals(adapter.Name, "FlClash", StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(adapter.Description, "Meta Tunnel", StringComparison.OrdinalIgnoreCase)) continue;

                var ipv4 = adapter.GetIPProperties().GetIPv4Properties();
                if (ipv4 == null) continue;
                int routeIndex = ipv4.Index;
                return answers.All(address =>
                {
                    var endpoint = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
                    uint index;
                    return GetBestInterface(BitConverter.ToUInt32(endpoint.GetAddressBytes(), 0), out index) == 0 && index == routeIndex;
                });
            }
            return false;
        }

        private static bool HasFlClashListener(int port)
        {
            int size = 0;
            if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, AddressFamilyIpv4, ListenerTable, 0) != InsufficientBuffer)
                return false;

            for (int attempt = 0; attempt < 2 && size >= sizeof(int) && size <= 4 * 1024 * 1024; attempt++)
            {
                int capacity = size;
                IntPtr table = Marshal.AllocHGlobal(capacity);
                try
                {
                    int result = GetExtendedTcpTable(table, ref size, false, AddressFamilyIpv4, ListenerTable, 0);
                    if (result == InsufficientBuffer) continue;
                    if (result != 0) return false;

                    int rowSize = Marshal.SizeOf(typeof(TcpOwnerRow));
                    int count = Marshal.ReadInt32(table);
                    if (count < 0 || count > (capacity - sizeof(int)) / rowSize) return false;
                    for (int i = 0; i < count; i++)
                    {
                        var entry = (TcpOwnerRow)Marshal.PtrToStructure(
                            IntPtr.Add(table, sizeof(int) + i * rowSize), typeof(TcpOwnerRow));
                        if (entry.LocalAddress != 0 && entry.LocalAddress != BitConverter.ToUInt32(IPAddress.Loopback.GetAddressBytes(), 0))
                            continue;
                        int localPort = (ushort)IPAddress.NetworkToHostOrder(unchecked((short)entry.LocalPort));
                        if (localPort == port && IsFlClashCore(entry.ProcessId)) return true;
                    }
                    return false;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
            return false;
        }

        private static bool IsFlClashCore(int processId)
        {
            try
            {
                using (Process process = Process.GetProcessById(processId))
                    return String.Equals(process.ProcessName, "FlClashCore", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TcpOwnerRow
        {
            internal uint State;
            internal uint LocalAddress;
            internal uint LocalPort;
            internal uint RemoteAddress;
            internal uint RemotePort;
            internal int ProcessId;
        }

        [DllImport("iphlpapi.dll")]
        private static extern int GetBestInterface(uint destinationAddress, out uint interfaceIndex);

        [DllImport("iphlpapi.dll")]
        private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sorted, int family, int tableClass, uint reserved);
    }
}
