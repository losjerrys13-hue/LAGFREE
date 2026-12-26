using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LagFreeSetup
{
    public class InstallOptions
    {
        public string InstallDir { get; set; }
        public bool CreateDesktopShortcut { get; set; }
        public bool CreateStartMenuShortcut { get; set; }
        public bool ProvisionWarpKeys { get; set; }
        public bool InstallWireGuard { get; set; }
        public bool LaunchAfterInstall { get; set; }

        public InstallOptions()
        {
            InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LAGFREE");
            CreateDesktopShortcut = true;
            CreateStartMenuShortcut = true;
            ProvisionWarpKeys = true;
            InstallWireGuard = false;
            LaunchAfterInstall = true;
        }
    }

    public static class InstallerEngine
    {
        public const string PayloadResourceName = "LagFreeSetup.payload.zip";
        public const string AppVersion = "1.1.0";
        private static readonly Regex PrivateKeyPattern = new Regex(@"PrivateKey\s*=\s*[A-Za-z0-9+/=]{32,}", RegexOptions.IgnoreCase);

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

        public static bool VerifyEmbeddedPackage(out string report)
        {
            StringBuilder sb = new StringBuilder();
            bool ok = true;
            try
            {
                sb.AppendLine("=== LAGFREE-Setup Package Verification ===");
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream resStream = asm.GetManifestResourceStream(PayloadResourceName))
                {
                    if (resStream == null)
                    {
                        sb.AppendLine("FAIL: Recurso embutido '" + PayloadResourceName + "' nao encontrado.");
                        report = sb.ToString();
                        return false;
                    }
                    sb.AppendLine("PayloadSizeBytes: " + resStream.Length);

                    using (ZipArchive zip = new ZipArchive(resStream, ZipArchiveMode.Read))
                    {
                        HashSet<string> entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        List<string> leaks = new List<string>();
                        bool keyLeak = false;

                        for (int i = 0; i < zip.Entries.Count; i++)
                        {
                            ZipArchiveEntry entry = zip.Entries[i];
                            string norm = entry.FullName.Replace('\\', '/');
                            entries.Add(norm);

                            string fn = Path.GetFileName(norm);
                            if (string.IsNullOrEmpty(fn)) continue;

                            if (string.Equals(fn, "wgcf-account.toml", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(fn, "wgcf-profile.conf", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(fn, "lagfree-config.json", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(fn, "route-cache.json", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(fn, "lagfree-error.log", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(fn, "_smoke_result.txt", StringComparison.OrdinalIgnoreCase)
                                || fn.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
                            {
                                leaks.Add(norm);
                            }

                            if (entry.Length > 0 && entry.Length < 1024 * 1024 && (fn.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || fn.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || fn.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || fn.EndsWith(".toml", StringComparison.OrdinalIgnoreCase) || fn.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)))
                            {
                                using (Stream es = entry.Open())
                                using (StreamReader sr = new StreamReader(es, Encoding.UTF8))
                                {
                                    string content = sr.ReadToEnd();
                                    if (PrivateKeyPattern.IsMatch(content))
                                        keyLeak = true;
                                }
                            }
                        }

                        string[] required = new string[]
                        {
                            "LAGFREE.exe",
                            "Netch/bin/mihomo.exe",
                            "Netch/bin/wintun.dll",
                            "wgcf/wgcf.exe",
                            "downloads/wireguard-installer.exe",
                            "configs/aws-us-east-1-cidrs.txt",
                            "GUIA-CONFIGURACAO.md",
                            "Uninstall-LAGFREE.ps1"
                        };

                        sb.AppendLine("TotalEntries: " + entries.Count);
                        for (int i = 0; i < required.Length; i++)
                        {
                            bool has = entries.Contains(required[i]);
                            sb.AppendLine(string.Format("  Required[{0}]: {1}", required[i], has ? "OK" : "MISSING"));
                            if (!has) ok = false;
                        }

                        sb.AppendLine("ForbiddenPrivateFilesCount: " + leaks.Count);
                        for (int i = 0; i < leaks.Count; i++) sb.AppendLine("  LEAK: " + leaks[i]);
                        sb.AppendLine("OwnerKeyLeakDetected: " + keyLeak);

                        if (leaks.Count > 0 || keyLeak) ok = false;
                    }
                }
            }
            catch (Exception ex)
            {
                ok = false;
                sb.AppendLine("EXCEPTION: " + ex.ToString());
            }

            sb.AppendLine("VERIFY_RESULT: " + (ok ? "PASS" : "FAIL"));
            report = sb.ToString();
            return ok;
        }

        public static Task RunInstallAsync(InstallOptions opts, Action<int, string> onProgress)
        {
            return Task.Run(delegate
            {
                string dir = opts.InstallDir.Trim().TrimEnd('\\');
                if (string.IsNullOrEmpty(dir))
                    throw new InvalidOperationException("Escolha uma pasta de instalação válida.");

                Report(onProgress, 5, "Preparando pasta de instalação: " + dir);
                StopRunningLagFreeInDir(dir);
                Directory.CreateDirectory(dir);
                Directory.CreateDirectory(Path.Combine(dir, "configs"));
                Directory.CreateDirectory(Path.Combine(dir, @"configs\servers"));

                Report(onProgress, 18, "Extraindo arquivos do LAGFREE...");
                ExtractPayload(dir, onProgress);

                Report(onProgress, 62, "Configurando permissões locais (Modo Monitor + Auto-Rota)...");
                GrantUsersModifyPermission(Path.Combine(dir, @"configs\servers"));
                GrantUsersModifyPermission(Path.Combine(dir, "configs"));
                GrantUsersModifyPermission(dir);

                if (opts.ProvisionWarpKeys)
                {
                    Report(onProgress, 72, "Gerando conta Cloudflare WARP gratuita e exclusiva para este PC...");
                    ProvisionWarpKeysAndConfs(dir, delegate(string m) { Report(onProgress, 78, m); });
                }

                if (opts.CreateDesktopShortcut)
                {
                    Report(onProgress, 88, "Criando atalho na Área de Trabalho...");
                    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                    if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop))
                        desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                    CreateShortcut(Path.Combine(desktop, "LAGFREE.lnk"), Path.Combine(dir, "LAGFREE.exe"), dir, "LAGFREE — Gaming Route Optimizer");
                }

                if (opts.CreateStartMenuShortcut)
                {
                    Report(onProgress, 92, "Criando atalho no Menu Iniciar...");
                    string programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "LAGFREE");
                    if (!Directory.Exists(programs)) Directory.CreateDirectory(programs);
                    CreateShortcut(Path.Combine(programs, "LAGFREE.lnk"), Path.Combine(dir, "LAGFREE.exe"), dir, "LAGFREE — Gaming Route Optimizer");
                    CreateShortcut(
                        Path.Combine(programs, "Desinstalar LAGFREE.lnk"),
                        "powershell.exe",
                        dir,
                        "Desinstalar o LAGFREE",
                        "-NoProfile -ExecutionPolicy Bypass -File \"" + Path.Combine(dir, "Uninstall-LAGFREE.ps1") + "\""
                    );
                }

                Report(onProgress, 96, "Registrando em Programas e Recursos do Windows...");
                RegisterUninstallEntry(dir);

                if (opts.InstallWireGuard)
                {
                    string wgInst = Path.Combine(dir, @"downloads\wireguard-installer.exe");
                    if (File.Exists(wgInst) && !File.Exists(@"C:\Program Files\WireGuard\wireguard.exe"))
                    {
                        Report(onProgress, 98, "Abrindo instalador oficial do WireGuard...");
                        try
                        {
                            ProcessStartInfo psi = new ProcessStartInfo();
                            psi.FileName = wgInst;
                            psi.UseShellExecute = true;
                            Process.Start(psi);
                        }
                        catch { }
                    }
                }

                Report(onProgress, 100, "Instalação concluída com sucesso!");
            });
        }

        public static bool RunIsolatedTestInstall(string targetDir, out string report)
        {
            StringBuilder sb = new StringBuilder();
            bool ok = true;
            try
            {
                sb.AppendLine("=== LAGFREE-Setup Isolated Test Install ===");
                sb.AppendLine("TargetDir: " + targetDir);
                if (Directory.Exists(targetDir))
                {
                    try { Directory.Delete(targetDir, true); } catch { }
                }
                Directory.CreateDirectory(targetDir);

                ExtractPayload(targetDir, null);
                sb.AppendLine("ExtractPayload: OK");

                ProvisionWarpKeysAndConfs(targetDir, delegate(string m) { sb.AppendLine("  " + m); });
                sb.AppendLine("ProvisionWarpKeys: OK");

                string profilePath = Path.Combine(targetDir, @"wgcf\wgcf-profile.conf");
                string profileTxt = File.Exists(profilePath) ? File.ReadAllText(profilePath, Encoding.UTF8) : "";
                bool uniqueKey = !string.IsNullOrEmpty(profileTxt) && PrivateKeyPattern.IsMatch(profileTxt);
                sb.AppendLine("GeneratedValidPrivateKey: " + uniqueKey);
                if (!uniqueKey) ok = false;

                string[] expectedConfs = new string[]
                {
                    "warp-arc-raiders-NA.conf",
                    "warp-arc-na-split.conf",
                    "warp-gaming-ipv4-otimizado.conf",
                    "warp-gaming-eua.conf",
                    "warp-gaming-dualstack.conf",
                    "warp-gaming-anycast-fallback.conf"
                };
                for (int i = 0; i < expectedConfs.Length; i++)
                {
                    string cp = Path.Combine(targetDir, @"configs\" + expectedConfs[i]);
                    bool ex = File.Exists(cp) && new FileInfo(cp).Length > 100;
                    sb.AppendLine(string.Format("  Conf[{0}]: {1}", expectedConfs[i], ex ? "OK" : "FAIL"));
                    if (!ex) ok = false;
                }
            }
            catch (Exception ex)
            {
                ok = false;
                sb.AppendLine("EXCEPTION: " + ex.ToString());
            }

            sb.AppendLine("TEST_INSTALL_RESULT: " + (ok ? "PASS" : "FAIL"));
            report = sb.ToString();
            try { File.WriteAllText(Path.Combine(targetDir, "_setup_test_result.txt"), report, new UTF8Encoding(false)); } catch { }
            return ok;
        }

        private static void Report(Action<int, string> cb, int pct, string msg)
        {
            if (cb != null) cb(pct, msg);
        }

        private static void StopRunningLagFreeInDir(string dir)
        {
            string[] names = new string[] { "LAGFREE", "mihomo" };
            for (int n = 0; n < names.Length; n++)
            {
                Process[] procs = Process.GetProcessesByName(names[n]);
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        string path = procs[i].MainModule != null ? procs[i].MainModule.FileName : "";
                        if (!string.IsNullOrEmpty(path) && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                        {
                            procs[i].Kill();
                            procs[i].WaitForExit(3000);
                        }
                    }
                    catch { }
                    finally
                    {
                        procs[i].Dispose();
                    }
                }
            }
        }

        private static void ExtractPayload(string targetDir, Action<int, string> onProgress)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream resStream = asm.GetManifestResourceStream(PayloadResourceName))
            {
                if (resStream == null)
                    throw new InvalidOperationException("Pacote embutido não encontrado no instalador.");

                using (ZipArchive zip = new ZipArchive(resStream, ZipArchiveMode.Read))
                {
                    int total = Math.Max(1, zip.Entries.Count);
                    for (int i = 0; i < zip.Entries.Count; i++)
                    {
                        ZipArchiveEntry entry = zip.Entries[i];
                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string destPath = Path.Combine(targetDir, rel);

                        // Protecao contra zip slip
                        string fullTarget = Path.GetFullPath(targetDir + Path.DirectorySeparatorChar);
                        string fullDest = Path.GetFullPath(destPath);
                        if (!fullDest.StartsWith(fullTarget, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            Directory.CreateDirectory(fullDest);
                            continue;
                        }

                        string parent = Path.GetDirectoryName(fullDest);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                        entry.ExtractToFile(fullDest, true);

                        if (onProgress != null && (i % 5 == 0 || i == total - 1))
                        {
                            int pct = 18 + (int)((i + 1) * 42.0 / total);
                            onProgress(pct, "Extraindo: " + entry.Name);
                        }
                    }
                }
            }
        }

        private static void GrantUsersModifyPermission(string folderPath)
        {
            try
            {
                if (!Directory.Exists(folderPath)) return;
                DirectorySecurity sec = Directory.GetAccessControl(folderPath);
                SecurityIdentifier usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
                sec.AddAccessRule(new FileSystemAccessRule(
                    usersSid,
                    FileSystemRights.Modify | FileSystemRights.Synchronize,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                Directory.SetAccessControl(folderPath, sec);
            }
            catch { }
        }

        private static void ProvisionWarpKeysAndConfs(string baseDir, Action<string> onLog)
        {
            string wgcfDir = Path.Combine(baseDir, "wgcf");
            string wgcfExe = Path.Combine(wgcfDir, "wgcf.exe");
            string accountPath = Path.Combine(wgcfDir, "wgcf-account.toml");
            string profilePath = Path.Combine(wgcfDir, "wgcf-profile.conf");
            string configsDir = Path.Combine(baseDir, "configs");

            if (!File.Exists(wgcfExe))
                throw new InvalidOperationException("wgcf.exe ausente no pacote.");

            Directory.CreateDirectory(configsDir);

            if (!File.Exists(accountPath))
            {
                if (onLog != null) onLog("Registrando dispositivo na Cloudflare WARP...");
                RunWgcf(wgcfExe, wgcfDir, "register --accept-tos");
            }
            else
            {
                if (onLog != null) onLog("Conta WARP local existente preservada.");
            }

            if (!File.Exists(profilePath))
            {
                if (onLog != null) onLog("Gerando chaves WireGuard exclusivas...");
                RunWgcf(wgcfExe, wgcfDir, "generate");
            }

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
                throw new InvalidOperationException("Perfil gerado pelo wgcf está incompleto.");

            string dnsV4 = "1.1.1.1, 1.0.0.1";
            string dnsDual = "1.1.1.1, 1.0.0.1, 2606:4700:4700::1111, 2606:4700:4700::1001";
            bool hasV6 = addrAll.Contains(":");
            UTF8Encoding enc = new UTF8Encoding(false);

            WriteConf(Path.Combine(configsDir, "warp-arc-raiders-NA.conf"), privKey, hasV6 ? addrAll : addrV4, hasV6 ? dnsDual : dnsV4, pubKey, hasV6 ? "0.0.0.0/0, ::/0" : "0.0.0.0/0", "188.114.99.1:2408", enc);
            WriteConf(Path.Combine(configsDir, "warp-gaming-ipv4-otimizado.conf"), privKey, addrV4, dnsV4, pubKey, "0.0.0.0/0", "162.159.195.1:908", enc);
            WriteConf(Path.Combine(configsDir, "warp-gaming-eua.conf"), privKey, addrV4, dnsV4, pubKey, "0.0.0.0/0", "188.114.99.2:2408", enc);
            WriteConf(Path.Combine(configsDir, "warp-gaming-dualstack.conf"), privKey, hasV6 ? addrAll : addrV4, hasV6 ? dnsDual : dnsV4, pubKey, hasV6 ? "0.0.0.0/0, ::/0" : "0.0.0.0/0", "162.159.195.1:908", enc);
            WriteConf(Path.Combine(configsDir, "warp-gaming-anycast-fallback.conf"), privKey, addrV4, dnsV4, pubKey, "0.0.0.0/0", "engage.cloudflareclient.com:2408", enc);

            string splitAllowed = "0.0.0.0/0";
            string cidrsPath = Path.Combine(configsDir, "aws-us-east-1-cidrs.txt");
            if (File.Exists(cidrsPath))
            {
                string cidrsTxt = File.ReadAllText(cidrsPath, Encoding.UTF8).Trim();
                if (!string.IsNullOrEmpty(cidrsTxt)) splitAllowed = cidrsTxt;
            }
            WriteConf(Path.Combine(configsDir, "warp-arc-na-split.conf"), privKey, addrV4, "", pubKey, splitAllowed, "188.114.99.1:2408", enc);
        }

        private static void WriteConf(string path, string privKey, string address, string dns, string pubKey, string allowedIps, string endpoint, UTF8Encoding enc)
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

        private static void RunWgcf(string wgcfExe, string workDir, string args)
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
                    throw new InvalidOperationException("Tempo esgotado em wgcf " + args + ".");
                }
                if (p.ExitCode != 0)
                {
                    string errTxt;
                    lock (errBuf) { errTxt = errBuf.ToString().Trim(); }
                    throw new InvalidOperationException("wgcf " + args + " falhou (código " + p.ExitCode + "): " + (string.IsNullOrEmpty(errTxt) ? stdOut.Trim() : errTxt));
                }
            }
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string workDir, string description)
        {
            CreateShortcut(shortcutPath, targetPath, workDir, description, "");
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string workDir, string description, string arguments)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                object lnk = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
                Type lnkType = lnk.GetType();
                lnkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { targetPath });
                lnkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workDir });
                lnkType.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { description });
                if (!string.IsNullOrEmpty(arguments))
                    lnkType.InvokeMember("Arguments", BindingFlags.SetProperty, null, lnk, new object[] { arguments });
                lnkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
            }
            catch { }
        }

        private static void RegisterUninstallEntry(string installDir)
        {
            try
            {
                string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\LAGFREE";
                using (RegistryKey key = Registry.LocalMachine.CreateSubKey(keyPath))
                {
                    if (key == null) return;
                    string exePath = Path.Combine(installDir, "LAGFREE.exe");
                    string uninstScript = Path.Combine(installDir, "Uninstall-LAGFREE.ps1");
                    key.SetValue("DisplayName", "LAGFREE — Gaming Route Optimizer");
                    key.SetValue("DisplayVersion", AppVersion);
                    key.SetValue("Publisher", "LAGFREE Open-Source");
                    key.SetValue("DisplayIcon", exePath);
                    key.SetValue("InstallLocation", installDir);
                    key.SetValue("UninstallString", "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"" + uninstScript + "\"");
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }

    static class SetupProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool skipElevate = false;
            bool verifyPkg = false;
            string testInstallDir = null;
            string previewPng = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.Equals(a, "--no-elevate", StringComparison.OrdinalIgnoreCase))
                        skipElevate = true;
                    else if (string.Equals(a, "--verify-package", StringComparison.OrdinalIgnoreCase))
                        verifyPkg = true;
                    else if (string.Equals(a, "--test-install", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        testInstallDir = args[++i];
                    else if (string.Equals(a, "--render-preview", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        previewPng = args[++i];
                }
            }

            if (verifyPkg)
            {
                string report;
                bool ok = InstallerEngine.VerifyEmbeddedPackage(out report);
                string outFile = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "_verify_package.txt");
                try { File.WriteAllText(outFile, report, new UTF8Encoding(false)); } catch { }
                return ok ? 0 : 2;
            }

            if (!string.IsNullOrEmpty(testInstallDir))
            {
                string report;
                bool ok = InstallerEngine.RunIsolatedTestInstall(testInstallDir, out report);
                return ok ? 0 : 2;
            }

            if (!string.IsNullOrEmpty(previewPng))
            {
                using (SetupForm sf = new SetupForm())
                {
                    sf.RenderPreview(previewPng);
                }
                return 0;
            }

            if (!InstallerEngine.IsAdministrator() && !skipElevate)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.Arguments = "--no-elevate";
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    Process.Start(psi);
                    return 0;
                }
                catch
                {
                    MessageBox.Show("É necessário aceitar a permissão de Administrador para instalar o LAGFREE.", "LAGFREE Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
            }

            Application.Run(new SetupForm());
            return 0;
        }
    }
}
