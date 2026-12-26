using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LagFree
{
    public static class NetworkEngine
    {
        public const string WireGuardExePath = @"C:\Program Files\WireGuard\wireguard.exe";
        private static readonly object _dnsLock = new object();
        private static readonly Dictionary<string, DnsCacheItem> _dnsCache = new Dictionary<string, DnsCacheItem>(StringComparer.OrdinalIgnoreCase);

        private class DnsCacheItem
        {
            public string Ip;
            public DateTime ExpiresAt;
        }

        public static bool IsAdministrator()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal p = new WindowsPrincipal(id);
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsWireGuardInstalled()
        {
            return File.Exists(WireGuardExePath);
        }

        public static bool LaunchWireGuardInstaller(string baseDir)
        {
            string installer = Path.Combine(baseDir, @"downloads\wireguard-installer.exe");
            if (!File.Exists(installer)) return false;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = installer;
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool HasAnyConfFile(string configsDir)
        {
            try
            {
                if (!Directory.Exists(configsDir)) return false;
                string[] files = Directory.GetFiles(configsDir, "*.conf");
                for (int i = 0; i < files.Length; i++)
                {
                    if (!string.Equals(Path.GetFileName(files[i]), "warp-auto-match.conf", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        public static Task<bool> ProvisionWarpAccountAndConfigsAsync(string baseDir, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                string wgcfDir = Path.Combine(baseDir, "wgcf");
                string wgcfExe = Path.Combine(wgcfDir, "wgcf.exe");
                string accountPath = Path.Combine(wgcfDir, "wgcf-account.toml");
                string profilePath = Path.Combine(wgcfDir, "wgcf-profile.conf");
                string configsDir = Path.Combine(baseDir, "configs");

                if (!File.Exists(wgcfExe))
                    throw new InvalidOperationException("wgcf.exe não encontrado em: " + wgcfExe);

                Directory.CreateDirectory(configsDir);

                if (!File.Exists(accountPath))
                {
                    if (onProgress != null) onProgress("Registrando conta Cloudflare WARP gratuita para este PC...");
                    RunWgcfCommand(wgcfExe, wgcfDir, "register --accept-tos");
                }

                if (!File.Exists(profilePath))
                {
                    if (onProgress != null) onProgress("Gerando perfil WireGuard exclusivo...");
                    RunWgcfCommand(wgcfExe, wgcfDir, "generate");
                }

                if (!File.Exists(profilePath))
                    throw new InvalidOperationException("wgcf não gerou wgcf-profile.conf.");

                string[] raw = File.ReadAllLines(profilePath);
                string privKey = "";
                string pubKey = "";
                string addrAll = "";
                string addrV4 = "";
                for (int i = 0; i < raw.Length; i++)
                {
                    string l = raw[i].Trim();
                    Match m;
                    m = Regex.Match(l, @"^PrivateKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) privKey = m.Groups[1].Value.Trim();
                    m = Regex.Match(l, @"^PublicKey\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) pubKey = m.Groups[1].Value.Trim();
                    m = Regex.Match(l, @"^Address\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        addrAll = m.Groups[1].Value.Trim();
                        string[] parts = addrAll.Split(',');
                        for (int j = 0; j < parts.Length; j++)
                        {
                            string p = parts[j].Trim();
                            if (Regex.IsMatch(p, @"^\d+\.\d+\.\d+\.\d+/"))
                            {
                                addrV4 = p;
                                break;
                            }
                        }
                    }
                }

                if (string.IsNullOrEmpty(privKey) || string.IsNullOrEmpty(pubKey) || string.IsNullOrEmpty(addrV4))
                    throw new InvalidOperationException("wgcf-profile.conf incompleto.");

                if (onProgress != null) onProgress("Criando os 6 perfis otimizados em configs\\...");

                string dnsV4 = "1.1.1.1, 1.0.0.1";
                string dnsDual = "1.1.1.1, 1.0.0.1, 2606:4700:4700::1111, 2606:4700:4700::1001";
                bool hasV6 = addrAll.Contains(":");
                UTF8Encoding utf8NoBom = new UTF8Encoding(false);

                WriteConfFile(Path.Combine(configsDir, "warp-arc-raiders-NA.conf"), privKey, hasV6 ? addrAll : addrV4, hasV6 ? dnsDual : dnsV4, pubKey, hasV6 ? "0.0.0.0/0, ::/0" : "0.0.0.0/0", "188.114.99.1:2408", utf8NoBom);
                WriteConfFile(Path.Combine(configsDir, "warp-gaming-ipv4-otimizado.conf"), privKey, addrV4, dnsV4, pubKey, "0.0.0.0/0", "162.159.195.1:908", utf8NoBom);
                WriteConfFile(Path.Combine(configsDir, "warp-gaming-eua.conf"), privKey, addrV4, dnsV4, pubKey, "0.0.0.0/0", "188.114.99.2:2408", utf8NoBom);
                WriteConfFile(Path.Combine(configsDir, "warp-gaming-dualstack.conf"), privKey, hasV6 ? addrAll : addrV4, hasV6 ? dnsDual : dnsV4, pubKey, hasV6 ? "0.0.0.0/0, ::/0" : "0.0.0.0/0", "162.159.195.1:908", utf8NoBom);
                WriteConfFile(Path.Combine(configsDir, "warp-gaming-anycast-fallback.conf"), privKey, addrV4, dnsV4, pubKey, "0.0.0.0/0", "engage.cloudflareclient.com:2408", utf8NoBom);

                string splitAllowed = "0.0.0.0/0";
                string cidrsPath = Path.Combine(configsDir, "aws-us-east-1-cidrs.txt");
                if (File.Exists(cidrsPath))
                {
                    string cidrsTxt = File.ReadAllText(cidrsPath, Encoding.UTF8).Trim();
                    if (!string.IsNullOrEmpty(cidrsTxt)) splitAllowed = cidrsTxt;
                }
                WriteConfFile(Path.Combine(configsDir, "warp-arc-na-split.conf"), privKey, addrV4, "", pubKey, splitAllowed, "188.114.99.1:2408", utf8NoBom);

                return true;
            });
        }

        private static void WriteConfFile(string path, string privKey, string address, string dns, string pubKey, string allowedIps, string endpoint, UTF8Encoding enc)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[Interface]");
            sb.AppendLine("PrivateKey = " + privKey);
            sb.AppendLine("Address = " + address);
            if (!string.IsNullOrEmpty(dns))
                sb.AppendLine("DNS = " + dns);
            sb.AppendLine("MTU = 1280");
            sb.AppendLine();
            sb.AppendLine("[Peer]");
            sb.AppendLine("PublicKey = " + pubKey);
            sb.AppendLine("AllowedIPs = " + allowedIps);
            sb.AppendLine("Endpoint = " + endpoint);
            sb.AppendLine("PersistentKeepalive = 25");
            File.WriteAllText(path, sb.ToString(), enc);
        }

        private static void RunWgcfCommand(string wgcfExe, string workDir, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = wgcfExe;
            psi.WorkingDirectory = workDir;
            psi.Arguments = args;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;

            using (Process p = Process.Start(psi))
            {
                if (p == null) throw new InvalidOperationException("Falha ao iniciar wgcf.exe.");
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
                if (!p.WaitForExit(30000))
                {
                    try { p.Kill(); } catch { }
                    throw new InvalidOperationException("wgcf " + args + " demorou demais para responder.");
                }
                if (p.ExitCode != 0)
                {
                    string errTxt;
                    lock (errBuf) { errTxt = errBuf.ToString().Trim(); }
                    string detail = string.IsNullOrEmpty(errTxt) ? stdOut.Trim() : errTxt;
                    throw new InvalidOperationException("wgcf " + args + " falhou (código " + p.ExitCode + "): " + detail);
                }
            }
        }

        public static string ReadEndpointFromConf(string confPath)
        {
            if (!File.Exists(confPath)) return "-";
            try
            {
                string[] lines = File.ReadAllLines(confPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = Regex.Match(lines[i], @"^\s*Endpoint\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value.Trim();
                }
            }
            catch { }
            return "-";
        }

        public static bool UpdateEndpointInConf(string confPath, string newEndpoint)
        {
            if (!File.Exists(confPath)) return false;
            try
            {
                string[] lines = File.ReadAllLines(confPath);
                bool replaced = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (Regex.IsMatch(lines[i], @"^\s*Endpoint\s*=", RegexOptions.IgnoreCase))
                    {
                        lines[i] = "Endpoint = " + newEndpoint;
                        replaced = true;
                    }
                }
                if (replaced)
                {
                    File.WriteAllLines(confPath, lines, new UTF8Encoding(false));
                }
                return replaced;
            }
            catch
            {
                return false;
            }
        }

        internal static bool ExtractConfValues(string confPath, out string privKey, out string addrV4, out string pubKey, out string epHost, out string epPort)
        {
            privKey = "";
            addrV4 = "";
            pubKey = "";
            epHost = "";
            epPort = "2408";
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
                        if (Regex.IsMatch(p, @"^\d+\.\d+\.\d+\.\d+"))
                        {
                            int slash = p.IndexOf('/');
                            addrV4 = slash > 0 ? p.Substring(0, slash) : p;
                            break;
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
            return !string.IsNullOrEmpty(privKey) && !string.IsNullOrEmpty(pubKey) && !string.IsNullOrEmpty(addrV4) && !string.IsNullOrEmpty(epHost);
        }

        public static List<string> GetActiveLagFreeTunnels(string configsDir)
        {
            List<string> active = new List<string>();
            try
            {
                HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(configsDir))
                {
                    string[] files = Directory.GetFiles(configsDir, "*.conf");
                    for (int i = 0; i < files.Length; i++)
                    {
                        known.Add("WireGuardTunnel$" + Path.GetFileNameWithoutExtension(files[i]));
                    }
                }

                ServiceController[] services = ServiceController.GetServices();
                for (int i = 0; i < services.Length; i++)
                {
                    ServiceController s = services[i];
                    if (s.ServiceName.StartsWith("WireGuardTunnel$", StringComparison.OrdinalIgnoreCase))
                    {
                        if (s.Status == ServiceControllerStatus.Running)
                        {
                            string tunName = s.ServiceName.Substring("WireGuardTunnel$".Length);
                            if (known.Count == 0 || known.Contains(s.ServiceName) || tunName.IndexOf("warp", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                active.Add(tunName);
                            }
                        }
                    }
                    s.Dispose();
                }
            }
            catch { }
            return active;
        }

        private static ServiceController FindTunnelService(string tunnelName)
        {
            string svcName = "WireGuardTunnel$" + tunnelName;
            ServiceController[] services = ServiceController.GetServices();
            ServiceController found = null;
            for (int i = 0; i < services.Length; i++)
            {
                if (string.Equals(services[i].ServiceName, svcName, StringComparison.OrdinalIgnoreCase))
                {
                    found = services[i];
                }
                else
                {
                    services[i].Dispose();
                }
            }
            return found;
        }

        public static bool ValidateConfForWireGuard(string confPath, out string error)
        {
            error = "";
            if (!File.Exists(confPath))
            {
                error = "Arquivo .conf não encontrado: " + confPath;
                return false;
            }

            string tunnelName = Path.GetFileNameWithoutExtension(confPath);
            if (string.IsNullOrEmpty(tunnelName) || tunnelName.Length > 32 || !Regex.IsMatch(tunnelName, @"^[a-zA-Z0-9_=+.-]{1,32}$"))
            {
                error = string.Format("Nome de túnel inválido para o WireGuard ('{0}', {1} chars; limite: 1..32 caracteres [a-zA-Z0-9_=+.-]).", tunnelName, tunnelName == null ? 0 : tunnelName.Length);
                return false;
            }

            string privKey, addrV4, pubKey, epHost, epPort;
            if (!ExtractConfValues(confPath, out privKey, out addrV4, out pubKey, out epHost, out epPort))
            {
                error = "Arquivo .conf incompleto (verifique PrivateKey, PublicKey, Address e Endpoint).";
                return false;
            }
            if (privKey.Length != 44 || pubKey.Length != 44)
            {
                error = "Chave PrivateKey/PublicKey com tamanho inválido (esperado 44 chars base64).";
                return false;
            }
            try
            {
                if (Convert.FromBase64String(privKey).Length != 32)
                {
                    error = "PrivateKey inválida (esperado 32 bytes em base64).";
                    return false;
                }
                if (Convert.FromBase64String(pubKey).Length != 32)
                {
                    error = "PublicKey inválida (esperado 32 bytes em base64).";
                    return false;
                }
            }
            catch (FormatException)
            {
                error = "Chave PrivateKey/PublicKey não está em base64 válido.";
                return false;
            }
            IPAddress ipCheck;
            if (!IPAddress.TryParse(addrV4, out ipCheck) || ipCheck.AddressFamily != AddressFamily.InterNetwork)
            {
                error = "Endereço IPv4 inválido em Address: " + addrV4;
                return false;
            }
            int portNum;
            if (!int.TryParse(epPort, out portNum) || portNum < 1 || portNum > 65535)
            {
                error = "Porta inválida em Endpoint: " + epPort;
                return false;
            }

            // Validar CIDRs em AllowedIPs
            string[] lines = File.ReadAllLines(confPath);
            bool foundAllowed = false;
            for (int i = 0; i < lines.Length; i++)
            {
                Match m = Regex.Match(lines[i].Trim(), @"^AllowedIPs\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                foundAllowed = true;
                string[] cidrs = m.Groups[1].Value.Split(',');
                for (int j = 0; j < cidrs.Length; j++)
                {
                    string c = cidrs[j].Trim();
                    string[] parts = c.Split('/');
                    if (parts.Length != 2)
                    {
                        error = "CIDR inválido em AllowedIPs: " + c;
                        return false;
                    }
                    IPAddress cIp;
                    if (!IPAddress.TryParse(parts[0], out cIp))
                    {
                        error = "IP inválido em AllowedIPs: " + c;
                        return false;
                    }
                    int prefix;
                    int maxBits = cIp.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
                    if (!int.TryParse(parts[1], out prefix) || prefix < 0 || prefix > maxBits)
                    {
                        error = "Prefixo CIDR inválido em AllowedIPs: " + c;
                        return false;
                    }
                }
            }
            if (!foundAllowed)
            {
                error = "Campo AllowedIPs ausente no arquivo .conf.";
                return false;
            }

            return true;
        }

        private static string GetLastWireGuardLogLines(int maxLines)
        {
            if (maxLines <= 0 || !IsWireGuardInstalled()) return "";
            Process p = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = WireGuardExePath;
                psi.Arguments = "/dumplog";
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                p = Process.Start(psi);
                if (p == null) return "";

                StringBuilder outBuf = new StringBuilder();
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null)
                    {
                        lock (outBuf) { outBuf.AppendLine(ev.Data); }
                    }
                };
                p.BeginOutputReadLine();

                bool exited = p.WaitForExit(2000);
                if (!exited)
                {
                    try { p.Kill(); } catch { }
                    return "";
                }
                p.WaitForExit();

                string raw;
                lock (outBuf) { raw = outBuf.ToString(); }
                string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                List<string> nonEmpty = new List<string>();
                for (int i = 0; i < lines.Length; i++)
                {
                    string t = lines[i].Trim();
                    if (!string.IsNullOrEmpty(t)) nonEmpty.Add(t);
                }
                if (nonEmpty.Count == 0) return "";
                int start = Math.Max(0, nonEmpty.Count - maxLines);
                return string.Join(" | ", nonEmpty.GetRange(start, nonEmpty.Count - start).ToArray());
            }
            catch
            {
                return "";
            }
            finally
            {
                if (p != null)
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }

        private static string AppendWgLogSummary(string baseMessage)
        {
            string logTail = GetLastWireGuardLogLines(3);
            if (!string.IsNullOrEmpty(logTail))
                return baseMessage + " Log WireGuard: " + logTail;
            return baseMessage;
        }

        public static string GetActiveTunnelEndpoint(string configsDir, string activeTunnelName)
        {
            if (string.IsNullOrEmpty(activeTunnelName)) return "-";
            string path = Path.Combine(configsDir, activeTunnelName + ".conf");
            return ReadEndpointFromConf(path);
        }

        public static Task<string> ActivateTunnelAsync(string configsDir, string confPath)
        {
            return ActivateTunnelAsync(configsDir, confPath, false);
        }

        public static Task<string> ActivateTunnelAsync(string configsDir, string confPath, bool forceReinstall)
        {
            return Task.Run(delegate
            {
                if (!IsWireGuardInstalled())
                    throw new InvalidOperationException("WireGuard oficial não está instalado.");
                if (!IsAdministrator())
                    throw new InvalidOperationException("Execute o LAGFREE como Administrador para ativar túneis WireGuard.");

                string valErr;
                if (!ValidateConfForWireGuard(confPath, out valErr))
                    throw new InvalidOperationException(valErr);

                string targetName = Path.GetFileNameWithoutExtension(confPath);

                // Desativa outros tuneis gerenciados primeiro
                List<string> active = GetActiveLagFreeTunnels(configsDir);
                for (int i = 0; i < active.Count; i++)
                {
                    if (!string.Equals(active[i], targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        StopAndRemoveTunnel(active[i]);
                    }
                }

                if (forceReinstall)
                {
                    StopAndRemoveTunnel(targetName);
                }

                ServiceController svc = FindTunnelService(targetName);
                if (svc != null)
                {
                    try
                    {
                        if (svc.Status == ServiceControllerStatus.StopPending)
                        {
                            svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                        }
                        svc.Refresh();
                        if (svc.Status != ServiceControllerStatus.Running)
                        {
                            svc.Start();
                            svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
                        }
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(AppendWgLogSummary("Falha ao iniciar o serviço WireGuard '" + targetName + "': " + ex.Message), ex);
                    }
                    finally
                    {
                        svc.Dispose();
                    }
                }
                else
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = WireGuardExePath;
                    psi.Arguments = "/installtunnelservice \"" + confPath + "\"";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    Process p = Process.Start(psi);
                    if (p != null)
                    {
                        try
                        {
                            bool exited = p.WaitForExit(10000);
                            if (!exited)
                            {
                                try { p.Kill(); } catch { }
                                throw new InvalidOperationException(AppendWgLogSummary("WireGuard demorou ou exibiu erro ao instalar o túnel '" + targetName + "'."));
                            }
                            int exitCode = p.ExitCode;
                            if (exitCode != 0)
                                throw new InvalidOperationException(AppendWgLogSummary("WireGuard recusou o túnel '" + targetName + "' (código " + exitCode + ")."));
                        }
                        finally
                        {
                            p.Dispose();
                        }
                    }

                    DateTime deadline = DateTime.Now.AddSeconds(8);
                    bool running = false;
                    while (DateTime.Now < deadline)
                    {
                        ServiceController check = FindTunnelService(targetName);
                        if (check != null)
                        {
                            running = check.Status == ServiceControllerStatus.Running;
                            check.Dispose();
                            if (running) break;
                        }
                        Thread.Sleep(250);
                    }
                    if (!running)
                        throw new InvalidOperationException(AppendWgLogSummary("Serviço WireGuard não iniciou dentro do tempo limite."));
                }

                return targetName;
            });
        }

        public static Task DeactivateAllLagFreeTunnelsAsync(string configsDir)
        {
            return Task.Run(delegate
            {
                if (!IsWireGuardInstalled() || !IsAdministrator()) return;
                List<string> active = GetActiveLagFreeTunnels(configsDir);
                for (int i = 0; i < active.Count; i++)
                {
                    StopAndRemoveTunnel(active[i]);
                }
            });
        }

        private static void StopAndRemoveTunnel(string tunnelName)
        {
            Process p = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = WireGuardExePath;
                psi.Arguments = "/uninstalltunnelservice \"" + tunnelName + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                p = Process.Start(psi);
                if (p != null)
                {
                    p.WaitForExit(8000);
                }
            }
            catch { }
            finally
            {
                if (p != null)
                {
                    try { p.Dispose(); } catch { }
                }
            }

            // Fallback caso o servico ainda esteja rodando
            try
            {
                ServiceController svc = FindTunnelService(tunnelName);
                if (svc != null)
                {
                    try
                    {
                        if (svc.Status == ServiceControllerStatus.Running)
                        {
                            svc.Stop();
                            svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                        }
                    }
                    finally
                    {
                        svc.Dispose();
                    }
                }
            }
            catch { }

            // Aguardar remocao completa do SCM para evitar ERROR_SERVICE_MARKED_FOR_DELETION
            DateTime deadline = DateTime.Now.AddSeconds(4);
            while (DateTime.Now < deadline)
            {
                ServiceController check = null;
                try
                {
                    check = FindTunnelService(tunnelName);
                    if (check == null || check.Status == ServiceControllerStatus.Stopped)
                        break;
                }
                catch
                {
                    break;
                }
                finally
                {
                    if (check != null) check.Dispose();
                }
                Thread.Sleep(200);
            }
        }

        private static string ResolveIpv4Cached(string host)
        {
            IPAddress parsed;
            if (IPAddress.TryParse(host, out parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
                return host;

            lock (_dnsLock)
            {
                DnsCacheItem cached;
                if (_dnsCache.TryGetValue(host, out cached) && cached.ExpiresAt > DateTime.Now)
                    return cached.Ip;
            }

            IPAddress[] addrs = Dns.GetHostAddresses(host);
            for (int i = 0; i < addrs.Length; i++)
            {
                if (addrs[i].AddressFamily == AddressFamily.InterNetwork)
                {
                    string ip = addrs[i].ToString();
                    lock (_dnsLock)
                    {
                        DnsCacheItem item = new DnsCacheItem();
                        item.Ip = ip;
                        item.ExpiresAt = DateTime.Now.AddSeconds(60);
                        _dnsCache[host] = item;
                    }
                    return ip;
                }
            }
            return host;
        }

        public static Task<double> MeasureTcpRttAsync(string host, int port, int timeoutMs)
        {
            return Task.Run(delegate
            {
                TcpClient client = null;
                try
                {
                    string targetIp = ResolveIpv4Cached(host);
                    client = new TcpClient(AddressFamily.InterNetwork);
                    client.NoDelay = true;
                    Stopwatch sw = Stopwatch.StartNew();
                    IAsyncResult ar = client.BeginConnect(targetIp, port, null, null);
                    bool ok;
                    using (WaitHandle wh = ar.AsyncWaitHandle)
                    {
                        ok = wh.WaitOne(timeoutMs, false);
                    }
                    sw.Stop();
                    if (!ok || !client.Connected) return -1.0;
                    client.EndConnect(ar);
                    return Math.Round(sw.Elapsed.TotalMilliseconds, 1);
                }
                catch
                {
                    return -1.0;
                }
                finally
                {
                    if (client != null)
                    {
                        try { client.Close(); } catch { }
                    }
                }
            });
        }

        private static readonly object _s5ProbeLock = new object();
        private static TcpClient _s5Client = null;
        private static NetworkStream _s5Stream = null;
        private static int _s5Port = 0;
        private static string _s5Host = "";
        private static int _s5TargetPort = 0;

        public static void ResetSocks5ProbeSession()
        {
            lock (_s5ProbeLock)
            {
                CloseS5SessionLocked();
            }
        }

        private static void CloseS5SessionLocked()
        {
            if (_s5Stream != null)
            {
                try { _s5Stream.Dispose(); } catch { }
                _s5Stream = null;
            }
            if (_s5Client != null)
            {
                try { _s5Client.Close(); } catch { }
                _s5Client = null;
            }
            _s5Port = 0;
            _s5Host = "";
            _s5TargetPort = 0;
        }

        public static Task<double> MeasureSocks5HttpRttAsync(string socksHost, int socksPort, string targetHost, int targetPort, int timeoutMs)
        {
            return Task.Run(delegate
            {
                lock (_s5ProbeLock)
                {
                    bool reuse = (_s5Client != null && _s5Stream != null && _s5Client.Connected
                        && _s5Port == socksPort && _s5TargetPort == targetPort
                        && string.Equals(_s5Host, targetHost, StringComparison.OrdinalIgnoreCase));

                    if (reuse)
                    {
                        double rttReuse = SendHttpHeadAndMeasure(_s5Stream, targetHost, timeoutMs);
                        if (rttReuse >= 0) return rttReuse;
                        CloseS5SessionLocked();
                    }

                    // Abrir nova sessao SOCKS5 + consumir resposta CONNECT completa + warmup HTTP keep-alive
                    if (!OpenS5KeepAliveLocked(socksHost, socksPort, targetHost, targetPort, timeoutMs))
                        return -1.0;

                    double warmup = SendHttpHeadAndMeasure(_s5Stream, targetHost, timeoutMs);
                    if (warmup < 0)
                    {
                        CloseS5SessionLocked();
                        return -1.0;
                    }

                    double realRtt = SendHttpHeadAndMeasure(_s5Stream, targetHost, timeoutMs);
                    if (realRtt < 0)
                    {
                        CloseS5SessionLocked();
                        return warmup;
                    }
                    return realRtt;
                }
            });
        }

        private static bool OpenS5KeepAliveLocked(string socksHost, int socksPort, string targetHost, int targetPort, int timeoutMs)
        {
            CloseS5SessionLocked();
            TcpClient client = null;
            try
            {
                client = new TcpClient();
                client.NoDelay = true;
                client.ReceiveTimeout = timeoutMs;
                client.SendTimeout = timeoutMs;

                IAsyncResult ar = client.BeginConnect(socksHost, socksPort, null, null);
                bool ok;
                using (WaitHandle wh = ar.AsyncWaitHandle)
                {
                    ok = wh.WaitOne(timeoutMs, false);
                }
                if (!ok || !client.Connected)
                {
                    client.Close();
                    return false;
                }
                client.EndConnect(ar);

                NetworkStream ns = client.GetStream();
                byte[] greet = new byte[] { 0x05, 0x01, 0x00 };
                ns.Write(greet, 0, greet.Length);
                byte[] greetResp = new byte[2];
                if (!ReadExact(ns, greetResp, 2) || greetResp[0] != 0x05 || greetResp[1] != 0x00)
                {
                    client.Close();
                    return false;
                }

                byte[] hostBytes = Encoding.ASCII.GetBytes(targetHost);
                byte[] req = new byte[7 + hostBytes.Length];
                req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = 0x03;
                req[4] = (byte)hostBytes.Length;
                Array.Copy(hostBytes, 0, req, 5, hostBytes.Length);
                req[5 + hostBytes.Length] = (byte)((targetPort >> 8) & 0xFF);
                req[6 + hostBytes.Length] = (byte)(targetPort & 0xFF);
                ns.Write(req, 0, req.Length);

                // Consumir cabecalho + BND.ADDR + BND.PORT completos para alinhar stream HTTP
                byte[] head = new byte[4];
                if (!ReadExact(ns, head, 4) || head[0] != 0x05 || head[1] != 0x00)
                {
                    client.Close();
                    return false;
                }
                int addrLen = 0;
                if (head[3] == 0x01) addrLen = 4;
                else if (head[3] == 0x04) addrLen = 16;
                else if (head[3] == 0x03)
                {
                    byte[] lenByte = new byte[1];
                    if (!ReadExact(ns, lenByte, 1)) { client.Close(); return false; }
                    addrLen = lenByte[0];
                }
                byte[] rest = new byte[addrLen + 2];
                if (!ReadExact(ns, rest, rest.Length))
                {
                    client.Close();
                    return false;
                }

                _s5Client = client;
                _s5Stream = ns;
                _s5Port = socksPort;
                _s5Host = targetHost;
                _s5TargetPort = targetPort;
                return true;
            }
            catch
            {
                if (client != null) { try { client.Close(); } catch { } }
                return false;
            }
        }

        private static double SendHttpHeadAndMeasure(NetworkStream ns, string host, int timeoutMs)
        {
            try
            {
                ns.ReadTimeout = timeoutMs;
                ns.WriteTimeout = timeoutMs;
                byte[] req = Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: " + host + "\r\nConnection: keep-alive\r\n\r\n");

                Stopwatch sw = Stopwatch.StartNew();
                ns.Write(req, 0, req.Length);
                ns.Flush();

                byte[] buf = new byte[1024];
                StringBuilder hdr = new StringBuilder();
                int matchState = 0;
                int totalRead = 0;
                bool firstByteSeen = false;
                double ttfbMs = -1;

                while (totalRead < 8192)
                {
                    int n = ns.Read(buf, 0, buf.Length);
                    if (n <= 0) return -1.0;
                    if (!firstByteSeen)
                    {
                        firstByteSeen = true;
                        ttfbMs = sw.Elapsed.TotalMilliseconds;
                    }
                    totalRead += n;
                    for (int i = 0; i < n; i++)
                    {
                        byte c = buf[i];
                        if (hdr.Length < 64) hdr.Append((char)c);
                        if (matchState == 0 && c == '\r') matchState = 1;
                        else if (matchState == 1 && c == '\n') matchState = 2;
                        else if (matchState == 2 && c == '\r') matchState = 3;
                        else if (matchState == 3 && c == '\n') { sw.Stop(); return hdr.ToString().StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase) ? Math.Round(ttfbMs, 1) : -1.0; }
                        else if (c == '\r') matchState = 1;
                        else matchState = 0;
                    }
                }
                return -1.0;
            }
            catch
            {
                return -1.0;
            }
        }

        public static Task<double> MeasureSocks5RttAsync(string socksHost, int socksPort, string targetHost, int targetPort, int timeoutMs)
        {
            return Task.Run(delegate
            {
                return MeasureSocks5Rtt(socksHost, socksPort, targetHost, targetPort, timeoutMs);
            });
        }

        internal static double MeasureSocks5Rtt(string socksHost, int socksPort, string targetHost, int targetPort, int timeoutMs)
        {
            TcpClient client = null;
            try
            {
                client = new TcpClient();
                client.NoDelay = true;
                client.ReceiveTimeout = timeoutMs;
                client.SendTimeout = timeoutMs;

                IAsyncResult ar = client.BeginConnect(socksHost, socksPort, null, null);
                bool ok;
                using (WaitHandle wh = ar.AsyncWaitHandle)
                {
                    ok = wh.WaitOne(timeoutMs, false);
                }
                if (!ok || !client.Connected)
                    return -1.0;
                client.EndConnect(ar);

                NetworkStream ns = client.GetStream();
                // Greeting: SOCKS5, 1 auth method, NO AUTH
                byte[] greet = new byte[] { 0x05, 0x01, 0x00 };
                ns.Write(greet, 0, greet.Length);
                byte[] greetResp = new byte[2];
                if (!ReadExact(ns, greetResp, 2) || greetResp[0] != 0x05 || greetResp[1] != 0x00)
                    return -1.0;

                // Build CONNECT request (domain name so DNS resolves via remote/tunnel)
                byte[] req;
                IPAddress ipAddr;
                if (IPAddress.TryParse(targetHost, out ipAddr) && ipAddr.AddressFamily == AddressFamily.InterNetwork)
                {
                    byte[] ipBytes = ipAddr.GetAddressBytes();
                    req = new byte[10];
                    req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = 0x01;
                    Array.Copy(ipBytes, 0, req, 4, 4);
                    req[8] = (byte)((targetPort >> 8) & 0xFF);
                    req[9] = (byte)(targetPort & 0xFF);
                }
                else
                {
                    byte[] hostBytes = Encoding.ASCII.GetBytes(targetHost);
                    req = new byte[7 + hostBytes.Length];
                    req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = 0x03;
                    req[4] = (byte)hostBytes.Length;
                    Array.Copy(hostBytes, 0, req, 5, hostBytes.Length);
                    req[5 + hostBytes.Length] = (byte)((targetPort >> 8) & 0xFF);
                    req[6 + hostBytes.Length] = (byte)(targetPort & 0xFF);
                }

                // Medir 1 RTT real de CONNECT atraves do tunel WireGuard
                Stopwatch sw = Stopwatch.StartNew();
                ns.Write(req, 0, req.Length);
                byte[] head = new byte[4];
                if (!ReadExact(ns, head, 4) || head[0] != 0x05 || head[1] != 0x00)
                    return -1.0;
                sw.Stop();
                return Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            }
            catch
            {
                return -1.0;
            }
            finally
            {
                if (client != null)
                {
                    try { client.Close(); } catch { }
                }
            }
        }

        private static bool ReadExact(NetworkStream ns, byte[] buf, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = ns.Read(buf, offset, count - offset);
                if (n <= 0) return false;
                offset += n;
            }
            return true;
        }

        public static Task<TraceInfo> GetCloudflareTraceAsync()
        {
            return Task.Run(delegate
            {
                TraceInfo info = new TraceInfo();
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://1.1.1.1/cdn-cgi/trace");
                    req.Timeout = 4000;
                    req.ReadWriteTimeout = 4000;
                    req.UserAgent = "LAGFREE/1.0";
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string text = sr.ReadToEnd();
                        Match m;
                        m = Regex.Match(text, @"(?m)^ip=(.+)$");
                        if (m.Success) info.Ip = m.Groups[1].Value.Trim();
                        m = Regex.Match(text, @"(?m)^colo=(.+)$");
                        if (m.Success) info.Colo = m.Groups[1].Value.Trim();
                        m = Regex.Match(text, @"(?m)^loc=(.+)$");
                        if (m.Success) info.Loc = m.Groups[1].Value.Trim();
                        m = Regex.Match(text, @"(?m)^warp=(.+)$");
                        if (m.Success) info.WarpOn = string.Equals(m.Groups[1].Value.Trim(), "on", StringComparison.OrdinalIgnoreCase);
                        info.Ok = true;
                    }
                }
                catch { }
                return info;
            });
        }

        public static Task<TraceInfo> GetCloudflareTraceViaSocks5Async(int socksPort)
        {
            return Task.Run(delegate
            {
                return GetCloudflareTraceViaSocks5(socksPort);
            });
        }

        internal static TraceInfo GetCloudflareTraceViaSocks5(int socksPort)
        {
            TraceInfo info = new TraceInfo();
            Process p = null;
            try
            {
                // Usar curl.exe nativo do Windows para HTTPS sobre SOCKS5h sem complicar TLS
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "curl.exe";
                psi.Arguments = "-sS --max-time 6 -x socks5h://127.0.0.1:" + socksPort + " https://1.1.1.1/cdn-cgi/trace";
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                p = Process.Start(psi);
                if (p != null)
                {
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev) { };
                    p.BeginErrorReadLine();
                    string text = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(7000))
                    {
                        try { p.Kill(); } catch { }
                    }
                    Match m;
                    m = Regex.Match(text, @"(?m)^ip=(.+)$");
                    if (m.Success) info.Ip = m.Groups[1].Value.Trim();
                    m = Regex.Match(text, @"(?m)^colo=(.+)$");
                    if (m.Success) info.Colo = m.Groups[1].Value.Trim();
                    m = Regex.Match(text, @"(?m)^warp=(.+)$");
                    if (m.Success) info.WarpOn = string.Equals(m.Groups[1].Value.Trim(), "on", StringComparison.OrdinalIgnoreCase);
                    info.Ok = !string.IsNullOrEmpty(info.Ip) && info.Ip != "-";
                }
            }
            catch { }
            finally
            {
                if (p != null) { try { p.Dispose(); } catch { } }
            }
            return info;
        }

        internal static double MeasureKeepAliveCurlRtt(string url, string proxyUrl, int samples, out double jitter)
        {
            jitter = 0;
            Process p = null;
            try
            {
                int total = samples + 1; // +1 warmup
                int maxTimeSec = samples <= 2 ? 6 : 8;
                StringBuilder args = new StringBuilder();
                args.Append("-sS --max-time ").Append(maxTimeSec).Append(" -w \"%{time_pretransfer}|%{time_starttransfer}|%{http_code}\\n\" ");
                if (!string.IsNullOrEmpty(proxyUrl))
                {
                    args.Append("-x ").Append(proxyUrl).Append(" ");
                }
                for (int i = 0; i < total; i++)
                {
                    args.Append("-o NUL ").Append(url).Append(" ");
                }

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "curl.exe";
                psi.Arguments = args.ToString();
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                p = Process.Start(psi);
                if (p == null) return -1;
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev) { };
                p.BeginErrorReadLine();
                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(25000))
                {
                    try { p.Kill(); } catch { }
                }

                List<double> rtts = new List<double>();
                string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = Regex.Match(lines[i], @"^(\d+[.,]\d+)\|(\d+[.,]\d+)\|(\d+)$");
                    if (m.Success)
                    {
                        int code = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                        if (code > 0)
                        {
                            double pre = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                            double st = double.Parse(m.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                            rtts.Add(Math.Round((st - pre) * 1000.0, 1));
                        }
                    }
                }

                if (rtts.Count <= 1) return rtts.Count == 1 ? rtts[0] : -1;
                List<double> steady = rtts.GetRange(1, rtts.Count - 1);
                double sum = 0;
                for (int i = 0; i < steady.Count; i++) sum += steady[i];
                double avg = Math.Round(sum / steady.Count, 1);

                if (steady.Count > 1)
                {
                    double jSum = 0;
                    for (int i = 1; i < steady.Count; i++) jSum += Math.Abs(steady[i] - steady[i - 1]);
                    jitter = Math.Round(jSum / (steady.Count - 1), 1);
                }
                return avg;
            }
            catch
            {
                return -1;
            }
            finally
            {
                if (p != null) { try { p.Dispose(); } catch { } }
            }
        }

        internal static string BuildMihomoYaml(int port, string epHost, string epPort, string addrV4, string privKey, string pubKey)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("mixed-port: " + port);
            sb.AppendLine("allow-lan: false");
            sb.AppendLine("mode: rule");
            sb.AppendLine("log-level: warning");
            sb.AppendLine("ipv6: false");
            sb.AppendLine("proxies:");
            sb.AppendLine("  - name: \"LAGFREE-WARP\"");
            sb.AppendLine("    type: wireguard");
            sb.AppendLine("    server: " + epHost);
            sb.AppendLine("    port: " + epPort);
            sb.AppendLine("    ip: " + addrV4);
            sb.AppendLine("    private-key: \"" + privKey + "\"");
            sb.AppendLine("    public-key: \"" + pubKey + "\"");
            sb.AppendLine("    udp: true");
            sb.AppendLine("    mtu: 1280");
            sb.AppendLine("    remote-dns-resolve: true");
            sb.AppendLine("    dns: [1.1.1.1, 1.0.0.1]");
            sb.AppendLine("rules:");
            sb.AppendLine("  - MATCH,LAGFREE-WARP");
            return sb.ToString();
        }

        internal static int FindFreeLocalPort(int preferredPort)
        {
            TcpListener preferred = null;
            try
            {
                preferred = new TcpListener(IPAddress.Loopback, preferredPort);
                preferred.Start();
                return preferredPort;
            }
            catch
            {
                TcpListener fallback = null;
                try
                {
                    fallback = new TcpListener(IPAddress.Loopback, 0);
                    fallback.Start();
                    return ((IPEndPoint)fallback.LocalEndpoint).Port;
                }
                finally
                {
                    if (fallback != null)
                    {
                        try { fallback.Stop(); } catch { }
                    }
                }
            }
            finally
            {
                if (preferred != null)
                {
                    try { preferred.Stop(); } catch { }
                }
            }
        }

        public static Task<OffVsOnResult> RunOffVsOnBenchmarkAsync(string baseDir, string confPath, RegionTarget region, int samples, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                OffVsOnResult res = new OffVsOnResult();
                res.RegionName = region.Name;
                string configsDir = Path.Combine(baseDir, "configs");
                List<string> active = GetActiveLagFreeTunnels(configsDir);
                if (active.Count > 0)
                {
                    res.Error = "Desative o túnel WireGuard atual antes de rodar o comparativo OFF vs ON.";
                    return res;
                }

                string mihomoExe = Path.Combine(baseDir, @"Netch\bin\mihomo.exe");
                if (!File.Exists(mihomoExe))
                {
                    res.Error = "mihomo.exe não encontrado em Netch\\bin\\.";
                    return res;
                }

                string privKey, addrV4, pubKey, epHost, epPort;
                if (!ExtractConfValues(confPath, out privKey, out addrV4, out pubKey, out epHost, out epPort))
                {
                    res.Error = "Não foi possível ler as chaves WireGuard do arquivo .conf.";
                    return res;
                }
                res.Endpoint = epHost + ":" + epPort;

                string tmpYaml = Path.Combine(configsDir, "_ui_bench_tmp.yaml");
                int testPort = FindFreeLocalPort(17895);
                string probeUrl = "https://dynamodb." + region.Id + ".amazonaws.com/";
                Process mihomoProc = null;
                StringBuilder errBuf = new StringBuilder();

                try
                {
                    if (onProgress != null) onProgress("Medindo rota DIRETA (sem LAGFREE) para " + region.ShortName + "...");
                    double offJit;
                    double offAvg = MeasureKeepAliveCurlRtt(probeUrl, null, samples, out offJit);
                    if (offAvg <= 0)
                    {
                        res.Error = "Falha ao medir rota direta para " + region.Name + ".";
                        return res;
                    }
                    res.OffAvgMs = offAvg;
                    res.OffJitterMs = offJit;

                    if (onProgress != null) onProgress("Subindo túnel WireGuard temporário (" + res.Endpoint + ")...");
                    string yaml = BuildMihomoYaml(testPort, epHost, epPort, addrV4, privKey, pubKey);
                    File.WriteAllText(tmpYaml, yaml, new UTF8Encoding(false));

                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = mihomoExe;
                    psi.Arguments = "-f \"" + tmpYaml + "\"";
                    psi.UseShellExecute = false;
                    psi.RedirectStandardError = true;
                    psi.CreateNoWindow = true;
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                    mihomoProc = Process.Start(psi);
                    if (mihomoProc != null)
                    {
                        mihomoProc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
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
                        mihomoProc.BeginErrorReadLine();
                    }
                    Thread.Sleep(1500);

                    if (mihomoProc == null || mihomoProc.HasExited)
                    {
                        string stderr;
                        lock (errBuf) { stderr = errBuf.ToString().Trim(); }
                        int code = mihomoProc != null ? mihomoProc.ExitCode : -1;
                        res.Error = string.IsNullOrEmpty(stderr)
                            ? "mihomo.exe encerrou inesperadamente (código " + code + ")."
                            : "mihomo.exe falhou (código " + code + "): " + stderr.Replace("\r", " ").Replace("\n", " ");
                        return res;
                    }

                    TraceInfo tr = GetCloudflareTraceViaSocks5(testPort);
                    res.WarpVerified = tr.WarpOn;

                    if (onProgress != null) onProgress("Medindo rota COM LAGFREE (WARP " + res.Endpoint + ")...");
                    // Validar conectividade SOCKS5 nativa tambem (smoke test requirement)
                    double s5 = MeasureSocks5Rtt("127.0.0.1", testPort, region.ProbeHost, region.ProbePort, 4000);
                    double onJit;
                    double onAvg = MeasureKeepAliveCurlRtt(probeUrl, "socks5h://127.0.0.1:" + testPort, samples, out onJit);
                    if (onAvg <= 0 && s5 > 0)
                    {
                        onAvg = s5;
                        onJit = 0;
                    }
                    if (onAvg <= 0)
                    {
                        res.Error = "Falha ao medir rota através do túnel WARP.";
                        return res;
                    }
                    res.OnAvgMs = onAvg;
                    res.OnJitterMs = onJit;
                    res.DeltaMs = Math.Round(onAvg - offAvg, 1);
                }
                catch (Exception ex)
                {
                    res.Error = "Erro no benchmark: " + ex.Message;
                }
                finally
                {
                    if (mihomoProc != null)
                    {
                        try { if (!mihomoProc.HasExited) mihomoProc.Kill(); } catch { }
                        try { mihomoProc.Dispose(); } catch { }
                    }
                    try { if (File.Exists(tmpYaml)) File.Delete(tmpYaml); } catch { }
                }
                return res;
            });
        }

        public static Task<List<EndpointRankItem>> OptimizeBestEndpointAsync(string baseDir, string confPath, RegionTarget region, Action<string> onProgress)
        {
            return SmartRouter.BenchmarkAllServersForRegionAsync(baseDir, region, 3, onProgress);
        }

        public static HashSet<string> GetRunningProcessNames()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                Process[] procs = Process.GetProcesses();
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(procs[i].ProcessName))
                            names.Add(procs[i].ProcessName);
                    }
                    catch { }
                    finally
                    {
                        procs[i].Dispose();
                    }
                }
            }
            catch { }
            return names;
        }

        public static RunningGameNetInfo GetRunningGameNetworkInfo(string processName)
        {
            RunningGameNetInfo info = new RunningGameNetInfo();
            if (string.IsNullOrEmpty(processName)) return info;

            string clean = processName.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(0, clean.Length - 4);

            try
            {
                Process[] procs = Process.GetProcessesByName(clean);
                if (procs.Length == 0) return info;
                info.IsRunning = true;
                info.Pid = procs[0].Id;
                for (int i = 0; i < procs.Length; i++) procs[i].Dispose();

                // Read-only contagem geral de sockets ativos (sem hooks e sem ler memoria do jogo)
                IPGlobalProperties props = IPGlobalProperties.GetIPGlobalProperties();
                info.TcpConnections = props.GetActiveTcpConnections().Length;
                info.UdpEndpoints = props.GetActiveUdpListeners().Length;
            }
            catch { }
            return info;
        }

        public static List<GameEntry> ScanInstalledGames()
        {
            List<GameEntry> found = new List<GameEntry>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            List<string> roots = new List<string>();
            HashSet<string> rootSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Descobrir bibliotecas Steam customizadas via libraryfolders.vdf
            string[] vdfCandidates = new string[]
            {
                @"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf",
                @"C:\Program Files\Steam\steamapps\libraryfolders.vdf"
            };
            for (int v = 0; v < vdfCandidates.Length; v++)
            {
                if (!File.Exists(vdfCandidates[v])) continue;
                try
                {
                    string vdf = File.ReadAllText(vdfCandidates[v], Encoding.UTF8);
                    MatchCollection matches = Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                    for (int m = 0; m < matches.Count; m++)
                    {
                        string libPath = matches[m].Groups[1].Value.Replace("\\\\", "\\").Trim();
                        string common = Path.Combine(libPath, @"steamapps\common");
                        if (Directory.Exists(common) && rootSeen.Add(common))
                            roots.Add(common);
                    }
                }
                catch { }
            }

            DriveInfo[] drives = DriveInfo.GetDrives();
            for (int i = 0; i < drives.Length; i++)
            {
                try
                {
                    if (!drives[i].IsReady || drives[i].DriveType != DriveType.Fixed) continue;
                    string r = drives[i].RootDirectory.FullName;
                    string[] candidates = new string[]
                    {
                        Path.Combine(r, @"SteamLibrary\steamapps\common"),
                        Path.Combine(r, @"Program Files (x86)\Steam\steamapps\common"),
                        Path.Combine(r, @"Program Files\Epic Games"),
                        Path.Combine(r, @"Riot Games"),
                        Path.Combine(r, @"Program Files (x86)\Battle.net"),
                        Path.Combine(r, @"Program Files\EA Games"),
                        Path.Combine(r, @"Games")
                    };
                    for (int c = 0; c < candidates.Length; c++)
                    {
                        if (Directory.Exists(candidates[c]) && rootSeen.Add(candidates[c]))
                            roots.Add(candidates[c]);
                    }
                }
                catch { }
            }

            // Conhecidos
            TryAddKnown(found, seen, roots, "Arc Raiders", "ARC Raiders", @"PioneerGame\Binaries\Win64\PioneerGame.exe", "PioneerGame", "warp-arc-raiders-NA.conf", "us-east-1", "1808500", true);
            TryAddKnown(found, seen, roots, "Counter-Strike Global Offensive", "Counter-Strike 2", @"game\bin\win64\cs2.exe", "cs2", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "730", false);
            TryAddKnown(found, seen, roots, "PUBG", "PUBG: BATTLEGROUNDS", @"TslGame\Binaries\Win64\TslGame.exe", "TslGame", "warp-gaming-eua.conf", "sa-east-1", "578080", false);
            TryAddKnown(found, seen, roots, "Delta Force", "Delta Force", @"Game\DeltaForce\Binaries\Win64\DeltaForceClient-Win64-Shipping.exe", "DeltaForceClient-Win64-Shipping", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "2507950", false);
            TryAddKnown(found, seen, roots, "MarvelRivals", "Marvel Rivals", @"MarvelGame\Marvel\Binaries\Win64\Marvel-Win64-Shipping.exe", "Marvel-Win64-Shipping", "warp-gaming-eua.conf", "us-east-1", "2767030", false);
            TryAddKnown(found, seen, roots, "MIR4", "MIR4", @"MirMobile\Binaries\Win64\MirMobile-Win64-Shipping.exe", "MirMobile-Win64-Shipping", "warp-gaming-eua.conf", "us-east-1", "1623660", false);
            TryAddKnown(found, seen, roots, "VALORANT", "VALORANT", @"live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe", "VALORANT-Win64-Shipping", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "", false);
            TryAddKnown(found, seen, roots, "League of Legends", "League of Legends", @"Game\League of Legends.exe", "League of Legends", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "", false);
            TryAddKnown(found, seen, roots, "Fortnite", "Fortnite", @"FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", "FortniteClient-Win64-Shipping", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "", false);
            TryAddKnown(found, seen, roots, "Apex Legends", "Apex Legends", "r5apex.exe", "r5apex", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "1172470", false);
            TryAddKnown(found, seen, roots, "Rocket League", "Rocket League", @"Binaries\Win64\RocketLeague.exe", "RocketLeague", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "252950", false);
            TryAddKnown(found, seen, roots, "Tom Clancy's Rainbow Six Siege", "Rainbow Six Siege", "RainbowSix.exe", "RainbowSix", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "359550", false);
            TryAddKnown(found, seen, roots, "Overwatch", "Overwatch 2", @"_retail_\Overwatch.exe", "Overwatch", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "2357570", false);
            TryAddKnown(found, seen, roots, "Rust", "Rust", "RustClient.exe", "RustClient", "warp-gaming-ipv4-otimizado.conf", "sa-east-1", "252490", false);

            // Se nenhum jogo for detectado na maquina do amigo, adicionar perfil padrao editavel
            if (found.Count == 0)
            {
                GameEntry def = new GameEntry();
                def.Name = "ARC Raiders";
                def.ProcessName = "PioneerGame";
                def.ExePath = "";
                def.RouteFile = "warp-arc-raiders-NA.conf";
                def.RegionId = "us-east-1";
                def.SteamAppId = "1808500";
                def.AutoActivate = false;
                found.Add(def);
            }

            // Ordenar mantendo ARC Raiders em primeiro
            found.Sort(delegate(GameEntry a, GameEntry b)
            {
                bool aArc = a.Name.IndexOf("ARC Raiders", StringComparison.OrdinalIgnoreCase) >= 0;
                bool bArc = b.Name.IndexOf("ARC Raiders", StringComparison.OrdinalIgnoreCase) >= 0;
                if (aArc && !bArc) return -1;
                if (!aArc && bArc) return 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            return found;
        }

        private static void TryAddKnown(List<GameEntry> list, HashSet<string> seen, List<string> roots, string folderName, string displayName, string relExe, string procName, string routeFile, string regionId, string steamAppId, bool autoAct)
        {
            if (seen.Contains(displayName)) return;
            for (int i = 0; i < roots.Count; i++)
            {
                string dir = Path.Combine(roots[i], folderName);
                if (Directory.Exists(dir))
                {
                    string exe = Path.Combine(dir, relExe);
                    if (!File.Exists(exe))
                    {
                        // Tentar encontrar primeiro exe com o nome do processo
                        try
                        {
                            string[] exes = Directory.GetFiles(dir, procName + ".exe", SearchOption.AllDirectories);
                            if (exes.Length > 0) exe = exes[0];
                            else exe = "";
                        }
                        catch { exe = ""; }
                    }

                    GameEntry g = new GameEntry();
                    g.Name = displayName;
                    g.ProcessName = procName;
                    g.ExePath = exe;
                    g.RouteFile = routeFile;
                    g.RegionId = regionId;
                    g.SteamAppId = steamAppId;
                    g.AutoActivate = autoAct;
                    list.Add(g);
                    seen.Add(displayName);
                    return;
                }
            }
        }
    }
}
