using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LagFree
{
    public class ObservedEndpoint
    {
        public string Ip { get; set; }
        public int Port { get; set; }
        public string Protocol { get; set; }
        public int Packets { get; set; }
        public long Bytes { get; set; }
        public bool IsMatchTraffic { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public double Score { get; set; }

        public ObservedEndpoint()
        {
            Ip = "";
            Protocol = "UDP";
            LastSeenUtc = DateTime.UtcNow;
        }
    }

    public class ServerGeoInfo
    {
        public string Ip { get; set; }
        public string CountryCode { get; set; }
        public string RegionName { get; set; }
        public string City { get; set; }
        public string Isp { get; set; }
        public string Org { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public string MappedRegionId { get; set; }
        public string RegionShortName { get; set; }
        public string Source { get; set; }
        public bool Ok { get; set; }

        public ServerGeoInfo()
        {
            Ip = "";
            CountryCode = "";
            RegionName = "";
            City = "";
            Isp = "";
            Org = "";
            MappedRegionId = "us-east-1";
            RegionShortName = "NA-VA";
            Source = "";
            Ok = false;
        }
    }

    public class DetectedMatchServer
    {
        public ObservedEndpoint Endpoint { get; set; }
        public ServerGeoInfo Geo { get; set; }
        public bool IsMatchTraffic { get; set; }
        public int ActiveUdpSockets { get; set; }
        public int ActiveTcpSockets { get; set; }
        public bool UsingEtw { get; set; }

        public DetectedMatchServer()
        {
            Endpoint = null;
            Geo = null;
            IsMatchTraffic = false;
            ActiveUdpSockets = 0;
            ActiveTcpSockets = 0;
            UsingEtw = false;
        }
    }

    public static class IpFilterAndCidrHelper
    {
        private struct CidrRange
        {
            public uint Network;
            public uint Mask;
        }

        private static readonly object _cidrLock = new object();
        private static List<CidrRange> _awsUsEast1Cidrs = null;

        private static readonly CidrRange[] _warpV4Ranges = new CidrRange[]
        {
            MakeRange("188.114.96.0", 22),
            MakeRange("162.159.192.0", 21)
        };

        private static readonly object _ignoredLock = new object();
        private static readonly HashSet<string> _dynamicIgnoredIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> _ignoredExactIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "0.0.0.0", "127.0.0.1", "1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4", "9.9.9.9",
            "::", "::1"
        };

        public static void RegisterIgnoredIps(IEnumerable<string> ips)
        {
            if (ips == null) return;
            lock (_ignoredLock)
            {
                foreach (string ip in ips)
                {
                    if (!string.IsNullOrEmpty(ip))
                        _dynamicIgnoredIps.Add(ip.Trim());
                }
            }
        }

        public static void LoadCustomServerIps(string baseDir)
        {
            try
            {
                List<CustomServerEntry> servers = SmartRouter.LoadCustomServers(baseDir);
                HashSet<string> ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < servers.Count; i++)
                {
                    string h = servers[i].EndpointHost;
                    IPAddress parsed;
                    if (IPAddress.TryParse(h, out parsed))
                    {
                        ips.Add(parsed.ToString());
                    }
                    else if (!string.IsNullOrEmpty(h))
                    {
                        try
                        {
                            IPAddress[] resolved = Dns.GetHostAddresses(h);
                            for (int r = 0; r < resolved.Length; r++)
                                ips.Add(resolved[r].ToString());
                        }
                        catch { }
                    }
                }
                lock (_ignoredLock)
                {
                    _dynamicIgnoredIps.Clear();
                    foreach (string s in ips) _dynamicIgnoredIps.Add(s);
                }
            }
            catch { }
        }

        private static CidrRange MakeRange(string ipStr, int prefix)
        {
            CidrRange r = new CidrRange();
            byte[] b = IPAddress.Parse(ipStr).GetAddressBytes();
            uint u = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
            uint mask = prefix <= 0 ? 0u : (prefix >= 32 ? 0xFFFFFFFFu : (0xFFFFFFFFu << (32 - prefix)));
            r.Mask = mask;
            r.Network = u & mask;
            return r;
        }

        private static uint IPv4ToUInt32(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        public static void EnsureSplitCidrsLoaded(string configsDir)
        {
            lock (_cidrLock)
            {
                if (_awsUsEast1Cidrs != null) return;
                _awsUsEast1Cidrs = new List<CidrRange>();
                if (string.IsNullOrEmpty(configsDir)) return;
                string splitPath = Path.Combine(configsDir, "warp-arc-na-split.conf");
                if (!File.Exists(splitPath)) return;

                try
                {
                    string[] lines = File.ReadAllLines(splitPath);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        Match m = Regex.Match(lines[i].Trim(), @"^AllowedIPs\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        string[] parts = m.Groups[1].Value.Split(',');
                        for (int j = 0; j < parts.Length; j++)
                        {
                            string c = parts[j].Trim();
                            string[] pair = c.Split('/');
                            if (pair.Length != 2) continue;
                            IPAddress addr;
                            int prefix;
                            if (IPAddress.TryParse(pair[0], out addr)
                                && addr.AddressFamily == AddressFamily.InterNetwork
                                && int.TryParse(pair[1], out prefix)
                                && prefix >= 8 && prefix <= 32)
                            {
                                _awsUsEast1Cidrs.Add(MakeRange(pair[0], prefix));
                            }
                        }
                    }
                }
                catch { }
            }
        }

        public static bool IsAwsUsEast1Ipv4(string ipStr)
        {
            if (string.IsNullOrEmpty(ipStr)) return false;
            IPAddress ip;
            if (!IPAddress.TryParse(ipStr, out ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                return false;
            uint u = IPv4ToUInt32(ip);

            lock (_cidrLock)
            {
                if (_awsUsEast1Cidrs == null || _awsUsEast1Cidrs.Count == 0) return false;
                for (int i = 0; i < _awsUsEast1Cidrs.Count; i++)
                {
                    if ((u & _awsUsEast1Cidrs[i].Mask) == _awsUsEast1Cidrs[i].Network)
                        return true;
                }
            }
            return false;
        }

        public static bool IsIgnorablePort(int port)
        {
            return port <= 0 || port > 65535 || port == 53 || port == 123 || port == 5353;
        }

        public static bool IsIgnorableRemoteIp(string ipStr)
        {
            if (string.IsNullOrEmpty(ipStr)) return true;
            IPAddress ip;
            if (!IPAddress.TryParse(ipStr, out ip)) return true;
            return IsIgnorableRemoteIp(ip);
        }

        public static bool IsIgnorableRemoteIp(IPAddress ip)
        {
            if (ip == null) return true;
            string s = ip.ToString();
            if (_ignoredExactIps.Contains(s)) return true;
            lock (_ignoredLock)
            {
                if (_dynamicIgnoredIps.Contains(s)) return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 0) return true;                                // 0.0.0.0/8
                if (b[0] == 10) return true;                               // 10.0.0.0/8
                if (b[0] == 127) return true;                              // 127.0.0.0/8
                if (b[0] == 169 && b[1] == 254) return true;               // 169.254.0.0/16
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;  // 172.16.0.0/12 (inclui WARP 172.16.0.2)
                if (b[0] == 192 && b[1] == 168) return true;               // 192.168.0.0/16
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true; // CGNAT 100.64.0.0/10
                if (b[0] >= 224) return true;                              // Multicast / Reserved

                uint u = IPv4ToUInt32(ip);
                for (int i = 0; i < _warpV4Ranges.Length; i++)
                {
                    if ((u & _warpV4Ranges[i].Mask) == _warpV4Ranges[i].Network)
                        return true;
                }
                return false;
            }
            else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                byte[] b = ip.GetAddressBytes();
                bool allZero = true;
                for (int i = 0; i < 15; i++) { if (b[i] != 0) { allZero = false; break; } }
                if (allZero && (b[15] == 0 || b[15] == 1)) return true; // :: / ::1
                if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true; // fe80::/10
                if ((b[0] & 0xFE) == 0xFC) return true;                 // fc00::/7
                if (b[0] == 0xFF) return true;                          // ff00::/8
                // 2606:4700:110::/48 (WARP endpoint / tunnel prefix)
                if (b[0] == 0x26 && b[1] == 0x06 && b[2] == 0x47 && b[3] == 0x00 && b[4] == 0x01 && b[5] == 0x10)
                    return true;
                return false;
            }
            return true;
        }

        public static string GetPrefixCacheKey(string ipStr)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(ipStr, out ip)) return ipStr;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                return string.Format("{0}.{1}.{2}.0/24", b[0], b[1], b[2]);
            }
            return string.Format("{0:x2}{1:x2}:{2:x2}{3:x2}:{4:x2}{5:x2}::/48", b[0], b[1], b[2], b[3], b[4], b[5]);
        }
    }

    public static class NativeIpTableReader
    {
        private const int AF_INET = 2;
        private const int AF_INET6 = 23;
        private const int TCP_TABLE_OWNER_PID_ALL = 5;
        private const int UDP_TABLE_OWNER_PID = 1;
        private const uint MIB_TCP_STATE_ESTAB = 5;
        private const uint MIB_TCP_STATE_SYN_SENT = 3;

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW_OWNER_PID
        {
            public uint state;
            public uint localAddr;
            public byte localPort1;
            public byte localPort2;
            public byte localPort3;
            public byte localPort4;
            public uint remoteAddr;
            public byte remotePort1;
            public byte remotePort2;
            public byte remotePort3;
            public byte remotePort4;
            public uint owningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCP6ROW_OWNER_PID
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] localAddr;
            public uint localScopeId;
            public byte localPort1;
            public byte localPort2;
            public byte localPort3;
            public byte localPort4;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] remoteAddr;
            public uint remoteScopeId;
            public byte remotePort1;
            public byte remotePort2;
            public byte remotePort3;
            public byte remotePort4;
            public uint state;
            public uint owningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_UDPROW_OWNER_PID
        {
            public uint localAddr;
            public byte localPort1;
            public byte localPort2;
            public byte localPort3;
            public byte localPort4;
            public uint owningPid;
        }

        public static void ReadForPids(HashSet<int> pids, out List<ObservedEndpoint> tcpEndpoints, out int udpSocketCount)
        {
            tcpEndpoints = new List<ObservedEndpoint>();
            udpSocketCount = 0;
            if (pids == null || pids.Count == 0) return;

            ReadTcp4(pids, tcpEndpoints);
            ReadTcp6(pids, tcpEndpoints);
            udpSocketCount = CountUdp4(pids);
        }

        private static void ReadTcp4(HashSet<int> pids, List<ObservedEndpoint> outList)
        {
            const uint ERROR_INSUFFICIENT_BUFFER = 122;
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            if (size <= 0) return;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                int allocSize = size + 4096;
                size = allocSize;
                IntPtr buf = Marshal.AllocHGlobal(allocSize);
                try
                {
                    uint ret = GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
                    if (ret == ERROR_INSUFFICIENT_BUFFER) continue;
                    if (ret != 0) return;

                    int count = Marshal.ReadInt32(buf);
                    IntPtr rowPtr = IntPtr.Add(buf, 4);
                    int rowSize = Marshal.SizeOf(typeof(MIB_TCPROW_OWNER_PID));
                    for (int i = 0; i < count; i++)
                    {
                        MIB_TCPROW_OWNER_PID row = (MIB_TCPROW_OWNER_PID)Marshal.PtrToStructure(rowPtr, typeof(MIB_TCPROW_OWNER_PID));
                        rowPtr = IntPtr.Add(rowPtr, rowSize);
                        if (!pids.Contains((int)row.owningPid)) continue;
                        if (row.state != MIB_TCP_STATE_ESTAB && row.state != MIB_TCP_STATE_SYN_SENT) continue;

                        IPAddress remIp = new IPAddress(row.remoteAddr);
                        int remPort = (row.remotePort1 << 8) | row.remotePort2;
                        if (IpFilterAndCidrHelper.IsIgnorableRemoteIp(remIp) || IpFilterAndCidrHelper.IsIgnorablePort(remPort))
                            continue;

                        ObservedEndpoint ep = new ObservedEndpoint();
                        ep.Ip = remIp.ToString();
                        ep.Port = remPort;
                        ep.Protocol = "TCP";
                        ep.Packets = row.state == MIB_TCP_STATE_ESTAB ? 2 : 1;
                        ep.IsMatchTraffic = (remPort != 80 && remPort != 443);
                        ep.LastSeenUtc = DateTime.UtcNow;
                        outList.Add(ep);
                    }
                    return;
                }
                catch { return; }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }

        private static void ReadTcp6(HashSet<int> pids, List<ObservedEndpoint> outList)
        {
            const uint ERROR_INSUFFICIENT_BUFFER = 122;
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0);
            if (size <= 0) return;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                int allocSize = size + 4096;
                size = allocSize;
                IntPtr buf = Marshal.AllocHGlobal(allocSize);
                try
                {
                    uint ret = GetExtendedTcpTable(buf, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0);
                    if (ret == ERROR_INSUFFICIENT_BUFFER) continue;
                    if (ret != 0) return;

                    int count = Marshal.ReadInt32(buf);
                    IntPtr rowPtr = IntPtr.Add(buf, 4);
                    int rowSize = Marshal.SizeOf(typeof(MIB_TCP6ROW_OWNER_PID));
                    for (int i = 0; i < count; i++)
                    {
                        MIB_TCP6ROW_OWNER_PID row = (MIB_TCP6ROW_OWNER_PID)Marshal.PtrToStructure(rowPtr, typeof(MIB_TCP6ROW_OWNER_PID));
                        rowPtr = IntPtr.Add(rowPtr, rowSize);
                        if (!pids.Contains((int)row.owningPid)) continue;
                        if (row.state != MIB_TCP_STATE_ESTAB && row.state != MIB_TCP_STATE_SYN_SENT) continue;

                        IPAddress remIp = new IPAddress(row.remoteAddr);
                        if (remIp.IsIPv4MappedToIPv6) remIp = remIp.MapToIPv4();
                        int remPort = (row.remotePort1 << 8) | row.remotePort2;
                        if (IpFilterAndCidrHelper.IsIgnorableRemoteIp(remIp) || IpFilterAndCidrHelper.IsIgnorablePort(remPort))
                            continue;

                        ObservedEndpoint ep = new ObservedEndpoint();
                        ep.Ip = remIp.ToString();
                        ep.Port = remPort;
                        ep.Protocol = "TCP";
                        ep.Packets = row.state == MIB_TCP_STATE_ESTAB ? 2 : 1;
                        ep.IsMatchTraffic = (remPort != 80 && remPort != 443);
                        ep.LastSeenUtc = DateTime.UtcNow;
                        outList.Add(ep);
                    }
                    return;
                }
                catch { return; }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }

        private static int CountUdp4(HashSet<int> pids)
        {
            const uint ERROR_INSUFFICIENT_BUFFER = 122;
            int size = 0;
            GetExtendedUdpTable(IntPtr.Zero, ref size, false, AF_INET, UDP_TABLE_OWNER_PID, 0);
            if (size <= 0) return 0;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                int allocSize = size + 4096;
                size = allocSize;
                IntPtr buf = Marshal.AllocHGlobal(allocSize);
                int found = 0;
                try
                {
                    uint ret = GetExtendedUdpTable(buf, ref size, false, AF_INET, UDP_TABLE_OWNER_PID, 0);
                    if (ret == ERROR_INSUFFICIENT_BUFFER) continue;
                    if (ret != 0) return 0;

                    int count = Marshal.ReadInt32(buf);
                    IntPtr rowPtr = IntPtr.Add(buf, 4);
                    int rowSize = Marshal.SizeOf(typeof(MIB_UDPROW_OWNER_PID));
                    for (int i = 0; i < count; i++)
                    {
                        MIB_UDPROW_OWNER_PID row = (MIB_UDPROW_OWNER_PID)Marshal.PtrToStructure(rowPtr, typeof(MIB_UDPROW_OWNER_PID));
                        rowPtr = IntPtr.Add(rowPtr, rowSize);
                        if (pids.Contains((int)row.owningPid)) found++;
                    }
                    return found;
                }
                catch { return 0; }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            return 0;
        }
    }

    public class KernelNetworkSniffer : IDisposable
    {
        private const string SessionName = "LAGFREE_MATCH_ETW";
        private static readonly Guid KernelNetworkProviderGuid = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        private const ulong KW_IPV4 = 0x10UL;
        private const ulong KW_IPV6 = 0x20UL;
        private const uint WNODE_FLAG_TRACED_GUID = 0x00020000;
        private const uint EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
        private const uint EVENT_TRACE_CONTROL_STOP = 1;
        private const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;
        private const uint PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
        private const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
        private const ulong INVALID_TRACEHANDLE = ulong.MaxValue;

        [StructLayout(LayoutKind.Sequential)]
        private struct WNODE_HEADER
        {
            public uint BufferSize;
            public uint ProviderId;
            public ulong HistoricalContext;
            public long TimeStamp;
            public Guid Guid;
            public uint ClientContext;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE_PROPERTIES
        {
            public WNODE_HEADER Wnode;
            public uint BufferSize;
            public uint MinimumBuffers;
            public uint MaximumBuffers;
            public uint MaximumFileSize;
            public uint LogFileMode;
            public uint FlushTimer;
            public uint EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers;
            public uint FreeBuffers;
            public uint EventsLost;
            public uint BuffersWritten;
            public uint LogBuffersLost;
            public uint RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset;
            public uint LoggerNameOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_DESCRIPTOR
        {
            public ushort Id;
            public byte Version;
            public byte Channel;
            public byte Level;
            public byte Opcode;
            public ushort Task;
            public ulong Keyword;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_HEADER
        {
            public ushort Size;
            public ushort HeaderType;
            public ushort Flags;
            public ushort EventProperty;
            public uint ThreadId;
            public uint ProcessId;
            public long TimeStamp;
            public Guid ProviderId;
            public EVENT_DESCRIPTOR EventDescriptor;
            public ulong ProcessorTime;
            public Guid ActivityId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ETW_BUFFER_CONTEXT
        {
            public byte ProcessorNumber;
            public byte Alignment;
            public ushort LoggerId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_RECORD
        {
            public EVENT_HEADER EventHeader;
            public ETW_BUFFER_CONTEXT BufferContext;
            public ushort ExtendedDataCount;
            public ushort UserDataLength;
            public IntPtr ExtendedData;
            public IntPtr UserData;
            public IntPtr UserContext;
        }

        [StructLayout(LayoutKind.Explicit, Size = 172)]
        private struct TIME_ZONE_INFORMATION
        {
            [FieldOffset(0)]
            public int Bias;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TRACE_LOGFILE_HEADER
        {
            public uint BufferSize;
            public uint Version;
            public uint ProviderVersion;
            public uint NumberOfProcessors;
            public long EndTime;
            public uint TimerResolution;
            public uint MaximumFileSize;
            public uint LogFileMode;
            public uint BuffersWritten;
            public Guid LogInstanceGuid;
            public IntPtr LoggerName;
            public IntPtr LogFileName;
            public TIME_ZONE_INFORMATION TimeZone;
            public long BootTime;
            public long PerfFreq;
            public long StartTime;
            public uint ReservedFlags;
            public uint BuffersLost;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void EventRecordCallbackDelegate(ref EVENT_RECORD eventRecord);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct EVENT_TRACE_LOGFILEW
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string LogFileName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string LoggerName;
            public long CurrentTime;
            public uint BuffersRead;
            public uint ProcessTraceMode;
            public EVENT_RECORD_HEADER_STUB CurrentEvent;
            public TRACE_LOGFILE_HEADER LogfileHeader;
            public IntPtr BufferCallback;
            public uint BufferSize;
            public uint Filled;
            public uint EventsLost;
            public EventRecordCallbackDelegate EventRecordCallback;
            public uint IsKernelTrace;
            public IntPtr Context;
        }

        // EVENT_TRACE struct (exact sizeof = 88 bytes on x64)
        [StructLayout(LayoutKind.Explicit, Size = 88)]
        private struct EVENT_RECORD_HEADER_STUB
        {
            [FieldOffset(0)]
            public ushort Size;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ControlTraceW(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll")]
        private static extern uint EnableTraceEx2(ulong traceHandle, ref Guid providerId, uint controlCode, byte level, ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

        [DllImport("advapi32.dll")]
        private static extern uint ProcessTrace([In] ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll")]
        private static extern uint CloseTrace(ulong traceHandle);

        private struct HitRecord
        {
            public DateTime TimeUtc;
            public uint Bytes;
        }

        private class FlowBucket
        {
            public string Ip;
            public int Port;
            public string Protocol;
            public List<HitRecord> Hits = new List<HitRecord>();
        }

        private readonly object _lock = new object();
        private readonly Dictionary<string, FlowBucket> _flows = new Dictionary<string, FlowBucket>(StringComparer.OrdinalIgnoreCase);
        private HashSet<int> _targetPids = new HashSet<int>();
        private ulong _sessionHandle = 0;
        private ulong _traceHandle = INVALID_TRACEHANDLE;
        private Thread _workerThread = null;
        private EventRecordCallbackDelegate _callbackRef;
        private bool _disposed = false;
        private volatile bool _isRunning = false;

        public bool IsRunning
        {
            get { return _isRunning; }
        }

        public void SetTargetPids(HashSet<int> pids)
        {
            lock (_lock)
            {
                _targetPids = pids != null ? new HashSet<int>(pids) : new HashSet<int>();
            }
        }

        public bool Start()
        {
            if (_disposed) return false;
            if (_isRunning) return true;
            if (!NetworkEngine.IsAdministrator()) return false;

            try
            {
                StopExistingSessionByName();

                int propsSize = Marshal.SizeOf(typeof(EVENT_TRACE_PROPERTIES));
                int nameBytes = Math.Max((SessionName.Length + 1) * 2, 256);
                int totalSize = propsSize + nameBytes;
                IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
                try
                {
                    ZeroMemory(propsPtr, totalSize);
                    EVENT_TRACE_PROPERTIES props = new EVENT_TRACE_PROPERTIES();
                    props.Wnode.BufferSize = (uint)totalSize;
                    props.Wnode.Flags = WNODE_FLAG_TRACED_GUID;
                    props.Wnode.ClientContext = 1; // QPC
                    props.Wnode.Guid = Guid.NewGuid();
                    props.BufferSize = 64;
                    props.MinimumBuffers = 4;
                    props.MaximumBuffers = 16;
                    props.LogFileMode = EVENT_TRACE_REAL_TIME_MODE;
                    props.FlushTimer = 1;
                    props.LoggerNameOffset = (uint)propsSize;
                    Marshal.StructureToPtr(props, propsPtr, false);

                    byte[] nameArr = Encoding.Unicode.GetBytes(SessionName + "\0");
                    Marshal.Copy(nameArr, 0, IntPtr.Add(propsPtr, propsSize), nameArr.Length);

                    uint status = StartTraceW(out _sessionHandle, SessionName, propsPtr);
                    if (status != 0)
                    {
                        _sessionHandle = 0;
                        return false;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(propsPtr);
                }

                Guid prov = KernelNetworkProviderGuid;
                uint enStatus = EnableTraceEx2(_sessionHandle, ref prov, EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4, KW_IPV4 | KW_IPV6, 0, 0, IntPtr.Zero);
                if (enStatus != 0)
                {
                    Stop();
                    return false;
                }

                _callbackRef = new EventRecordCallbackDelegate(OnEventRecord);
                EVENT_TRACE_LOGFILEW logfile = new EVENT_TRACE_LOGFILEW();
                logfile.LoggerName = SessionName;
                logfile.ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD;
                logfile.EventRecordCallback = _callbackRef;

                _traceHandle = OpenTraceW(ref logfile);
                if (_traceHandle == INVALID_TRACEHANDLE)
                {
                    Stop();
                    return false;
                }

                _isRunning = true;
                _workerThread = new Thread(ProcessTraceLoop);
                _workerThread.IsBackground = true;
                _workerThread.Name = "LAGFREE-ETW";
                _workerThread.Start();
                return true;
            }
            catch
            {
                Stop();
                return false;
            }
        }

        private void ProcessTraceLoop()
        {
            try
            {
                ulong[] handles = new ulong[] { _traceHandle };
                ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
            finally
            {
                _isRunning = false;
            }
        }

        private void OnEventRecord(ref EVENT_RECORD rec)
        {
            try
            {
                if (rec.UserData == IntPtr.Zero) return;
                ushort evId = rec.EventHeader.EventDescriptor.Id;
                // IPv4: 10=TCP send, 11=TCP recv, 12=TCP connect, 42=UDP send, 43=UDP recv
                // IPv6: 26=TCP send, 27=TCP recv, 28=TCP connect, 58=UDP send, 59=UDP recv
                bool isV4 = (evId == 10 || evId == 11 || evId == 12 || evId == 42 || evId == 43);
                bool isV6 = (evId == 26 || evId == 27 || evId == 28 || evId == 58 || evId == 59);
                if (!isV4 && !isV6) return;

                if (isV4 && rec.UserDataLength < 20) return;
                if (isV6 && rec.UserDataLength < 44) return;

                int pid = (int)Marshal.ReadInt32(rec.UserData, 0);
                if (pid <= 0) return;

                bool tracked;
                lock (_lock)
                {
                    tracked = _targetPids.Contains(pid);
                }
                if (!tracked) return;

                uint size = (uint)Marshal.ReadInt32(rec.UserData, 4);
                bool isUdp = (evId == 42 || evId == 43 || evId == 58 || evId == 59);
                bool isSend = (evId == 10 || evId == 12 || evId == 26 || evId == 28 || evId == 42 || evId == 58);

                IPAddress daddr;
                IPAddress saddr;
                int dport;
                int sport;

                if (isV4)
                {
                    byte[] db = new byte[4];
                    byte[] sb = new byte[4];
                    Marshal.Copy(IntPtr.Add(rec.UserData, 8), db, 0, 4);
                    Marshal.Copy(IntPtr.Add(rec.UserData, 12), sb, 0, 4);
                    daddr = new IPAddress(db);
                    saddr = new IPAddress(sb);
                    dport = ReadBigEndianUInt16(rec.UserData, 16);
                    sport = ReadBigEndianUInt16(rec.UserData, 18);
                }
                else
                {
                    byte[] db = new byte[16];
                    byte[] sb = new byte[16];
                    Marshal.Copy(IntPtr.Add(rec.UserData, 8), db, 0, 16);
                    Marshal.Copy(IntPtr.Add(rec.UserData, 24), sb, 0, 16);
                    daddr = new IPAddress(db);
                    saddr = new IPAddress(sb);
                    if (daddr.IsIPv4MappedToIPv6) daddr = daddr.MapToIPv4();
                    if (saddr.IsIPv4MappedToIPv6) saddr = saddr.MapToIPv4();
                    dport = ReadBigEndianUInt16(rec.UserData, 40);
                    sport = ReadBigEndianUInt16(rec.UserData, 42);
                }

                IPAddress remoteIp;
                int remotePort;
                if (isSend)
                {
                    remoteIp = daddr;
                    remotePort = dport;
                }
                else
                {
                    if (!IpFilterAndCidrHelper.IsIgnorableRemoteIp(saddr))
                    {
                        remoteIp = saddr;
                        remotePort = sport;
                    }
                    else
                    {
                        remoteIp = daddr;
                        remotePort = dport;
                    }
                }

                if (IpFilterAndCidrHelper.IsIgnorableRemoteIp(remoteIp) || IpFilterAndCidrHelper.IsIgnorablePort(remotePort))
                    return;

                string proto = isUdp ? "UDP" : "TCP";
                string ipStr = remoteIp.ToString();
                string key = proto + "|" + ipStr + "|" + remotePort;
                DateTime now = DateTime.UtcNow;

                lock (_lock)
                {
                    FlowBucket bucket;
                    if (!_flows.TryGetValue(key, out bucket))
                    {
                        bucket = new FlowBucket();
                        bucket.Ip = ipStr;
                        bucket.Port = remotePort;
                        bucket.Protocol = proto;
                        _flows[key] = bucket;
                    }
                    HitRecord hr = new HitRecord();
                    hr.TimeUtc = now;
                    hr.Bytes = size;
                    bucket.Hits.Add(hr);
                    if (bucket.Hits.Count > 2000)
                    {
                        bucket.Hits.RemoveRange(0, bucket.Hits.Count - 1000);
                    }
                }
            }
            catch { }
        }

        private static int ReadBigEndianUInt16(IntPtr ptr, int offset)
        {
            byte hi = Marshal.ReadByte(ptr, offset);
            byte lo = Marshal.ReadByte(ptr, offset + 1);
            return (hi << 8) | lo;
        }

        public List<ObservedEndpoint> GetRecentEndpoints(double windowSeconds)
        {
            List<ObservedEndpoint> list = new List<ObservedEndpoint>();
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-windowSeconds);

            lock (_lock)
            {
                List<string> toRemove = new List<string>();
                foreach (KeyValuePair<string, FlowBucket> kv in _flows)
                {
                    FlowBucket b = kv.Value;
                    int firstValid = 0;
                    while (firstValid < b.Hits.Count && b.Hits[firstValid].TimeUtc < cutoff)
                        firstValid++;
                    if (firstValid > 0)
                        b.Hits.RemoveRange(0, firstValid);

                    if (b.Hits.Count == 0)
                    {
                        toRemove.Add(kv.Key);
                        continue;
                    }

                    long bytes = 0;
                    for (int i = 0; i < b.Hits.Count; i++) bytes += b.Hits[i].Bytes;

                    ObservedEndpoint ep = new ObservedEndpoint();
                    ep.Ip = b.Ip;
                    ep.Port = b.Port;
                    ep.Protocol = b.Protocol;
                    ep.Packets = b.Hits.Count;
                    ep.Bytes = bytes;
                    ep.LastSeenUtc = b.Hits[b.Hits.Count - 1].TimeUtc;
                    list.Add(ep);
                }
                for (int i = 0; i < toRemove.Count; i++) _flows.Remove(toRemove[i]);
            }
            return list;
        }

        public void ClearFlows()
        {
            lock (_lock) { _flows.Clear(); }
        }

        private static void StopExistingSessionByName()
        {
            int propsSize = Marshal.SizeOf(typeof(EVENT_TRACE_PROPERTIES));
            int nameBytes = (SessionName.Length + 1) * 2;
            int totalSize = propsSize + nameBytes;
            IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
            try
            {
                ZeroMemory(propsPtr, totalSize);
                EVENT_TRACE_PROPERTIES props = new EVENT_TRACE_PROPERTIES();
                props.Wnode.BufferSize = (uint)totalSize;
                props.LoggerNameOffset = (uint)propsSize;
                Marshal.StructureToPtr(props, propsPtr, false);
                ControlTraceW(0, SessionName, propsPtr, EVENT_TRACE_CONTROL_STOP);
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }
        }

        private static void ZeroMemory(IntPtr ptr, int size)
        {
            byte[] z = new byte[size];
            Marshal.Copy(z, 0, ptr, size);
        }

        public void Stop()
        {
            _isRunning = false;
            if (_traceHandle != INVALID_TRACEHANDLE)
            {
                try { CloseTrace(_traceHandle); } catch { }
                _traceHandle = INVALID_TRACEHANDLE;
            }
            if (_sessionHandle != 0)
            {
                try { StopExistingSessionByName(); } catch { }
                _sessionHandle = 0;
            }
            if (_workerThread != null)
            {
                try { _workerThread.Join(1000); } catch { }
                _workerThread = null;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }

    public class MatchDetector : IDisposable
    {
        private readonly string _configsDir;
        private readonly KernelNetworkSniffer _sniffer = new KernelNetworkSniffer();
        private readonly object _geoLock = new object();
        private readonly Dictionary<string, ServerGeoInfo> _geoCache = new Dictionary<string, ServerGeoInfo>(StringComparer.OrdinalIgnoreCase);
        private string _trackedProcess = "";

        private struct RegionCoords
        {
            public string Id;
            public string ShortName;
            public double Lat;
            public double Lon;
            public RegionCoords(string id, string sn, double lat, double lon) { Id = id; ShortName = sn; Lat = lat; Lon = lon; }
        }

        private static readonly RegionCoords[] _regionCoords = new RegionCoords[]
        {
            new RegionCoords("us-east-1", "NA-VA", 39.04, -77.49),
            new RegionCoords("us-east-2", "NA-OH", 40.00, -82.99),
            new RegionCoords("us-west-1", "NA-CA", 37.34, -121.89),
            new RegionCoords("us-west-2", "NA-OR", 45.84, -119.70),
            new RegionCoords("eu-central-1", "EU-FRA", 50.11, 8.68),
            new RegionCoords("eu-west-2", "EU-LON", 51.51, -0.13),
            new RegionCoords("sa-east-1", "BR-SP", -23.55, -46.63),
            new RegionCoords("ap-northeast-1", "ASIA-JP", 35.68, 139.65)
        };

        public MatchDetector(string configsDir)
        {
            _configsDir = configsDir;
            IpFilterAndCidrHelper.EnsureSplitCidrsLoaded(configsDir);
            if (!string.IsNullOrEmpty(configsDir))
            {
                try
                {
                    string baseDir = Path.GetDirectoryName(configsDir.TrimEnd('\\', '/'));
                    if (!string.IsNullOrEmpty(baseDir))
                        IpFilterAndCidrHelper.LoadCustomServerIps(baseDir);
                }
                catch { }
            }
        }

        public bool IsEtwActive
        {
            get { return _sniffer.IsRunning; }
        }

        public static HashSet<int> GetPidsForProcess(string processName)
        {
            HashSet<int> pids = new HashSet<int>();
            if (string.IsNullOrEmpty(processName)) return pids;
            string clean = processName.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(0, clean.Length - 4);
            try
            {
                Process[] procs = Process.GetProcessesByName(clean);
                for (int i = 0; i < procs.Length; i++)
                {
                    pids.Add(procs[i].Id);
                    procs[i].Dispose();
                }
            }
            catch { }
            return pids;
        }

        public void UpdateTrackedGame(string processName, bool enableEtw)
        {
            HashSet<int> pids = GetPidsForProcess(processName);
            if (!string.Equals(_trackedProcess, processName ?? "", StringComparison.OrdinalIgnoreCase))
            {
                _trackedProcess = processName ?? "";
                _sniffer.ClearFlows();
            }

            _sniffer.SetTargetPids(pids);

            if (enableEtw && pids.Count > 0 && NetworkEngine.IsAdministrator())
            {
                if (!_sniffer.IsRunning) _sniffer.Start();
            }
            else if (!enableEtw || pids.Count == 0)
            {
                if (_sniffer.IsRunning) _sniffer.Stop();
            }
        }

        public void StopSniffer()
        {
            _trackedProcess = "";
            _sniffer.SetTargetPids(new HashSet<int>());
            _sniffer.Stop();
            _sniffer.ClearFlows();
        }

        public DetectedMatchServer SampleBestEndpoint(string processName)
        {
            DetectedMatchServer result = new DetectedMatchServer();
            HashSet<int> pids = GetPidsForProcess(processName);
            if (pids.Count == 0) return result;

            List<ObservedEndpoint> tcpSnap;
            int udpCount;
            NativeIpTableReader.ReadForPids(pids, out tcpSnap, out udpCount);
            result.ActiveUdpSockets = udpCount;
            result.ActiveTcpSockets = tcpSnap.Count;
            result.UsingEtw = _sniffer.IsRunning;

            Dictionary<string, ObservedEndpoint> merged = new Dictionary<string, ObservedEndpoint>(StringComparer.OrdinalIgnoreCase);

            if (_sniffer.IsRunning)
            {
                List<ObservedEndpoint> etwList = _sniffer.GetRecentEndpoints(6.0);
                for (int i = 0; i < etwList.Count; i++)
                {
                    ObservedEndpoint ep = etwList[i];
                    string key = ep.Protocol + "|" + ep.Ip + "|" + ep.Port;
                    merged[key] = ep;
                }
            }

            for (int i = 0; i < tcpSnap.Count; i++)
            {
                ObservedEndpoint ep = tcpSnap[i];
                string key = ep.Protocol + "|" + ep.Ip + "|" + ep.Port;
                if (!merged.ContainsKey(key))
                {
                    merged[key] = ep;
                }
            }

            ObservedEndpoint best = null;
            foreach (KeyValuePair<string, ObservedEndpoint> kv in merged)
            {
                ObservedEndpoint ep = kv.Value;
                int tier = 0;
                if (ep.Protocol == "UDP" && ep.Port != 443 && ep.Port != 80 && ep.Packets >= 8)
                {
                    tier = 4; // Tier 1: trafego UDP real de partida
                    ep.IsMatchTraffic = true;
                }
                else if (ep.Protocol == "UDP" && ep.Port == 443 && ep.Packets >= 15)
                {
                    tier = 3; // Tier 2: QUIC / relay de partida
                    ep.IsMatchTraffic = true;
                }
                else if (ep.Protocol == "TCP" && ep.Port != 443 && ep.Port != 80)
                {
                    tier = 2; // Tier 3: TCP de servidor dedicado
                    ep.IsMatchTraffic = true;
                }
                else if (ep.Protocol == "TCP" && ep.Port == 443)
                {
                    tier = 1; // Tier 4: Lobby HTTPS
                    ep.IsMatchTraffic = false;
                }
                else
                {
                    continue;
                }

                ep.Score = (tier * 100000.0) + Math.Min(ep.Packets * 10.0, 50000.0) + Math.Min(ep.Bytes / 1024.0, 10000.0);
                if (best == null || ep.Score > best.Score)
                {
                    best = ep;
                }
            }

            if (best != null)
            {
                result.Endpoint = best;
                result.IsMatchTraffic = best.IsMatchTraffic;
                ServerGeoInfo cached = TryGetCachedGeo(best.Ip);
                if (cached != null) result.Geo = cached;
            }

            return result;
        }

        public ServerGeoInfo TryGetCachedGeo(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return null;
            string prefix = IpFilterAndCidrHelper.GetPrefixCacheKey(ip);
            lock (_geoLock)
            {
                ServerGeoInfo info;
                if (_geoCache.TryGetValue(prefix, out info))
                    return info;
            }
            if (IpFilterAndCidrHelper.IsAwsUsEast1Ipv4(ip))
            {
                ServerGeoInfo fast = new ServerGeoInfo();
                fast.Ip = ip;
                fast.CountryCode = "US";
                fast.RegionName = "Virginia";
                fast.City = "Ashburn";
                fast.Org = "AWS EC2 (us-east-1)";
                fast.Lat = 39.04;
                fast.Lon = -77.49;
                fast.MappedRegionId = "us-east-1";
                fast.RegionShortName = "NA-VA";
                fast.Source = "CIDR offline";
                fast.Ok = true;
                return fast;
            }
            return null;
        }

        public Task<ServerGeoInfo> ResolveServerGeoAsync(string ip)
        {
            return Task.Run(delegate
            {
                ServerGeoInfo result = new ServerGeoInfo();
                result.Ip = ip ?? "";
                if (string.IsNullOrEmpty(ip)) return result;

                string prefix = IpFilterAndCidrHelper.GetPrefixCacheKey(ip);
                lock (_geoLock)
                {
                    ServerGeoInfo cached;
                    if (_geoCache.TryGetValue(prefix, out cached))
                        return cached;
                }

                // Nivel 1: 0ms offline para AWS us-east-1
                if (IpFilterAndCidrHelper.IsAwsUsEast1Ipv4(ip))
                {
                    result.CountryCode = "US";
                    result.RegionName = "Virginia";
                    result.City = "Ashburn";
                    result.Org = "AWS EC2 (us-east-1)";
                    result.Lat = 39.04;
                    result.Lon = -77.49;
                    result.MappedRegionId = "us-east-1";
                    result.RegionShortName = "NA-VA";
                    result.Source = "CIDR offline";
                    result.Ok = true;
                    lock (_geoLock) { _geoCache[prefix] = result; }
                    return result;
                }

                // Nivel 2: ip-api.com -> fallback ipwho.is
                result = QueryIpApi(ip);
                if (!result.Ok)
                {
                    result = QueryIpWhoIs(ip);
                }

                if (result.Ok)
                {
                    string mappedId;
                    string shortName;
                    MapToRegion(result, out mappedId, out shortName);
                    result.MappedRegionId = mappedId;
                    result.RegionShortName = shortName;
                    lock (_geoLock) { _geoCache[prefix] = result; }
                }
                return result;
            });
        }

        private static ServerGeoInfo QueryIpApi(string ip)
        {
            ServerGeoInfo info = new ServerGeoInfo();
            info.Ip = ip;
            try
            {
                string url = "http://ip-api.com/json/" + Uri.EscapeDataString(ip) + "?fields=status,country,countryCode,regionName,city,lat,lon,isp,org,as";
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 2500;
                req.ReadWriteTimeout = 2500;
                req.UserAgent = "LAGFREE/1.0";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    Stream stream = resp.GetResponseStream();
                    if (stream == null) return info;
                    using (StreamReader sr = new StreamReader(stream, Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(json);
                        if (d != null && GetStr(d, "status") == "success")
                        {
                            info.CountryCode = GetStr(d, "countryCode");
                            info.RegionName = GetStr(d, "regionName");
                            info.City = GetStr(d, "city");
                            info.Isp = GetStr(d, "isp");
                            info.Org = GetStr(d, "org");
                            info.Lat = GetDbl(d, "lat");
                            info.Lon = GetDbl(d, "lon");
                            info.Source = "ip-api";
                            info.Ok = true;
                        }
                    }
                }
            }
            catch { }
            return info;
        }

        private static ServerGeoInfo QueryIpWhoIs(string ip)
        {
            ServerGeoInfo info = new ServerGeoInfo();
            info.Ip = ip;
            try
            {
                string url = "https://ipwho.is/" + Uri.EscapeDataString(ip);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 2500;
                req.ReadWriteTimeout = 2500;
                req.UserAgent = "LAGFREE/1.0";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    Stream stream = resp.GetResponseStream();
                    if (stream == null) return info;
                    using (StreamReader sr = new StreamReader(stream, Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(json);
                        if (d != null && d.ContainsKey("success") && Convert.ToBoolean(d["success"], CultureInfo.InvariantCulture))
                        {
                            info.CountryCode = GetStr(d, "country_code");
                            info.RegionName = GetStr(d, "region");
                            info.City = GetStr(d, "city");
                            info.Lat = GetDbl(d, "latitude");
                            info.Lon = GetDbl(d, "longitude");
                            if (d.ContainsKey("connection") && d["connection"] is Dictionary<string, object>)
                            {
                                Dictionary<string, object> conn = (Dictionary<string, object>)d["connection"];
                                info.Isp = GetStr(conn, "isp");
                                info.Org = GetStr(conn, "org");
                            }
                            info.Source = "ipwho.is";
                            info.Ok = true;
                        }
                    }
                }
            }
            catch { }
            return info;
        }

        private static void MapToRegion(ServerGeoInfo info, out string regionId, out string shortName)
        {
            string tagSource = (info.Org + " " + info.Isp).ToLowerInvariant();
            if (tagSource.Contains("sa-east-1") || tagSource.Contains("southamerica-east1") || tagSource.Contains("brazilsouth"))
            {
                regionId = "sa-east-1"; shortName = "BR-SP"; return;
            }
            if (tagSource.Contains("us-east-1") || tagSource.Contains("us-east4") || tagSource.Contains("us-east1") || tagSource.Contains("eastus"))
            {
                regionId = "us-east-1"; shortName = "NA-VA"; return;
            }
            if (tagSource.Contains("us-east-2") || tagSource.Contains("us-central1") || tagSource.Contains("centralus") || tagSource.Contains("northcentralus"))
            {
                regionId = "us-east-2"; shortName = "NA-OH"; return;
            }
            if (tagSource.Contains("us-west-1") || tagSource.Contains("us-west2") || tagSource.Contains("us-west4"))
            {
                regionId = "us-west-1"; shortName = "NA-CA"; return;
            }
            if (tagSource.Contains("us-west-2") || tagSource.Contains("us-west1") || tagSource.Contains("westus"))
            {
                regionId = "us-west-2"; shortName = "NA-OR"; return;
            }
            if (tagSource.Contains("eu-west-1") || tagSource.Contains("eu-west-2") || tagSource.Contains("eu-west-3") || tagSource.Contains("europe-west1") || tagSource.Contains("europe-west2"))
            {
                regionId = "eu-west-2"; shortName = "EU-LON"; return;
            }
            if (tagSource.Contains("eu-central-1") || tagSource.Contains("europe-west3") || tagSource.Contains("europe-central") || tagSource.Contains("westeurope") || tagSource.Contains("germanywestcentral"))
            {
                regionId = "eu-central-1"; shortName = "EU-FRA"; return;
            }
            if (tagSource.Contains("ap-northeast") || tagSource.Contains("ap-southeast") || tagSource.Contains("ap-east") || tagSource.Contains("asia-northeast") || tagSource.Contains("asia-east") || tagSource.Contains("japaneast") || tagSource.Contains("eastasia"))
            {
                regionId = "ap-northeast-1"; shortName = "ASIA-JP"; return;
            }

            string cc = (info.CountryCode ?? "").ToUpperInvariant();
            string reg = (info.RegionName ?? "").ToLowerInvariant();

            if (cc == "BR" || cc == "AR" || cc == "CL" || cc == "UY" || cc == "PY" || cc == "CO" || cc == "PE" || cc == "EC")
            {
                regionId = "sa-east-1";
                shortName = "BR-SP";
                return;
            }

            if (cc == "US" || cc == "CA" || cc == "MX")
            {
                if (reg.Contains("d.c.") || reg.Contains("district of columbia") || reg.Contains("virginia")
                    || reg.Contains("new york") || reg.Contains("new jersey") || reg.Contains("georgia")
                    || reg.Contains("florida") || reg.Contains("carolina") || reg.Contains("maryland")
                    || reg.Contains("massachusetts") || reg.Contains("pennsylvania"))
                {
                    regionId = "us-east-1";
                    shortName = "NA-VA";
                    return;
                }
                if (reg.Contains("california") || reg.Contains("nevada") || reg.Contains("arizona"))
                {
                    regionId = "us-west-1";
                    shortName = "NA-CA";
                    return;
                }
                if (info.Lon <= -103.0 || reg.Contains("oregon")
                    || (reg.Contains("washington") && info.Lon < -100.0))
                {
                    regionId = "us-west-2";
                    shortName = "NA-OR";
                    return;
                }
                if (reg.Contains("ohio") || reg.Contains("illinois") || reg.Contains("indiana")
                    || reg.Contains("michigan") || reg.Contains("texas") || reg.Contains("iowa")
                    || (info.Lon < -82.0 && info.Lon > -103.0))
                {
                    regionId = "us-east-2";
                    shortName = "NA-OH";
                    return;
                }
                regionId = "us-east-1";
                shortName = "NA-VA";
                return;
            }

            if (cc == "GB" || cc == "IE" || cc == "FR" || cc == "ES" || cc == "PT")
            {
                regionId = "eu-west-2";
                shortName = "EU-LON";
                return;
            }

            if (cc == "DE" || cc == "NL" || cc == "SE" || cc == "FI" || cc == "IT" || cc == "PL" || cc == "CH" || cc == "AT" || cc == "BE" || cc == "NO" || cc == "DK")
            {
                regionId = "eu-central-1";
                shortName = "EU-FRA";
                return;
            }

            if (cc == "JP" || cc == "KR" || cc == "SG" || cc == "TW" || cc == "HK" || cc == "AU" || cc == "NZ" || cc == "IN")
            {
                regionId = "ap-northeast-1";
                shortName = "ASIA-JP";
                return;
            }

            // Fallback: distancia Haversine ate a regiao monitorada mais proxima
            double bestDist = double.MaxValue;
            regionId = "us-east-1";
            shortName = "NA-VA";
            for (int i = 0; i < _regionCoords.Length; i++)
            {
                double dist = HaversineKm(info.Lat, info.Lon, _regionCoords[i].Lat, _regionCoords[i].Lon);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    regionId = _regionCoords[i].Id;
                    shortName = _regionCoords[i].ShortName;
                }
            }
        }

        private static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371.0;
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                     + Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0)
                     * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            return R * c;
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null) return v.ToString();
            return "";
        }

        private static double GetDbl(Dictionary<string, object> d, string key)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                double res;
                if (double.TryParse(v.ToString().Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out res))
                    return res;
            }
            return 0.0;
        }

        public void Dispose()
        {
            _sniffer.Dispose();
        }
    }
}
