using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace LagFree
{
    public class RouteProfile
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string FileName { get; set; }
        public string Description { get; set; }
        public bool IsSplit { get; set; }
        public string DefaultRegionId { get; set; }

        public RouteProfile()
        {
            Id = "";
            Name = "";
            FileName = "";
            Description = "";
            IsSplit = false;
            DefaultRegionId = "us-east-1";
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public class RegionTarget
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ShortName { get; set; }
        public string ProbeHost { get; set; }
        public int ProbePort { get; set; }

        public RegionTarget()
        {
            Id = "";
            Name = "";
            ShortName = "";
            ProbeHost = "";
            ProbePort = 443;
        }

        public RegionTarget(string id, string name, string shortName, string host, int port)
        {
            Id = id;
            Name = name;
            ShortName = shortName;
            ProbeHost = host;
            ProbePort = port;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public class GameEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ProcessName { get; set; }
        public string ExePath { get; set; }
        public string RouteFile { get; set; }
        public string RegionId { get; set; }
        public bool AutoActivate { get; set; }
        public string SteamAppId { get; set; }

        public GameEntry()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = "";
            ProcessName = "";
            ExePath = "";
            RouteFile = "warp-arc-raiders-NA.conf";
            RegionId = "us-east-1";
            AutoActivate = true;
            SteamAppId = "";
        }
    }

    public class AppConfig
    {
        public List<GameEntry> Games { get; set; }
        public string SelectedGameId { get; set; }
        public bool GlobalAutoMonitor { get; set; }
        public bool AutoMatchRouting { get; set; }
        public bool AutoMatchSplitOnly { get; set; }
        public bool PerAppRoutingOnly { get; set; }
        public bool ShowOverlay { get; set; }
        public bool OverlayClickThrough { get; set; }
        public int OverlayX { get; set; }
        public int OverlayY { get; set; }
        public bool MinimizeToTray { get; set; }

        public AppConfig()
        {
            Games = new List<GameEntry>();
            SelectedGameId = "";
            GlobalAutoMonitor = true;
            AutoMatchRouting = true;
            AutoMatchSplitOnly = false;
            PerAppRoutingOnly = true;
            ShowOverlay = false;
            OverlayClickThrough = false;
            OverlayX = 24;
            OverlayY = 24;
            MinimizeToTray = true;
        }
    }

    public class PingSample
    {
        public DateTime Timestamp { get; set; }
        public double Ms { get; set; }
        public bool Success { get; set; }

        public PingSample(double ms, bool success)
        {
            Timestamp = DateTime.Now;
            Ms = ms;
            Success = success;
        }
    }

    public class TraceInfo
    {
        public string Ip { get; set; }
        public string Colo { get; set; }
        public string Loc { get; set; }
        public bool WarpOn { get; set; }
        public bool Ok { get; set; }

        public TraceInfo()
        {
            Ip = "-";
            Colo = "-";
            Loc = "-";
            WarpOn = false;
            Ok = false;
        }
    }

    public class OffVsOnResult
    {
        public string RegionName { get; set; }
        public string Endpoint { get; set; }
        public double OffAvgMs { get; set; }
        public double OffJitterMs { get; set; }
        public double OnAvgMs { get; set; }
        public double OnJitterMs { get; set; }
        public double DeltaMs { get; set; }
        public bool WarpVerified { get; set; }
        public string Error { get; set; }

        public OffVsOnResult()
        {
            RegionName = "";
            Endpoint = "";
            Error = "";
        }
    }

    public class EndpointRankItem
    {
        public string Endpoint { get; set; }
        public string ServerLabel { get; set; }
        public double AvgMs { get; set; }
        public double JitterMs { get; set; }
        public bool Ok { get; set; }

        public EndpointRankItem()
        {
            Endpoint = "";
            ServerLabel = "";
        }
    }

    public class CustomServerEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string FileName { get; set; }
        public string FilePath { get; set; }
        public string ProxyName { get; set; }
        public string EndpointHost { get; set; }
        public string EndpointPort { get; set; }
        public string AddressV4 { get; set; }
        public string AddressV6 { get; set; }
        public string PrivateKey { get; set; }
        public string PublicKey { get; set; }
        public string PresharedKey { get; set; }
        public int Mtu { get; set; }

        public CustomServerEntry()
        {
            Id = "";
            Name = "";
            FileName = "";
            FilePath = "";
            ProxyName = "";
            EndpointHost = "";
            EndpointPort = "51820";
            AddressV4 = "";
            AddressV6 = "";
            PrivateKey = "";
            PublicKey = "";
            PresharedKey = "";
            Mtu = 1280;
        }
    }

    public class RunningGameNetInfo
    {
        public bool IsRunning { get; set; }
        public int Pid { get; set; }
        public int TcpConnections { get; set; }
        public int UdpEndpoints { get; set; }

        public RunningGameNetInfo()
        {
            IsRunning = false;
            Pid = 0;
            TcpConnections = 0;
            UdpEndpoints = 0;
        }
    }

    public static class Catalog
    {
        public static List<RegionTarget> GetRegions()
        {
            List<RegionTarget> list = new List<RegionTarget>();
            list.Add(new RegionTarget("us-east-1", "NA East — Virgínia", "NA-VA", "ec2.us-east-1.amazonaws.com", 443));
            list.Add(new RegionTarget("us-east-2", "NA East — Ohio", "NA-OH", "ec2.us-east-2.amazonaws.com", 443));
            list.Add(new RegionTarget("us-west-1", "NA West — Califórnia", "NA-CA", "ec2.us-west-1.amazonaws.com", 443));
            list.Add(new RegionTarget("us-west-2", "NA West — Oregon", "NA-OR", "ec2.us-west-2.amazonaws.com", 443));
            list.Add(new RegionTarget("eu-central-1", "Europa — Frankfurt", "EU-FRA", "ec2.eu-central-1.amazonaws.com", 443));
            list.Add(new RegionTarget("eu-west-2", "Europa — Londres", "EU-LON", "ec2.eu-west-2.amazonaws.com", 443));
            list.Add(new RegionTarget("sa-east-1", "Brasil — São Paulo", "BR-SP", "ec2.sa-east-1.amazonaws.com", 443));
            list.Add(new RegionTarget("ap-northeast-1", "Ásia — Tóquio", "ASIA-JP", "ec2.ap-northeast-1.amazonaws.com", 443));
            return list;
        }

        public static RegionTarget FindRegion(string id)
        {
            List<RegionTarget> all = GetRegions();
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return all[i];
            }
            return all[0];
        }

        public static List<RouteProfile> LoadRoutes(string configsDir)
        {
            Dictionary<string, RouteProfile> known = new Dictionary<string, RouteProfile>(StringComparer.OrdinalIgnoreCase);

            known["warp-arc-na-split.conf"] = new RouteProfile
            {
                Id = "arc-split",
                FileName = "warp-arc-na-split.conf",
                Name = "NA Split AWS Virgínia (só IPv4 EC2)",
                Description = "Roteia apenas AWS EC2 us-east-1; Discord/navegador/BR seguem diretos.",
                IsSplit = true,
                DefaultRegionId = "us-east-1"
            };
            known["warp-arc-raiders-NA.conf"] = new RouteProfile
            {
                Id = "arc-full",
                FileName = "warp-arc-raiders-NA.conf",
                Name = "ARC Raiders NA Completo (IPv4+IPv6 — Recomendado)",
                Description = "Cobre AWS, GCP IPv6 e Azure pelo melhor endpoint NA (188.114.96.1:2408).",
                IsSplit = false,
                DefaultRegionId = "us-east-1"
            };
            known["warp-gaming-ipv4-otimizado.conf"] = new RouteProfile
            {
                Id = "eu-geral",
                FileName = "warp-gaming-ipv4-otimizado.conf",
                Name = "Europa / Geral (-80ms EU, IPv4)",
                Description = "Melhor rota para Europa (Frankfurt) e uso internacional geral.",
                IsSplit = false,
                DefaultRegionId = "eu-central-1"
            };
            known["warp-gaming-eua.conf"] = new RouteProfile
            {
                Id = "eua-alt",
                FileName = "warp-gaming-eua.conf",
                Name = "EUA Leste / Virgínia (Alt)",
                Description = "Rota alternativa para servidores na costa leste dos EUA.",
                IsSplit = false,
                DefaultRegionId = "us-east-1"
            };
            known["warp-gaming-dualstack.conf"] = new RouteProfile
            {
                Id = "dualstack",
                FileName = "warp-gaming-dualstack.conf",
                Name = "Dual-Stack (IPv4 + IPv6)",
                Description = "Use se algum jogo exigir conectividade IPv6 no túnel.",
                IsSplit = false,
                DefaultRegionId = "eu-central-1"
            };
            known["warp-gaming-anycast-fallback.conf"] = new RouteProfile
            {
                Id = "anycast",
                FileName = "warp-gaming-anycast-fallback.conf",
                Name = "Fallback Anycast Cloudflare",
                Description = "Usa engage.cloudflareclient.com caso algum IP específico oscile.",
                IsSplit = false,
                DefaultRegionId = "sa-east-1"
            };

            List<RouteProfile> result = new List<RouteProfile>();
            string[] orderedKeys = new string[]
            {
                "warp-arc-raiders-NA.conf",
                "warp-arc-na-split.conf",
                "warp-gaming-ipv4-otimizado.conf",
                "warp-gaming-eua.conf",
                "warp-gaming-dualstack.conf",
                "warp-gaming-anycast-fallback.conf"
            };

            HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(configsDir))
            {
                for (int i = 0; i < orderedKeys.Length; i++)
                {
                    string path = Path.Combine(configsDir, orderedKeys[i]);
                    if (File.Exists(path))
                    {
                        result.Add(known[orderedKeys[i]]);
                        added.Add(orderedKeys[i]);
                    }
                }

                string[] files = Directory.GetFiles(configsDir, "*.conf");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    string fn = Path.GetFileName(files[i]);
                    if (string.Equals(fn, "warp-auto-match.conf", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!added.Contains(fn))
                    {
                        RouteProfile custom = new RouteProfile();
                        custom.Id = Path.GetFileNameWithoutExtension(fn);
                        custom.FileName = fn;
                        custom.Name = Path.GetFileNameWithoutExtension(fn);
                        custom.Description = "Perfil WireGuard personalizado em configs\\";
                        custom.IsSplit = fn.IndexOf("split", StringComparison.OrdinalIgnoreCase) >= 0;
                        custom.DefaultRegionId = "us-east-1";
                        result.Add(custom);
                        added.Add(fn);
                    }
                }
            }

            if (result.Count == 0)
            {
                result.Add(known["warp-arc-na-split.conf"]);
            }

            return result;
        }
    }

    public static class ConfigStore
    {
        public static string GetConfigPath(string baseDir)
        {
            return Path.Combine(baseDir, "lagfree-config.json");
        }

        public static AppConfig Load(string baseDir)
        {
            string path = GetConfigPath(baseDir);
            AppConfig cfg = null;
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    cfg = ser.Deserialize<AppConfig>(json);
                }
                catch
                {
                    cfg = null;
                }
            }

            if (cfg == null)
            {
                cfg = new AppConfig();
                List<GameEntry> detected = NetworkEngine.ScanInstalledGames();
                if (detected.Count > 0)
                {
                    cfg.Games.AddRange(detected);
                    cfg.SelectedGameId = cfg.Games[0].Id;
                }
                Save(baseDir, cfg);
            }
            else if (cfg.Games == null)
            {
                cfg.Games = new List<GameEntry>();
            }
            else
            {
                bool migrated = false;
                for (int i = 0; i < cfg.Games.Count; i++)
                {
                    if (string.Equals(cfg.Games[i].RouteFile, "warp-arc-raiders-NA-split-us-east.conf", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.Games[i].RouteFile = "warp-arc-na-split.conf";
                        migrated = true;
                    }
                }
                if (migrated)
                {
                    Save(baseDir, cfg);
                }
            }

            if (cfg.Games.Count > 0 && string.IsNullOrEmpty(cfg.SelectedGameId))
            {
                cfg.SelectedGameId = cfg.Games[0].Id;
            }

            return cfg;
        }

        public static void Save(string baseDir, AppConfig cfg)
        {
            try
            {
                string path = GetConfigPath(baseDir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(cfg);
                string pretty = FormatJson(json);
                File.WriteAllText(path, pretty, new UTF8Encoding(false));
            }
            catch
            {
                // Nao bloquear interface por erro transitorio de escrita
            }
        }

        private static string FormatJson(string json)
        {
            StringBuilder sb = new StringBuilder();
            bool inQuotes = false;
            int indent = 0;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '\\' && inQuotes && i + 1 < json.Length)
                {
                    sb.Append(ch);
                    sb.Append(json[++i]);
                    continue;
                }
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    sb.Append(ch);
                    continue;
                }
                if (!inQuotes)
                {
                    if (ch == '{' || ch == '[')
                    {
                        sb.Append(ch);
                        sb.AppendLine();
                        indent++;
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (ch == '}' || ch == ']')
                    {
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(new string(' ', indent * 2));
                        sb.Append(ch);
                    }
                    else if (ch == ',')
                    {
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (ch == ':')
                    {
                        sb.Append(": ");
                    }
                    else if (!char.IsWhiteSpace(ch))
                    {
                        sb.Append(ch);
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }
    }
}
