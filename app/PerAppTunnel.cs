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
    public class PerAppState
    {
        public int Pid { get; set; }
        public int ApiPort { get; set; }
        public int ProbePort { get; set; }
        public string GameName { get; set; }
        public string GameProcess { get; set; }
        public List<string> ProcessRules { get; set; }
        public string ActiveEndpoint { get; set; }
        public bool TunEnabled { get; set; }
        public string StartedAtUtc { get; set; }

        public PerAppState()
        {
            GameName = "";
            GameProcess = "";
            ProcessRules = new List<string>();
            ActiveEndpoint = "";
            StartedAtUtc = "";
        }
    }

    public class PerAppConnectionSummary
    {
        public int GameWarpCount { get; set; }
        public int WindowsDirectCount { get; set; }
        public string SelectedProxy { get; set; }
        public bool Ok { get; set; }

        public PerAppConnectionSummary()
        {
            SelectedProxy = "";
            Ok = false;
        }
    }

    public static class PerAppTunnel
    {
        private const string SelectorGroupName = "LAGFREE-GAME";
        private static readonly object _sync = new object();

        private static Process _proc = null;
        private static int _apiPort = 0;
        private static int _probePort = 0;
        private static string _activeBaseDir = "";
        private static string _activeGameName = "";
        private static string _activeGameProcess = "";
        private static string _activeGameId = "";
        private static string _activeEndpoint = "";
        private static bool _tunEnabled = false;
        private static List<string> _activeRules = new List<string>();

        public static bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    if (_proc == null) return false;
                    try
                    {
                        if (_proc.HasExited) return false;
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }
            }
        }

        public static int ApiPort { get { lock (_sync) { return _apiPort; } } }
        public static int ProbePort { get { lock (_sync) { return _probePort; } } }
        public static string ActiveGameName { get { lock (_sync) { return _activeGameName; } } }
        public static string ActiveGameProcess { get { lock (_sync) { return _activeGameProcess; } } }
        public static string ActiveGameId { get { lock (_sync) { return _activeGameId; } } }
        public static string ActiveEndpoint { get { lock (_sync) { return _activeEndpoint; } } }
        public static bool ActiveTunEnabled { get { lock (_sync) { return _tunEnabled; } } }

        public static bool IsAvailable(string baseDir)
        {
            string mihomo = Path.Combine(baseDir, @"Netch\bin\mihomo.exe");
            string wintun = Path.Combine(baseDir, @"Netch\bin\wintun.dll");
            return File.Exists(mihomo) && File.Exists(wintun);
        }

        private static string GetStatePath(string baseDir)
        {
            return Path.Combine(baseDir, @"configs\_perapp_state.json");
        }

        private static string GetYamlPath(string baseDir)
        {
            return Path.Combine(baseDir, @"configs\_perapp_active.yaml");
        }

        public static List<string> BuildGameProcessRules(GameEntry game)
        {
            List<string> rules = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (game == null) return rules;

            string proc = (game.ProcessName ?? "").Trim();
            if (!string.IsNullOrEmpty(proc))
            {
                string withExe = proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? proc : (proc + ".exe");
                if (seen.Add(withExe)) rules.Add(withExe);

                string stem = proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? proc.Substring(0, proc.Length - 4) : proc;
                if (!stem.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase)
                    && !stem.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase))
                {
                    string ueShip = stem + "-Win64-Shipping.exe";
                    // Incluir variante Unreal apenas se nome tiver mais de 3 caracteres e nao for jogo conhecido de exe unico simples
                    if (stem.Length > 3 && !string.Equals(stem, "cs2", StringComparison.OrdinalIgnoreCase))
                    {
                        if (seen.Add(ueShip)) rules.Add(ueShip);
                    }
                }
            }

            if (!string.IsNullOrEmpty(game.ExePath))
            {
                try
                {
                    string fn = Path.GetFileName(game.ExePath.Trim());
                    if (!string.IsNullOrEmpty(fn) && fn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && seen.Add(fn))
                    {
                        rules.Add(fn);
                    }
                }
                catch { }
            }

            return rules;
        }

        private static string FindTemplateConf(string baseDir)
        {
            string[] candidates = new string[]
            {
                Path.Combine(baseDir, @"configs\warp-arc-raiders-NA.conf"),
                Path.Combine(baseDir, @"configs\warp-gaming-dualstack.conf"),
                Path.Combine(baseDir, @"wgcf\wgcf-profile.conf"),
                Path.Combine(baseDir, @"configs\warp-gaming-ipv4-otimizado.conf")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i])) return candidates[i];
            }
            return "";
        }

        private static bool ExtractKeysAndAddresses(string confPath, out string privKey, out string pubKey, out string addrV4, out string addrV6)
        {
            privKey = "";
            pubKey = "";
            addrV4 = "";
            addrV6 = "";
            if (!File.Exists(confPath)) return false;

            string[] lines = File.ReadAllLines(confPath);
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i].Trim();
                Match m;
                m = Regex.Match(l, @"^PrivateKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                if (m.Success) privKey = m.Groups[1].Value.Trim();
                m = Regex.Match(l, @"^PublicKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                if (m.Success) pubKey = m.Groups[1].Value.Trim();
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
            }
            return !string.IsNullOrEmpty(privKey) && !string.IsNullOrEmpty(pubKey) && !string.IsNullOrEmpty(addrV4);
        }

        private static List<int> AllocateTwoDistinctPorts()
        {
            TcpListener l1 = null;
            TcpListener l2 = null;
            List<int> ports = new List<int>();
            try
            {
                l1 = new TcpListener(IPAddress.Loopback, 0);
                l1.Start();
                l2 = new TcpListener(IPAddress.Loopback, 0);
                l2.Start();
                ports.Add(((IPEndPoint)l1.LocalEndpoint).Port);
                ports.Add(((IPEndPoint)l2.LocalEndpoint).Port);
            }
            finally
            {
                if (l1 != null) { try { l1.Stop(); } catch { } }
                if (l2 != null) { try { l2.Stop(); } catch { } }
            }
            return ports;
        }

        public static string BuildPerAppYaml(string baseDir, List<string> processNames, string initialEndpoint, int apiPort, int probePort, bool enableTun)
        {
            string tpl = FindTemplateConf(baseDir);
            if (string.IsNullOrEmpty(tpl))
                throw new InvalidOperationException("Nenhum arquivo base WireGuard encontrado em configs\\.");

            string privKey, pubKey, addrV4, addrV6;
            if (!ExtractKeysAndAddresses(tpl, out privKey, out pubKey, out addrV4, out addrV6))
                throw new InvalidOperationException("Não foi possível extrair chaves WireGuard de: " + tpl);

            // Montar lista unica de endpoints WARP e servidores customizados
            List<string> endpoints = new List<string>();
            HashSet<string> epSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<CustomServerEntry> customServers = SmartRouter.LoadCustomServers(baseDir);

            bool startDirect = string.IsNullOrEmpty(initialEndpoint) || string.Equals(initialEndpoint, "DIRECT", StringComparison.OrdinalIgnoreCase);
            bool startCustom = !startDirect && SmartRouter.IsCustomServerId(initialEndpoint);

            if (!startDirect && !startCustom && initialEndpoint.Contains(":") && epSeen.Add(initialEndpoint.Trim()))
            {
                endpoints.Add(initialEndpoint.Trim());
            }

            for (int i = 0; i < SmartRouter.CandidateEndpoints.Length; i++)
            {
                string c = SmartRouter.CandidateEndpoints[i];
                if (epSeen.Add(c)) endpoints.Add(c);
            }

            string initialProxyName = "DIRECT";
            if (!startDirect)
            {
                if (startCustom)
                {
                    CustomServerEntry matchedCs = null;
                    for (int i = 0; i < customServers.Count; i++)
                    {
                        if (string.Equals(customServers[i].Id, initialEndpoint, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedCs = customServers[i];
                            break;
                        }
                    }
                    initialProxyName = matchedCs != null ? matchedCs.ProxyName : "DIRECT";
                }
                else
                {
                    initialProxyName = "WARP-" + initialEndpoint.Trim();
                }
            }

            bool hasV6 = !string.IsNullOrEmpty(addrV6);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("find-process-mode: always");
            sb.AppendLine("mode: rule");
            sb.AppendLine("log-level: warning");
            sb.AppendLine("ipv6: " + (hasV6 ? "true" : "false"));
            sb.AppendLine("external-controller: 127.0.0.1:" + apiPort);

            sb.AppendLine("listeners:");
            sb.AppendLine("  - name: game-probe");
            sb.AppendLine("    type: socks");
            sb.AppendLine("    port: " + probePort);
            sb.AppendLine("    listen: 127.0.0.1");
            sb.AppendLine("    proxy: " + SelectorGroupName);

            if (enableTun)
            {
                sb.AppendLine("tun:");
                sb.AppendLine("  enable: true");
                sb.AppendLine("  device: LAGFREE-TUN");
                sb.AppendLine("  stack: system");
                sb.AppendLine("  auto-route: true");
                sb.AppendLine("  auto-detect-interface: true");
                sb.AppendLine("  strict-route: false");
                sb.AppendLine("  mtu: 1280");
                sb.AppendLine("  route-exclude-address:");
                sb.AppendLine("    - 10.0.0.0/8");
                sb.AppendLine("    - 172.16.0.0/12");
                sb.AppendLine("    - 192.168.0.0/16");
                sb.AppendLine("    - 169.254.0.0/16");
                sb.AppendLine("    - 127.0.0.0/8");
                sb.AppendLine("    - fc00::/7");
                sb.AppendLine("    - fe80::/10");
            }

            sb.AppendLine("proxies:");
            List<string> allGroupProxies = new List<string>();
            for (int i = 0; i < endpoints.Count; i++)
            {
                string ep = endpoints[i];
                int colon = ep.LastIndexOf(':');
                string host = ep.Substring(0, colon).Trim();
                string port = ep.Substring(colon + 1).Trim();
                string name = "WARP-" + ep;
                allGroupProxies.Add(name);

                sb.AppendLine("  - name: \"" + name + "\"");
                sb.AppendLine("    type: wireguard");
                sb.AppendLine("    server: " + host);
                sb.AppendLine("    port: " + port);
                sb.AppendLine("    ip: " + addrV4);
                if (hasV6)
                    sb.AppendLine("    ipv6: " + addrV6);
                sb.AppendLine("    private-key: \"" + privKey + "\"");
                sb.AppendLine("    public-key: \"" + pubKey + "\"");
                sb.AppendLine("    udp: true");
                sb.AppendLine("    mtu: 1280");
                sb.AppendLine("    remote-dns-resolve: true");
                sb.AppendLine("    dns: [1.1.1.1, 1.0.0.1]");
            }

            for (int i = 0; i < customServers.Count; i++)
            {
                CustomServerEntry cs = customServers[i];
                allGroupProxies.Add(cs.ProxyName);

                sb.AppendLine("  - name: \"" + cs.ProxyName + "\"");
                sb.AppendLine("    type: wireguard");
                sb.AppendLine("    server: " + cs.EndpointHost);
                sb.AppendLine("    port: " + cs.EndpointPort);
                sb.AppendLine("    ip: " + cs.AddressV4);
                if (hasV6 && !string.IsNullOrEmpty(cs.AddressV6))
                    sb.AppendLine("    ipv6: " + cs.AddressV6);
                sb.AppendLine("    private-key: \"" + cs.PrivateKey + "\"");
                sb.AppendLine("    public-key: \"" + cs.PublicKey + "\"");
                if (!string.IsNullOrEmpty(cs.PresharedKey))
                    sb.AppendLine("    pre-shared-key: \"" + cs.PresharedKey + "\"");
                sb.AppendLine("    udp: true");
                sb.AppendLine("    mtu: " + cs.Mtu);
                sb.AppendLine("    remote-dns-resolve: true");
                sb.AppendLine("    dns: [1.1.1.1, 1.0.0.1]");
            }

            sb.AppendLine("proxy-groups:");
            sb.AppendLine("  - name: \"" + SelectorGroupName + "\"");
            sb.AppendLine("    type: select");
            sb.AppendLine("    proxies:");
            HashSet<string> addedGroup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (addedGroup.Add(initialProxyName))
                sb.AppendLine("      - \"" + initialProxyName + "\"");
            for (int i = 0; i < allGroupProxies.Count; i++)
            {
                if (addedGroup.Add(allGroupProxies[i]))
                    sb.AppendLine("      - \"" + allGroupProxies[i] + "\"");
            }
            if (addedGroup.Add("DIRECT"))
                sb.AppendLine("      - DIRECT");

            sb.AppendLine("rules:");
            // Sempre manter LAN e loopback diretos
            sb.AppendLine("  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve");
            sb.AppendLine("  - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve");
            sb.AppendLine("  - IP-CIDR,172.16.0.0/12,DIRECT,no-resolve");
            sb.AppendLine("  - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve");
            sb.AppendLine("  - IP-CIDR,169.254.0.0/16,DIRECT,no-resolve");
            if (hasV6)
            {
                sb.AppendLine("  - IP-CIDR6,fc00::/7,DIRECT,no-resolve");
                sb.AppendLine("  - IP-CIDR6,fe80::/10,DIRECT,no-resolve");
            }

            if (processNames != null)
            {
                for (int i = 0; i < processNames.Count; i++)
                {
                    string pn = processNames[i];
                    if (!string.IsNullOrEmpty(pn))
                        sb.AppendLine("  - PROCESS-NAME," + pn + "," + SelectorGroupName);
                }
            }
            sb.AppendLine("  - MATCH,DIRECT");

            return sb.ToString();
        }

        public static bool ValidateYamlWithMihomo(string baseDir, string yamlContent, out string output)
        {
            output = "";
            string binDir = Path.Combine(baseDir, @"Netch\bin");
            string mihomoExe = Path.Combine(binDir, "mihomo.exe");
            if (!File.Exists(mihomoExe))
            {
                output = "mihomo.exe não encontrado.";
                return false;
            }

            string tmp = Path.Combine(baseDir, @"configs\_perapp_validate_tmp.yaml");
            Process p = null;
            try
            {
                File.WriteAllText(tmp, yamlContent, new UTF8Encoding(false));
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = mihomoExe;
                psi.WorkingDirectory = binDir;
                psi.Arguments = "-t -f \"" + tmp + "\"";
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;

                p = Process.Start(psi);
                if (p == null)
                {
                    output = "Falha ao iniciar mihomo.exe para validação.";
                    return false;
                }

                StringBuilder errBuf = new StringBuilder();
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null)
                    {
                        lock (errBuf) { errBuf.AppendLine(ev.Data); }
                    }
                };
                p.BeginErrorReadLine();
                string stdOut = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(8000))
                {
                    try { p.Kill(); } catch { }
                    output = "Timeout na validação do mihomo.exe.";
                    return false;
                }
                string stdErr;
                lock (errBuf) { stdErr = errBuf.ToString(); }
                output = (stdOut + "\n" + stdErr).Trim();
                return p.ExitCode == 0;
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return false;
            }
            finally
            {
                if (p != null) { try { p.Dispose(); } catch { } }
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static Task<string> StartAsync(string baseDir, GameEntry game, string endpoint, bool enableTun)
        {
            return Task.Run(delegate
            {
                if (!IsAvailable(baseDir))
                    throw new InvalidOperationException("Motor de roteamento por jogo (mihomo.exe / wintun.dll) não encontrado em Netch\\bin\\.");
                if (enableTun && !NetworkEngine.IsAdministrator())
                    throw new InvalidOperationException("Execute o LAGFREE como Administrador para ativar o túnel somente no jogo.");
                if (game == null || string.IsNullOrEmpty(game.ProcessName))
                    throw new InvalidOperationException("Selecione um jogo válido antes de ativar.");

                CleanupOrphaned(baseDir);
                Stop();
                NetworkEngine.ResetSocks5ProbeSession();

                List<string> rules = BuildGameProcessRules(game);
                if (rules.Count == 0)
                    throw new InvalidOperationException("Não foi possível determinar o executável do jogo.");

                string epNorm = string.IsNullOrEmpty(endpoint) ? "DIRECT" : endpoint.Trim();
                List<int> ports = AllocateTwoDistinctPorts();
                int apiPort = ports[0];
                int probePort = ports[1];

                string yaml = BuildPerAppYaml(baseDir, rules, epNorm, apiPort, probePort, enableTun);
                string yamlPath = GetYamlPath(baseDir);
                File.WriteAllText(yamlPath, yaml, new UTF8Encoding(false));

                string binDir = Path.Combine(baseDir, @"Netch\bin");
                string mihomoExe = Path.Combine(binDir, "mihomo.exe");
                StringBuilder errBuf = new StringBuilder();

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = mihomoExe;
                psi.WorkingDirectory = binDir;
                psi.Arguments = "-f \"" + yamlPath + "\"";
                psi.UseShellExecute = false;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;

                Process p = Process.Start(psi);
                if (p == null)
                    throw new InvalidOperationException("Falha ao iniciar o motor mihomo.exe.");

                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null)
                    {
                        lock (errBuf)
                        {
                            if (errBuf.Length < 1024)
                                errBuf.AppendLine(ev.Data);
                        }
                    }
                };
                p.BeginErrorReadLine();

                // Aguardar API local responder (ate 4s)
                bool ready = false;
                DateTime deadline = DateTime.Now.AddSeconds(4);
                while (DateTime.Now < deadline)
                {
                    if (p.HasExited) break;
                    string nowSel = QuerySelectedProxyFromPort(apiPort);
                    if (!string.IsNullOrEmpty(nowSel))
                    {
                        ready = true;
                        break;
                    }
                    Thread.Sleep(150);
                }

                if (!ready)
                {
                    string errText;
                    lock (errBuf) { errText = errBuf.ToString().Trim(); }
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    try { p.Dispose(); } catch { }
                    try { if (File.Exists(yamlPath)) File.Delete(yamlPath); } catch { }
                    throw new InvalidOperationException(string.IsNullOrEmpty(errText)
                        ? "O motor somente-no-jogo encerrou antes de inicializar."
                        : "Falha ao iniciar o túnel somente no jogo: " + errText.Replace("\r", " ").Replace("\n", " "));
                }

                lock (_sync)
                {
                    _proc = p;
                    _apiPort = apiPort;
                    _probePort = probePort;
                    _activeBaseDir = baseDir;
                    _activeGameName = game.Name;
                    _activeGameProcess = rules[0];
                    _activeGameId = game.Id;
                    _activeEndpoint = epNorm;
                    _tunEnabled = enableTun;
                    _activeRules = rules;
                }

                SaveState(baseDir, p.Id, apiPort, probePort, game.Name, rules[0], rules, epNorm, enableTun);
                return epNorm;
            });
        }

        public static string ResolveProxyName(string baseDir, string endpointOrDirect)
        {
            string epNorm = string.IsNullOrEmpty(endpointOrDirect) ? "DIRECT" : endpointOrDirect.Trim();
            if (string.Equals(epNorm, "DIRECT", StringComparison.OrdinalIgnoreCase))
                return "DIRECT";

            if (SmartRouter.IsCustomServerId(epNorm))
            {
                CustomServerEntry cs = !string.IsNullOrEmpty(baseDir) ? SmartRouter.FindCustomServerById(baseDir, epNorm) : null;
                if (cs != null) return cs.ProxyName;
                string sub = epNorm.Substring(SmartRouter.CustomIdPrefix.Length);
                return "CUSTOM-" + SmartRouter.SanitizeProxyName(Path.GetFileNameWithoutExtension(sub));
            }

            if (epNorm.StartsWith("WARP-", StringComparison.OrdinalIgnoreCase)
                || epNorm.StartsWith("CUSTOM-", StringComparison.OrdinalIgnoreCase))
            {
                return epNorm;
            }
            return "WARP-" + epNorm;
        }

        public static Task<bool> SwitchEndpointAsync(string endpointOrDirect)
        {
            return Task.Run(delegate
            {
                int port;
                int probePort;
                string baseDir;
                string gameName;
                string gameProc;
                List<string> rules;
                bool tun;
                int pid;

                lock (_sync)
                {
                    if (_proc == null || _proc.HasExited || _apiPort <= 0) return false;
                    port = _apiPort;
                    probePort = _probePort;
                    baseDir = _activeBaseDir;
                    gameName = _activeGameName;
                    gameProc = _activeGameProcess;
                    rules = new List<string>(_activeRules);
                    tun = _tunEnabled;
                    pid = _proc.Id;
                }

                string epNorm = string.IsNullOrEmpty(endpointOrDirect) ? "DIRECT" : endpointOrDirect.Trim();
                string proxyName = ResolveProxyName(baseDir, epNorm);

                bool ok = SendPutSelect(port, proxyName);
                if (ok)
                {
                    string cleanEp;
                    if (string.Equals(proxyName, "DIRECT", StringComparison.OrdinalIgnoreCase))
                        cleanEp = "DIRECT";
                    else if (SmartRouter.IsCustomServerId(epNorm))
                        cleanEp = epNorm;
                    else if (proxyName.StartsWith("WARP-", StringComparison.OrdinalIgnoreCase))
                        cleanEp = proxyName.Substring(5);
                    else
                        cleanEp = epNorm;

                    lock (_sync)
                    {
                        _activeEndpoint = cleanEp;
                    }
                    NetworkEngine.ResetSocks5ProbeSession();
                    SaveState(baseDir, pid, port, probePort, gameName, gameProc, rules, cleanEp, tun);
                }
                return ok;
            });
        }

        private static bool SendPutSelect(int apiPort, string proxyName)
        {
            try
            {
                string url = "http://127.0.0.1:" + apiPort + "/proxies/" + SelectorGroupName;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "PUT";
                req.ContentType = "application/json";
                req.Timeout = 2000;
                req.ReadWriteTimeout = 2000;

                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, string> payload = new Dictionary<string, string>();
                payload["name"] = proxyName;
                byte[] body = Encoding.UTF8.GetBytes(ser.Serialize(payload));
                req.ContentLength = body.Length;

                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(body, 0, body.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    return code >= 200 && code < 300;
                }
            }
            catch
            {
                return false;
            }
        }

        public static string GetSelectedProxy()
        {
            int port = ApiPort;
            if (port <= 0) return "";
            return QuerySelectedProxyFromPort(port);
        }

        private static string QuerySelectedProxyFromPort(int apiPort)
        {
            try
            {
                string url = "http://127.0.0.1:" + apiPort + "/proxies/" + SelectorGroupName;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 1200;
                req.ReadWriteTimeout = 1200;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    Stream s = resp.GetResponseStream();
                    if (s == null) return "";
                    using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(json);
                        if (d != null && d.ContainsKey("now") && d["now"] != null)
                            return d["now"].ToString();
                    }
                }
            }
            catch { }
            return "";
        }

        public static PerAppConnectionSummary GetConnectionSummary()
        {
            PerAppConnectionSummary sum = new PerAppConnectionSummary();
            int port = ApiPort;
            if (port <= 0 || !IsRunning) return sum;

            sum.SelectedProxy = QuerySelectedProxyFromPort(port);
            try
            {
                string url = "http://127.0.0.1:" + port + "/connections";
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 1200;
                req.ReadWriteTimeout = 1200;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    Stream s = resp.GetResponseStream();
                    if (s == null) return sum;
                    using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                        if (root != null && root.ContainsKey("connections") && root["connections"] is System.Collections.ArrayList)
                        {
                            System.Collections.ArrayList list = (System.Collections.ArrayList)root["connections"];
                            for (int i = 0; i < list.Count; i++)
                            {
                                Dictionary<string, object> conn = list[i] as Dictionary<string, object>;
                                if (conn == null || !conn.ContainsKey("chains")) continue;
                                System.Collections.ArrayList chains = conn["chains"] as System.Collections.ArrayList;
                                if (chains == null) continue;

                                bool isGame = false;
                                for (int j = 0; j < chains.Count; j++)
                                {
                                    if (chains[j] != null && string.Equals(chains[j].ToString(), SelectorGroupName, StringComparison.OrdinalIgnoreCase))
                                    {
                                        isGame = true;
                                        break;
                                    }
                                }
                                if (isGame) sum.GameWarpCount++;
                                else sum.WindowsDirectCount++;
                            }
                        }
                        sum.Ok = true;
                    }
                }
            }
            catch { }
            return sum;
        }

        private static void SaveState(string baseDir, int pid, int apiPort, int probePort, string gameName, string gameProc, List<string> rules, string activeEp, bool tun)
        {
            if (string.IsNullOrEmpty(baseDir)) return;
            try
            {
                PerAppState st = new PerAppState();
                st.Pid = pid;
                st.ApiPort = apiPort;
                st.ProbePort = probePort;
                st.GameName = gameName ?? "";
                st.GameProcess = gameProc ?? "";
                st.ProcessRules = rules ?? new List<string>();
                st.ActiveEndpoint = activeEp ?? "";
                st.TunEnabled = tun;
                st.StartedAtUtc = DateTime.UtcNow.ToString("o");

                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.WriteAllText(GetStatePath(baseDir), ser.Serialize(st), new UTF8Encoding(false));
            }
            catch { }
        }

        public static void CleanupOrphaned(string baseDir)
        {
            if (string.IsNullOrEmpty(baseDir)) return;
            string statePath = GetStatePath(baseDir);
            if (!File.Exists(statePath)) return;

            try
            {
                string json = File.ReadAllText(statePath, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                PerAppState st = ser.Deserialize<PerAppState>(json);
                if (st != null && st.Pid > 0)
                {
                    int currentPid = -1;
                    lock (_sync)
                    {
                        if (_proc != null && !_proc.HasExited) currentPid = _proc.Id;
                    }
                    if (st.Pid != currentPid)
                    {
                        try
                        {
                            Process orphan = Process.GetProcessById(st.Pid);
                            try
                            {
                                if (string.Equals(orphan.ProcessName, "mihomo", StringComparison.OrdinalIgnoreCase))
                                {
                                    orphan.Kill();
                                    orphan.WaitForExit(3000);
                                }
                            }
                            finally
                            {
                                orphan.Dispose();
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            try { if (File.Exists(statePath)) File.Delete(statePath); } catch { }
            try
            {
                string y = GetYamlPath(baseDir);
                if (File.Exists(y)) File.Delete(y);
            }
            catch { }
        }

        public static void Stop()
        {
            NetworkEngine.ResetSocks5ProbeSession();
            Process p;
            string baseDir;
            lock (_sync)
            {
                p = _proc;
                baseDir = _activeBaseDir;
                _proc = null;
                _apiPort = 0;
                _probePort = 0;
                _activeGameName = "";
                _activeGameProcess = "";
                _activeGameId = "";
                _activeEndpoint = "";
                _tunEnabled = false;
                _activeRules = new List<string>();
            }

            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }

            if (!string.IsNullOrEmpty(baseDir))
            {
                try { string sp = GetStatePath(baseDir); if (File.Exists(sp)) File.Delete(sp); } catch { }
                try { string yp = GetYamlPath(baseDir); if (File.Exists(yp)) File.Delete(yp); } catch { }
            }
        }
    }
}
