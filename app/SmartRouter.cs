using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LagFree
{
    public class RegionRouteBenchmark
    {
        public string RegionId { get; set; }
        public string RegionName { get; set; }
        public string ShortName { get; set; }
        public double DirectAvgMs { get; set; }
        public double DirectJitterMs { get; set; }
        public string BestEndpoint { get; set; }
        public double BestWarpAvgMs { get; set; }
        public double BestWarpJitterMs { get; set; }
        public double DeltaMs { get; set; }
        public bool UseTunnel { get; set; }
        public string Reason { get; set; }
        public string MeasuredAtUtc { get; set; }

        public RegionRouteBenchmark()
        {
            RegionId = "";
            RegionName = "";
            ShortName = "";
            BestEndpoint = "";
            Reason = "";
            MeasuredAtUtc = "";
        }

        public bool IsFresh(int ttlMinutes)
        {
            if (string.IsNullOrEmpty(MeasuredAtUtc)) return false;
            DateTime dt;
            if (!DateTime.TryParse(MeasuredAtUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out dt))
                return false;
            return (DateTime.UtcNow - dt).TotalMinutes < ttlMinutes;
        }
    }

    public class RouteCacheData
    {
        public List<RegionRouteBenchmark> Entries { get; set; }

        public RouteCacheData()
        {
            Entries = new List<RegionRouteBenchmark>();
        }

        public RegionRouteBenchmark Find(string regionId)
        {
            if (Entries == null) return null;
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].RegionId, regionId, StringComparison.OrdinalIgnoreCase))
                    return Entries[i];
            }
            return null;
        }

        public void Upsert(RegionRouteBenchmark entry)
        {
            if (Entries == null) Entries = new List<RegionRouteBenchmark>();
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].RegionId, entry.RegionId, StringComparison.OrdinalIgnoreCase))
                {
                    Entries[i] = entry;
                    return;
                }
            }
            Entries.Add(entry);
        }
    }

    public static class SmartRouter
    {
        public const int CacheTtlMinutes = 60;
        public const string AutoMatchConfFileName = "warp-auto-match.conf";
        public const string CustomIdPrefix = "CUSTOM:";

        // 21 endpoints Cloudflare WARP validados ao vivo (3 sub-redes + 6 portas UDP)
        public static readonly string[] CandidateEndpoints = new string[]
        {
            "188.114.96.1:2408",
            "188.114.96.2:2408",
            "188.114.96.3:2408",
            "188.114.96.5:2408",
            "188.114.96.1:854",
            "188.114.97.1:2408",
            "188.114.97.2:2408",
            "188.114.97.1:4500",
            "188.114.98.1:2408",
            "188.114.98.2:2408",
            "188.114.98.1:894",
            "188.114.99.1:2408",
            "188.114.99.2:2408",
            "188.114.99.1:500",
            "162.159.192.1:2408",
            "162.159.192.4:2408",
            "162.159.192.1:500",
            "162.159.195.1:2408",
            "162.159.195.2:2408",
            "162.159.195.1:908",
            "162.159.195.1:4500"
        };

        public static string GetCustomServersDir(string baseDir)
        {
            return Path.Combine(baseDir, @"configs\servers");
        }

        public static bool IsCustomServerId(string id)
        {
            return !string.IsNullOrEmpty(id) && id.StartsWith(CustomIdPrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static string SanitizeProxyName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "server";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < raw.Length && sb.Length < 40; i++)
            {
                char c = raw[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-')
                    sb.Append(c);
                else if (c == ' ')
                    sb.Append('-');
            }
            string res = sb.ToString().Trim('-', '.', '_');
            return string.IsNullOrEmpty(res) ? "server" : res;
        }

        public static string FormatServerDisplay(string serverId)
        {
            if (string.IsNullOrEmpty(serverId) || string.Equals(serverId, "DIRECT", StringComparison.OrdinalIgnoreCase))
                return "DIRETO ISP";
            if (IsCustomServerId(serverId))
            {
                string fn = serverId.Substring(CustomIdPrefix.Length);
                string name = Path.GetFileNameWithoutExtension(fn);
                if (string.IsNullOrEmpty(name)) name = fn;
                return name + " (Custom)";
            }
            return serverId;
        }

        public static List<CustomServerEntry> LoadCustomServers(string baseDir)
        {
            List<CustomServerEntry> list = new List<CustomServerEntry>();
            string dir = GetCustomServersDir(baseDir);
            if (!Directory.Exists(dir)) return list;

            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*.conf");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return list;
            }

            HashSet<string> usedProxyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                CustomServerEntry entry = ParseCustomServerConf(files[i]);
                if (entry == null) continue;

                string pName = entry.ProxyName;
                int suffix = 2;
                while (!usedProxyNames.Add(pName))
                {
                    pName = entry.ProxyName + "-" + suffix;
                    suffix++;
                }
                entry.ProxyName = pName;
                list.Add(entry);
            }
            return list;
        }

        public static CustomServerEntry FindCustomServerById(string baseDir, string serverId)
        {
            if (!IsCustomServerId(serverId)) return null;
            string fn = serverId.Substring(CustomIdPrefix.Length);
            List<CustomServerEntry> all = LoadCustomServers(baseDir);
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].FileName, fn, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(all[i].Id, serverId, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i];
                }
            }
            return null;
        }

        public static int GetTotalServerCount(string baseDir, out int warpCount, out int customCount)
        {
            warpCount = CandidateEndpoints.Length;
            customCount = LoadCustomServers(baseDir).Count;
            return warpCount + customCount;
        }

        private static CustomServerEntry ParseCustomServerConf(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return null;
                string[] lines = File.ReadAllLines(filePath);
                string privKey = "";
                string pubKey = "";
                string psk = "";
                string addrV4 = "";
                string addrV6 = "";
                string epHost = "";
                string epPort = "51820";
                int mtu = 1280;

                for (int i = 0; i < lines.Length; i++)
                {
                    string l = lines[i].Trim();
                    if (string.IsNullOrEmpty(l) || l.StartsWith("#") || l.StartsWith(";")) continue;

                    Match m;
                    m = Regex.Match(l, @"^PrivateKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) privKey = m.Groups[1].Value.Trim();

                    m = Regex.Match(l, @"^PublicKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) pubKey = m.Groups[1].Value.Trim();

                    m = Regex.Match(l, @"^PresharedKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) psk = m.Groups[1].Value.Trim();

                    m = Regex.Match(l, @"^MTU\s*=\s*(\d+)$", RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        int parsedMtu;
                        if (int.TryParse(m.Groups[1].Value, out parsedMtu) && parsedMtu >= 576 && parsedMtu <= 1500)
                            mtu = parsedMtu;
                    }

                    m = Regex.Match(l, @"^Address\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        string[] parts = m.Groups[1].Value.Split(',');
                        for (int j = 0; j < parts.Length; j++)
                        {
                            string p = parts[j].Trim();
                            int slash = p.IndexOf('/');
                            string bare = slash > 0 ? p.Substring(0, slash).Trim() : p;
                            if (bare.Contains(":"))
                            {
                                if (string.IsNullOrEmpty(addrV6)) addrV6 = bare;
                            }
                            else if (Regex.IsMatch(bare, @"^\d+\.\d+\.\d+\.\d+$"))
                            {
                                if (string.IsNullOrEmpty(addrV4)) addrV4 = bare;
                            }
                        }
                    }

                    m = Regex.Match(l, @"^Endpoint\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        string ep = m.Groups[1].Value.Trim();
                        int colon = ep.LastIndexOf(':');
                        if (colon > 0)
                        {
                            epHost = ep.Substring(0, colon).Trim();
                            epPort = ep.Substring(colon + 1).Trim();
                        }
                        else
                        {
                            epHost = ep;
                        }
                    }
                }

                if (string.IsNullOrEmpty(privKey) || string.IsNullOrEmpty(pubKey) || string.IsNullOrEmpty(addrV4) || string.IsNullOrEmpty(epHost))
                    return null;
                if (privKey.Length != 44 || pubKey.Length != 44)
                    return null;
                int portNum;
                if (!int.TryParse(epPort, out portNum) || portNum < 1 || portNum > 65535)
                    return null;

                string fn = Path.GetFileName(filePath);
                string stem = Path.GetFileNameWithoutExtension(filePath);

                CustomServerEntry entry = new CustomServerEntry();
                entry.Id = CustomIdPrefix + fn;
                entry.FileName = fn;
                entry.FilePath = filePath;
                entry.Name = stem;
                entry.ProxyName = "CUSTOM-" + SanitizeProxyName(stem);
                entry.EndpointHost = epHost;
                entry.EndpointPort = epPort;
                entry.AddressV4 = addrV4;
                entry.AddressV6 = addrV6;
                entry.PrivateKey = privKey;
                entry.PublicKey = pubKey;
                entry.PresharedKey = psk;
                entry.Mtu = mtu;
                return entry;
            }
            catch
            {
                return null;
            }
        }

        public static string GetCachePath(string baseDir)
        {
            return Path.Combine(baseDir, @"configs\route-cache.json");
        }

        public static RouteCacheData LoadCache(string baseDir)
        {
            string path = GetCachePath(baseDir);
            if (!File.Exists(path)) return new RouteCacheData();
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                RouteCacheData data = ser.Deserialize<RouteCacheData>(json);
                if (data == null) return new RouteCacheData();
                if (data.Entries == null) data.Entries = new List<RegionRouteBenchmark>();
                return data;
            }
            catch
            {
                return new RouteCacheData();
            }
        }

        public static void SaveCache(string baseDir, RouteCacheData cache)
        {
            try
            {
                string path = GetCachePath(baseDir);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(cache);
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch { }
        }

        public static bool IsCacheCompleteAndFresh(string baseDir)
        {
            RouteCacheData cache = LoadCache(baseDir);
            List<RegionTarget> regions = Catalog.GetRegions();
            for (int i = 0; i < regions.Count; i++)
            {
                RegionRouteBenchmark e = cache.Find(regions[i].Id);
                if (e == null || !e.IsFresh(CacheTtlMinutes) || e.DirectAvgMs <= 0)
                    return false;
            }
            return true;
        }

        private static string FindTemplateConf(string baseDir, bool preferDualStack)
        {
            string[] candidates;
            if (preferDualStack)
            {
                candidates = new string[]
                {
                    Path.Combine(baseDir, @"configs\warp-arc-raiders-NA.conf"),
                    Path.Combine(baseDir, @"configs\warp-gaming-dualstack.conf"),
                    Path.Combine(baseDir, @"wgcf\wgcf-profile.conf"),
                    Path.Combine(baseDir, @"configs\warp-gaming-ipv4-otimizado.conf")
                };
            }
            else
            {
                candidates = new string[]
                {
                    Path.Combine(baseDir, @"configs\warp-arc-raiders-NA.conf"),
                    Path.Combine(baseDir, @"configs\warp-gaming-ipv4-otimizado.conf"),
                    Path.Combine(baseDir, @"wgcf\wgcf-profile.conf")
                };
            }
            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i])) return candidates[i];
            }
            return "";
        }

        private static List<int> AllocateDistinctPorts(int count)
        {
            List<TcpListener> listeners = new List<TcpListener>();
            List<int> ports = new List<int>();
            try
            {
                for (int i = 0; i < count; i++)
                {
                    TcpListener l = new TcpListener(IPAddress.Loopback, 0);
                    l.Start();
                    listeners.Add(l);
                    ports.Add(((IPEndPoint)l.LocalEndpoint).Port);
                }
            }
            finally
            {
                for (int i = 0; i < listeners.Count; i++)
                {
                    try { listeners[i].Stop(); } catch { }
                }
            }
            return ports;
        }

        private class ProbeCandidate
        {
            public string Id;
            public string DisplayName;
            public string ProxyName;
            public string Host;
            public string Port;
            public string AddrV4;
            public string AddrV6;
            public string PrivKey;
            public string PubKey;
            public string Psk;
            public int Mtu;
            public int LocalPort;
        }

        private class SingleMeasurement
        {
            public string Id;
            public string DisplayName;
            public double AvgMs;
            public double JitterMs;
            public bool Ok;
        }

        private static List<ProbeCandidate> BuildProbeCandidates(string baseDir)
        {
            List<ProbeCandidate> list = new List<ProbeCandidate>();
            string templateConf = FindTemplateConf(baseDir, false);
            string privKey = "";
            string addrV4 = "";
            string pubKey = "";
            string dummyHost = "";
            string dummyPort = "";
            bool hasWarpTpl = !string.IsNullOrEmpty(templateConf)
                && NetworkEngine.ExtractConfValues(templateConf, out privKey, out addrV4, out pubKey, out dummyHost, out dummyPort);

            if (hasWarpTpl)
            {
                for (int i = 0; i < CandidateEndpoints.Length; i++)
                {
                    string ep = CandidateEndpoints[i];
                    int colon = ep.LastIndexOf(':');
                    ProbeCandidate c = new ProbeCandidate();
                    c.Id = ep;
                    c.DisplayName = ep;
                    c.ProxyName = "WARP-" + ep;
                    c.Host = ep.Substring(0, colon);
                    c.Port = ep.Substring(colon + 1);
                    c.AddrV4 = addrV4;
                    c.AddrV6 = "";
                    c.PrivKey = privKey;
                    c.PubKey = pubKey;
                    c.Psk = "";
                    c.Mtu = 1280;
                    list.Add(c);
                }
            }

            List<CustomServerEntry> custom = LoadCustomServers(baseDir);
            for (int i = 0; i < custom.Count; i++)
            {
                CustomServerEntry cs = custom[i];
                ProbeCandidate c = new ProbeCandidate();
                c.Id = cs.Id;
                c.DisplayName = cs.Name + " (Custom)";
                c.ProxyName = cs.ProxyName;
                c.Host = cs.EndpointHost;
                c.Port = cs.EndpointPort;
                c.AddrV4 = cs.AddressV4;
                c.AddrV6 = cs.AddressV6;
                c.PrivKey = cs.PrivateKey;
                c.PubKey = cs.PublicKey;
                c.Psk = cs.PresharedKey;
                c.Mtu = cs.Mtu;
                list.Add(c);
            }

            return list;
        }

        private static string BuildMultiProbeYaml(List<ProbeCandidate> candidates)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("mode: rule");
            sb.AppendLine("log-level: silent");
            sb.AppendLine("ipv6: false");
            sb.AppendLine("listeners:");
            for (int i = 0; i < candidates.Count; i++)
            {
                ProbeCandidate c = candidates[i];
                sb.AppendLine("  - name: l" + i);
                sb.AppendLine("    type: socks");
                sb.AppendLine("    port: " + c.LocalPort);
                sb.AppendLine("    listen: 127.0.0.1");
                sb.AppendLine("    proxy: \"" + c.ProxyName + "\"");
            }

            sb.AppendLine("proxies:");
            for (int i = 0; i < candidates.Count; i++)
            {
                ProbeCandidate c = candidates[i];
                sb.AppendLine("  - name: \"" + c.ProxyName + "\"");
                sb.AppendLine("    type: wireguard");
                sb.AppendLine("    server: " + c.Host);
                sb.AppendLine("    port: " + c.Port);
                sb.AppendLine("    ip: " + c.AddrV4);
                sb.AppendLine("    private-key: \"" + c.PrivKey + "\"");
                sb.AppendLine("    public-key: \"" + c.PubKey + "\"");
                if (!string.IsNullOrEmpty(c.Psk))
                    sb.AppendLine("    pre-shared-key: \"" + c.Psk + "\"");
                sb.AppendLine("    udp: true");
                sb.AppendLine("    mtu: " + c.Mtu);
                sb.AppendLine("    remote-dns-resolve: true");
                sb.AppendLine("    dns: [1.1.1.1, 1.0.0.1]");
            }

            sb.AppendLine("rules:");
            sb.AppendLine("  - MATCH,DIRECT");
            return sb.ToString();
        }

        public static Task<List<RegionRouteBenchmark>> CalibrateAllRegionsAsync(string baseDir, Action<string> onProgress)
        {
            return CalibrateRegionsInternalAsync(baseDir, Catalog.GetRegions(), 2, onProgress);
        }

        public static Task<RegionRouteBenchmark> CalibrateSingleRegionAsync(string baseDir, RegionTarget region, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                List<RegionTarget> one = new List<RegionTarget>();
                one.Add(region);
                List<RegionRouteBenchmark> res = CalibrateRegionsInternalAsync(baseDir, one, 3, onProgress).GetAwaiter().GetResult();
                return res.Count > 0 ? res[0] : null;
            });
        }

        public static Task<List<EndpointRankItem>> BenchmarkAllServersForRegionAsync(string baseDir, RegionTarget region, int samples, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                List<EndpointRankItem> ranking = new List<EndpointRankItem>();
                string configsDir = Path.Combine(baseDir, "configs");
                string mihomoExe = Path.Combine(baseDir, @"Netch\bin\mihomo.exe");
                if (!File.Exists(mihomoExe)) return ranking;

                List<ProbeCandidate> candidates = BuildProbeCandidates(baseDir);
                if (candidates.Count == 0) return ranking;

                List<int> ports = AllocateDistinctPorts(candidates.Count);
                for (int i = 0; i < candidates.Count; i++)
                    candidates[i].LocalPort = ports[i];

                string yamlPath = Path.Combine(configsDir, "_smart_rank_probe.yaml");
                Process proc = null;
                try
                {
                    if (onProgress != null)
                        onProgress("Testando " + candidates.Count + " servidores em paralelo para " + region.ShortName + "...");

                    string yaml = BuildMultiProbeYaml(candidates);
                    File.WriteAllText(yamlPath, yaml, new UTF8Encoding(false));

                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = mihomoExe;
                    psi.Arguments = "-f \"" + yamlPath + "\"";
                    psi.UseShellExecute = false;
                    psi.RedirectStandardError = true;
                    psi.CreateNoWindow = true;
                    psi.WindowStyle = ProcessWindowStyle.Hidden;

                    proc = Process.Start(psi);
                    if (proc == null) return ranking;
                    proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev) { };
                    proc.BeginErrorReadLine();

                    Thread.Sleep(1500);
                    if (proc.HasExited) return ranking;

                    string probeUrl = "https://dynamodb." + region.Id + ".amazonaws.com/";
                    List<Task<SingleMeasurement>> tasks = new List<Task<SingleMeasurement>>();

                    for (int i = 0; i < candidates.Count; i++)
                    {
                        ProbeCandidate c = candidates[i];
                        tasks.Add(Task.Run(delegate
                        {
                            double jit;
                            double avg = NetworkEngine.MeasureKeepAliveCurlRtt(probeUrl, "socks5h://127.0.0.1:" + c.LocalPort, samples, out jit);
                            SingleMeasurement m = new SingleMeasurement();
                            m.Id = c.Id;
                            m.DisplayName = c.DisplayName;
                            m.AvgMs = avg;
                            m.JitterMs = jit;
                            m.Ok = avg > 0;
                            return m;
                        }));
                    }

                    Task.WaitAll(tasks.ToArray());

                    for (int i = 0; i < tasks.Count; i++)
                    {
                        SingleMeasurement m = tasks[i].Result;
                        EndpointRankItem item = new EndpointRankItem();
                        item.Endpoint = m.Id;
                        item.ServerLabel = m.DisplayName;
                        item.AvgMs = m.Ok ? m.AvgMs : 9999.0;
                        item.JitterMs = m.Ok ? m.JitterMs : 9999.0;
                        item.Ok = m.Ok;
                        ranking.Add(item);
                    }

                    ranking.Sort(delegate(EndpointRankItem a, EndpointRankItem b)
                    {
                        int cmp = a.AvgMs.CompareTo(b.AvgMs);
                        if (cmp != 0) return cmp;
                        return a.JitterMs.CompareTo(b.JitterMs);
                    });
                }
                catch { }
                finally
                {
                    if (proc != null)
                    {
                        try { if (!proc.HasExited) proc.Kill(); } catch { }
                        try { proc.Dispose(); } catch { }
                    }
                    try { if (File.Exists(yamlPath)) File.Delete(yamlPath); } catch { }
                }

                return ranking;
            });
        }

        private static Task<List<RegionRouteBenchmark>> CalibrateRegionsInternalAsync(string baseDir, List<RegionTarget> regions, int samples, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                List<RegionRouteBenchmark> results = new List<RegionRouteBenchmark>();
                string configsDir = Path.Combine(baseDir, "configs");
                string mihomoExe = Path.Combine(baseDir, @"Netch\bin\mihomo.exe");
                if (!File.Exists(mihomoExe)) return results;

                List<ProbeCandidate> candidates = BuildProbeCandidates(baseDir);
                if (candidates.Count == 0) return results;

                List<int> ports = AllocateDistinctPorts(candidates.Count);
                for (int i = 0; i < candidates.Count; i++)
                    candidates[i].LocalPort = ports[i];

                string yamlPath = Path.Combine(configsDir, "_smart_multi_probe.yaml");
                Process proc = null;

                try
                {
                    if (onProgress != null)
                        onProgress("Subindo motor único com " + candidates.Count + " servidores WireGuard...");

                    string yaml = BuildMultiProbeYaml(candidates);
                    File.WriteAllText(yamlPath, yaml, new UTF8Encoding(false));

                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = mihomoExe;
                    psi.Arguments = "-f \"" + yamlPath + "\"";
                    psi.UseShellExecute = false;
                    psi.RedirectStandardError = true;
                    psi.CreateNoWindow = true;
                    psi.WindowStyle = ProcessWindowStyle.Hidden;

                    proc = Process.Start(psi);
                    if (proc == null) return results;
                    proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev) { };
                    proc.BeginErrorReadLine();

                    Thread.Sleep(1500);
                    if (proc.HasExited) return results;

                    RouteCacheData cache = LoadCache(baseDir);

                    for (int rIdx = 0; rIdx < regions.Count; rIdx++)
                    {
                        RegionTarget rg = regions[rIdx];
                        if (onProgress != null)
                            onProgress(string.Format("Calibrando {0} ({1}/{2}) contra {3} servidores...", rg.ShortName, rIdx + 1, regions.Count, candidates.Count));

                        string probeUrl = "https://dynamodb." + rg.Id + ".amazonaws.com/";
                        List<Task<SingleMeasurement>> tasks = new List<Task<SingleMeasurement>>();

                        // Medicao DIRETO (ISP)
                        tasks.Add(Task.Run(delegate
                        {
                            double jit;
                            double avg = NetworkEngine.MeasureKeepAliveCurlRtt(probeUrl, null, samples, out jit);
                            SingleMeasurement m = new SingleMeasurement();
                            m.Id = "DIRECT";
                            m.DisplayName = "DIRECT";
                            m.AvgMs = avg;
                            m.JitterMs = jit;
                            m.Ok = avg > 0;
                            return m;
                        }));

                        // Medicoes WARP + Custom em paralelo
                        for (int i = 0; i < candidates.Count; i++)
                        {
                            ProbeCandidate c = candidates[i];
                            tasks.Add(Task.Run(delegate
                            {
                                double jit;
                                double avg = NetworkEngine.MeasureKeepAliveCurlRtt(probeUrl, "socks5h://127.0.0.1:" + c.LocalPort, samples, out jit);
                                SingleMeasurement m = new SingleMeasurement();
                                m.Id = c.Id;
                                m.DisplayName = c.DisplayName;
                                m.AvgMs = avg;
                                m.JitterMs = jit;
                                m.Ok = avg > 0;
                                return m;
                            }));
                        }

                        Task.WaitAll(tasks.ToArray());

                        SingleMeasurement direct = null;
                        SingleMeasurement bestWarp = null;
                        for (int i = 0; i < tasks.Count; i++)
                        {
                            SingleMeasurement m = tasks[i].Result;
                            if (m.Id == "DIRECT")
                            {
                                direct = m;
                            }
                            else if (m.Ok)
                            {
                                if (bestWarp == null || m.AvgMs < bestWarp.AvgMs || (Math.Abs(m.AvgMs - bestWarp.AvgMs) < 0.1 && m.JitterMs < bestWarp.JitterMs))
                                {
                                    bestWarp = m;
                                }
                            }
                        }

                        RegionRouteBenchmark bench = new RegionRouteBenchmark();
                        bench.RegionId = rg.Id;
                        bench.RegionName = rg.Name;
                        bench.ShortName = rg.ShortName;
                        bench.MeasuredAtUtc = DateTime.UtcNow.ToString("o");

                        if (direct != null && direct.Ok)
                        {
                            bench.DirectAvgMs = direct.AvgMs;
                            bench.DirectJitterMs = direct.JitterMs;
                        }
                        if (bestWarp != null && bestWarp.Ok)
                        {
                            bench.BestEndpoint = bestWarp.Id;
                            bench.BestWarpAvgMs = bestWarp.AvgMs;
                            bench.BestWarpJitterMs = bestWarp.JitterMs;
                        }

                        string srvTag = IsCustomServerId(bench.BestEndpoint) ? "Custom" : "WARP";
                        if (bench.DirectAvgMs > 0 && bench.BestWarpAvgMs > 0)
                        {
                            bench.DeltaMs = Math.Round(bench.BestWarpAvgMs - bench.DirectAvgMs, 1);
                            double jitGain = bench.DirectJitterMs - bench.BestWarpJitterMs;
                            if (bench.DeltaMs <= -2.0)
                            {
                                bench.UseTunnel = true;
                                bench.Reason = string.Format("{0} {1:0.0} ms mais rápido", srvTag, bench.DeltaMs);
                            }
                            else if (bench.DeltaMs <= 1.5 && jitGain >= 3.0)
                            {
                                bench.UseTunnel = true;
                                bench.Reason = string.Format("Jitter -{0:0.0} ms melhor via {1}", jitGain, srvTag);
                            }
                            else
                            {
                                bench.UseTunnel = false;
                                bench.Reason = "Rota direta ISP é mais rápida/estável";
                            }
                        }
                        else if (bench.BestWarpAvgMs > 0)
                        {
                            bench.UseTunnel = true;
                            bench.Reason = "Fallback " + srvTag + " (direto indisponível)";
                        }
                        else
                        {
                            bench.UseTunnel = false;
                            bench.Reason = "Sem resposta dos servidores";
                        }

                        results.Add(bench);
                        cache.Upsert(bench);
                    }

                    SaveCache(baseDir, cache);
                }
                finally
                {
                    if (proc != null)
                    {
                        try { if (!proc.HasExited) proc.Kill(); } catch { }
                        try { proc.Dispose(); } catch { }
                    }
                    try { if (File.Exists(yamlPath)) File.Delete(yamlPath); } catch { }
                }

                return results;
            });
        }

        public static Task<RegionRouteBenchmark> DecideBestConnectionAsync(string baseDir, string regionId, bool tunnelCurrentlyOn, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                RegionTarget rg = Catalog.FindRegion(regionId);
                RouteCacheData cache = LoadCache(baseDir);
                RegionRouteBenchmark cached = cache.Find(rg.Id);

                if (cached != null && cached.IsFresh(CacheTtlMinutes) && (cached.DirectAvgMs > 0 || cached.BestWarpAvgMs > 0))
                {
                    return cached;
                }

                if (!tunnelCurrentlyOn)
                {
                    RegionRouteBenchmark live = CalibrateSingleRegionAsync(baseDir, rg, onProgress).GetAwaiter().GetResult();
                    if (live != null && (live.DirectAvgMs > 0 || live.BestWarpAvgMs > 0))
                        return live;
                }

                // Se tunel ja estiver ativo ou calibracao falhar, usar cache expirado antes do fallback estatico
                if (cached != null && (cached.DirectAvgMs > 0 || cached.BestWarpAvgMs > 0))
                    return cached;

                return BuildStaticFallback(rg);
            });
        }

        private static RegionRouteBenchmark BuildStaticFallback(RegionTarget rg)
        {
            RegionRouteBenchmark fb = new RegionRouteBenchmark();
            fb.RegionId = rg.Id;
            fb.RegionName = rg.Name;
            fb.ShortName = rg.ShortName;
            fb.MeasuredAtUtc = DateTime.UtcNow.ToString("o");

            if (string.Equals(rg.Id, "sa-east-1", StringComparison.OrdinalIgnoreCase))
            {
                fb.UseTunnel = false;
                fb.BestEndpoint = "";
                fb.Reason = "Fallback padrão: SP direto pelo ISP";
            }
            else if (string.Equals(rg.Id, "eu-central-1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rg.Id, "eu-west-2", StringComparison.OrdinalIgnoreCase))
            {
                fb.UseTunnel = true;
                fb.BestEndpoint = "162.159.195.1:908";
                fb.Reason = "Fallback padrão Europa (162.159.195.1:908)";
            }
            else if (string.Equals(rg.Id, "us-west-1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rg.Id, "us-west-2", StringComparison.OrdinalIgnoreCase))
            {
                fb.UseTunnel = true;
                fb.BestEndpoint = "188.114.99.2:2408";
                fb.Reason = "Fallback padrão NA West (188.114.99.2:2408)";
            }
            else if (string.Equals(rg.Id, "us-east-2", StringComparison.OrdinalIgnoreCase))
            {
                fb.UseTunnel = true;
                fb.BestEndpoint = "188.114.97.1:2408";
                fb.Reason = "Fallback padrão Ohio (188.114.97.1:2408)";
            }
            else if (string.Equals(rg.Id, "ap-northeast-1", StringComparison.OrdinalIgnoreCase))
            {
                fb.UseTunnel = true;
                fb.BestEndpoint = "188.114.99.1:2408";
                fb.Reason = "Fallback padrão Ásia (188.114.99.1:2408)";
            }
            else
            {
                fb.UseTunnel = true;
                fb.BestEndpoint = "188.114.99.1:2408";
                fb.Reason = "Fallback padrão NA (188.114.99.1:2408)";
            }
            return fb;
        }

        public static string WriteAutoMatchConf(string baseDir, string endpoint)
        {
            return WriteAutoMatchConf(baseDir, endpoint, null, null, false);
        }

        public static string WriteAutoMatchConf(string baseDir, string endpoint, string matchIp, string regionId, bool splitOnly)
        {
            string privKey = "";
            string address = "";
            string dns = "";
            string pubKey = "";
            string psk = "";
            int mtu = 1280;
            string finalEndpoint = endpoint;

            if (IsCustomServerId(endpoint))
            {
                CustomServerEntry cs = FindCustomServerById(baseDir, endpoint);
                if (cs == null)
                    throw new InvalidOperationException("Servidor customizado não encontrado: " + endpoint);
                privKey = cs.PrivateKey;
                pubKey = cs.PublicKey;
                psk = cs.PresharedKey;
                mtu = cs.Mtu;
                address = string.IsNullOrEmpty(cs.AddressV6) ? (cs.AddressV4 + "/32") : (cs.AddressV4 + "/32, " + cs.AddressV6 + "/128");
                finalEndpoint = cs.EndpointHost + ":" + cs.EndpointPort;
            }
            else
            {
                string template = FindTemplateConf(baseDir, true);
                if (string.IsNullOrEmpty(template))
                    throw new InvalidOperationException("Nenhum arquivo base WireGuard encontrado para gerar warp-auto-match.conf.");

                string[] lines = File.ReadAllLines(template);
                for (int i = 0; i < lines.Length; i++)
                {
                    string l = lines[i].Trim();
                    Match m;
                    m = Regex.Match(l, @"^PrivateKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) privKey = m.Groups[1].Value.Trim();
                    m = Regex.Match(l, @"^Address\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) address = m.Groups[1].Value.Trim();
                    m = Regex.Match(l, @"^DNS\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) dns = m.Groups[1].Value.Trim();
                    m = Regex.Match(l, @"^PublicKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) pubKey = m.Groups[1].Value.Trim();
                    m = Regex.Match(l, @"^PresharedKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) psk = m.Groups[1].Value.Trim();
                }

                if (string.IsNullOrEmpty(privKey) || string.IsNullOrEmpty(address) || string.IsNullOrEmpty(pubKey))
                    throw new InvalidOperationException("Arquivo base WireGuard incompleto: " + template);
            }

            string finalAddress = address;
            string finalDns = dns;
            string allowedIps;
            bool includeDns = true;

            IPAddress parsedMatch = null;
            bool hasValidMatchIp = !string.IsNullOrEmpty(matchIp)
                && IPAddress.TryParse(matchIp, out parsedMatch)
                && !IpFilterAndCidrHelper.IsIgnorableRemoteIp(parsedMatch);

            if (splitOnly && hasValidMatchIp)
            {
                if (parsedMatch.IsIPv4MappedToIPv6) parsedMatch = parsedMatch.MapToIPv4();
                includeDns = false; // Split dinamico nao sobrescreve DNS local (Discord/navegador seguem diretos)

                if (parsedMatch.AddressFamily == AddressFamily.InterNetwork)
                {
                    string[] addrParts = address.Split(',');
                    for (int i = 0; i < addrParts.Length; i++)
                    {
                        string ap = addrParts[i].Trim();
                        if (Regex.IsMatch(ap, @"^\d+\.\d+\.\d+\.\d+"))
                        {
                            finalAddress = ap;
                            break;
                        }
                    }

                    byte[] b = parsedMatch.GetAddressBytes();
                    string slash16 = string.Format("{0}.{1}.0.0/16", b[0], b[1]);

                    string splitRef = Path.Combine(baseDir, @"configs\warp-arc-na-split.conf");
                    if (string.Equals(regionId, "us-east-1", StringComparison.OrdinalIgnoreCase) && File.Exists(splitRef))
                    {
                        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        List<string> cidrs = new List<string>();
                        IpFilterAndCidrHelper.EnsureSplitCidrsLoaded(Path.Combine(baseDir, "configs"));
                        if (!IpFilterAndCidrHelper.IsAwsUsEast1Ipv4(parsedMatch.ToString()))
                        {
                            seen.Add(slash16);
                            cidrs.Add(slash16);
                        }
                        string[] sLines = File.ReadAllLines(splitRef);
                        for (int i = 0; i < sLines.Length; i++)
                        {
                            Match sm = Regex.Match(sLines[i].Trim(), @"^AllowedIPs\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                            if (!sm.Success) continue;
                            string[] sParts = sm.Groups[1].Value.Split(',');
                            for (int j = 0; j < sParts.Length; j++)
                            {
                                string c = sParts[j].Trim();
                                if (!string.IsNullOrEmpty(c) && seen.Add(c))
                                    cidrs.Add(c);
                            }
                        }
                        allowedIps = string.Join(", ", cidrs.ToArray());
                    }
                    else
                    {
                        allowedIps = slash16;
                    }
                }
                else
                {
                    byte[] b = parsedMatch.GetAddressBytes();
                    allowedIps = string.Format("{0:x2}{1:x2}:{2:x2}{3:x2}:{4:x2}{5:x2}::/48", b[0], b[1], b[2], b[3], b[4], b[5]);
                }
            }
            else
            {
                bool hasV6 = finalAddress.Contains(":");
                if (string.IsNullOrEmpty(finalDns))
                    finalDns = hasV6 ? "1.1.1.1, 1.0.0.1, 2606:4700:4700::1111, 2606:4700:4700::1001" : "1.1.1.1, 1.0.0.1";
                allowedIps = hasV6 ? "0.0.0.0/0, ::/0" : "0.0.0.0/0";
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[Interface]");
            sb.AppendLine("PrivateKey = " + privKey);
            sb.AppendLine("Address = " + finalAddress);
            if (includeDns && !string.IsNullOrEmpty(finalDns))
                sb.AppendLine("DNS = " + finalDns);
            sb.AppendLine("MTU = " + mtu);
            sb.AppendLine();
            sb.AppendLine("[Peer]");
            sb.AppendLine("PublicKey = " + pubKey);
            if (!string.IsNullOrEmpty(psk))
                sb.AppendLine("PresharedKey = " + psk);
            sb.AppendLine("AllowedIPs = " + allowedIps);
            sb.AppendLine("Endpoint = " + finalEndpoint);
            sb.AppendLine("PersistentKeepalive = 25");

            string outPath = Path.Combine(baseDir, @"configs\" + AutoMatchConfFileName);
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));

            string err;
            if (!NetworkEngine.ValidateConfForWireGuard(outPath, out err))
                throw new InvalidOperationException("Falha ao validar warp-auto-match.conf: " + err);

            return outPath;
        }
    }
}
