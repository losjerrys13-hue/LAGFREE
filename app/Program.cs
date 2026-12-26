using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LagFree
{
    static class Program
    {
        private const string SingletonMutexName = @"Local\LAGFREE_APP_SINGLETON";
        private static Mutex _singletonMutex;
        private static string _baseDirForLog = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        private static bool _suppressErrorDialogs = false;

        public static void ReleaseSingletonMutex()
        {
            Mutex m = _singletonMutex;
            _singletonMutex = null;
            if (m == null) return;
            try { m.ReleaseMutex(); } catch { }
            try { m.Dispose(); } catch { }
        }

        public static bool TryAcquireSingleton(int waitMs)
        {
            return TryAcquireSingleton(SingletonMutexName, waitMs);
        }

        private static bool TryAcquireSingleton(string mutexName, int waitMs)
        {
            if (_singletonMutex != null) return true;
            Mutex mutex = null;
            try
            {
                MutexSecurity sec = new MutexSecurity();
                SecurityIdentifier usersSid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
                sec.AddAccessRule(new MutexAccessRule(usersSid, MutexRights.FullControl, AccessControlType.Allow));
                bool createdNew;
                mutex = new Mutex(false, mutexName, out createdNew, sec);

                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(waitMs, false);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (acquired)
                {
                    _singletonMutex = mutex;
                    return true;
                }

                mutex.Dispose();
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                if (mutex != null) { try { mutex.Dispose(); } catch { } }
                return false;
            }
            catch
            {
                if (mutex != null) { try { mutex.Dispose(); } catch { } }
                return false;
            }
        }

        public static void LogErrorToFile(string context, Exception ex)
        {
            try
            {
                string logDir = Path.Combine(_baseDirForLog, "configs");
                Directory.CreateDirectory(logDir);
                string logPath = Path.Combine(logDir, "lagfree-error.log");
                StringBuilder entry = new StringBuilder();
                entry.AppendLine(string.Format("[{0}] {1}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), context));
                if (ex != null) entry.AppendLine(ex.ToString());
                entry.AppendLine(new string('-', 60));
                File.AppendAllText(logPath, entry.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        [STAThread]
        static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            try { Directory.CreateDirectory(Path.Combine(baseDir, "configs")); } catch { }
            _baseDirForLog = baseDir;
            AutoUpdater.CleanupOldBackupExe(Application.ExecutablePath);

            bool isSmoke = false;
            bool isPreview = false;
            bool isCheckUpdate = false;
            bool skipElevate = false;
            bool isRestarting = false;
            string updatedFrom = "";
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--smoke-test", StringComparison.OrdinalIgnoreCase))
                        isSmoke = true;
                    if (string.Equals(args[i], "--render-preview", StringComparison.OrdinalIgnoreCase))
                        isPreview = true;
                    if (string.Equals(args[i], "--check-update", StringComparison.OrdinalIgnoreCase))
                        isCheckUpdate = true;
                    if (string.Equals(args[i], "--no-elevate", StringComparison.OrdinalIgnoreCase))
                        skipElevate = true;
                    if (string.Equals(args[i], "--restarting", StringComparison.OrdinalIgnoreCase))
                        isRestarting = true;
                    if (string.Equals(args[i], "--updated-from", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        updatedFrom = args[i + 1];
                        i++;
                    }
                }
            }

            _suppressErrorDialogs = isSmoke || isPreview || isCheckUpdate;
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                LogErrorToFile("UI ThreadException", e.Exception);
                if (!_suppressErrorDialogs)
                {
                    MessageBox.Show(
                        "Ocorreu um erro inesperado no LAGFREE. Detalhes salvos em configs\\lagfree-error.log.\n\n" +
                        (e.Exception != null ? e.Exception.Message : "Erro desconhecido."),
                        "LAGFREE — Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                LogErrorToFile("UnhandledException (IsTerminating=" + e.IsTerminating + ")", ex);
                if (!_suppressErrorDialogs)
                {
                    MessageBox.Show(
                        "Ocorreu um erro fatal no LAGFREE. Detalhes salvos em configs\\lagfree-error.log.\n\n" +
                        (ex != null ? ex.Message : "Erro desconhecido."),
                        "LAGFREE — Erro Fatal", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            if (isPreview)
            {
                string previewDir = Path.Combine(baseDir, @"app\_preview");
                Directory.CreateDirectory(previewDir);
                using (MainForm pf = new MainForm(baseDir))
                {
                    pf.RenderPreviewSnapshots(
                        Path.Combine(previewDir, "main.png"),
                        Path.Combine(previewDir, "overlay.png"));
                }
                return 0;
            }

            if (isCheckUpdate)
            {
                string outFile = Path.Combine(baseDir, @"configs\_update_check.txt");
                UpdateCheckResult ur = AutoUpdater.CheckForUpdateAsync().GetAwaiter().GetResult();
                StringBuilder usb = new StringBuilder();
                usb.AppendLine("=== LAGFREE OTA Check ===");
                usb.AppendLine("Ok: " + ur.Ok);
                usb.AppendLine("CurrentVersion: " + ur.CurrentVersion);
                usb.AppendLine("LatestVersion: " + ur.LatestVersion);
                usb.AppendLine("TagName: " + ur.TagName);
                usb.AppendLine("UpdateAvailable: " + ur.UpdateAvailable);
                usb.AppendLine("ExeDownloadUrl: " + ur.ExeDownloadUrl);
                usb.AppendLine("SetupDownloadUrl: " + ur.SetupDownloadUrl);
                usb.AppendLine("SumsDownloadUrl: " + ur.SumsDownloadUrl);
                usb.AppendLine("RequiresFullInstaller: " + ur.RequiresFullInstaller);
                if (!string.IsNullOrEmpty(ur.Error)) usb.AppendLine("Error: " + ur.Error);
                if (ur.Ok && !string.IsNullOrEmpty(ur.SumsDownloadUrl))
                {
                    try
                    {
                        string sumsTxt = AutoUpdater.DownloadText(ur.SumsDownloadUrl, 10000);
                        string expectedExeHash = AutoUpdater.ParseExpectedSha256(sumsTxt, "LAGFREE.exe");
                        string localExeHash = AutoUpdater.ComputeFileSha256(Application.ExecutablePath);
                        usb.AppendLine("RemoteExeSha256: " + expectedExeHash);
                        usb.AppendLine("LocalExeSha256: " + localExeHash);
                        usb.AppendLine("Sha256MatchLocalExe: " + string.Equals(expectedExeHash, localExeHash, StringComparison.OrdinalIgnoreCase));
                    }
                    catch (Exception ex)
                    {
                        usb.AppendLine("Sha256CheckError: " + ex.Message);
                    }
                }
                File.WriteAllText(outFile, usb.ToString(), new UTF8Encoding(false));
                return ur.Ok ? 0 : 2;
            }

            if (isSmoke)
            {
                return RunSmokeTest(baseDir);
            }

            // Tentar auto-elevacao UAC uma unica vez (a menos que --no-elevate seja passado)
            if (!NetworkEngine.IsAdministrator() && !skipElevate)
            {
                if (!TryAcquireSingleton(0))
                {
                    MessageBox.Show("O LAGFREE já está aberto (verifique a bandeja do sistema perto do relógio).", "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                // Liberar handle ANTES de iniciar o processo elevado para evitar colisao
                ReleaseSingletonMutex();
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.Arguments = "--no-elevate --restarting";
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    Process.Start(psi);
                    return 0;
                }
                catch
                {
                    // Usuario cancelou UAC -> continuar nesta instancia e readquirir mutex abaixo
                }
            }

            int waitMs = (isRestarting || skipElevate) ? 3000 : 0;
            if (!TryAcquireSingleton(waitMs))
            {
                MessageBox.Show("O LAGFREE já está aberto (verifique a bandeja do sistema perto do relógio).", "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            try
            {
                Application.Run(new MainForm(baseDir, updatedFrom));
                return 0;
            }
            finally
            {
                ReleaseSingletonMutex();
            }
        }

        private static int RunSmokeTest(string baseDir)
        {
            StringBuilder sb = new StringBuilder();
            string outPath = Path.Combine(baseDir, @"configs\_smoke_result.txt");
            try
            {
                sb.AppendLine("=== LAGFREE Smoke Test ===");
                sb.AppendLine("BaseDir: " + baseDir);
                sb.AppendLine("Admin: " + NetworkEngine.IsAdministrator());
                sb.AppendLine("WireGuardInstalled: " + NetworkEngine.IsWireGuardInstalled());

                string configsDir = Path.Combine(baseDir, "configs");
                List<RouteProfile> routes = Catalog.LoadRoutes(configsDir);
                sb.AppendLine("RoutesCount: " + routes.Count);

                // Validar TODOS os .conf contra regras rigidas do WireGuard (nome <= 32 chars, chaves, CIDRs)
                int badConfs = 0;
                if (Directory.Exists(configsDir))
                {
                    string[] confFiles = Directory.GetFiles(configsDir, "*.conf");
                    Array.Sort(confFiles, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < confFiles.Length; i++)
                    {
                        string cn = Path.GetFileNameWithoutExtension(confFiles[i]);
                        string err;
                        string ep = NetworkEngine.ReadEndpointFromConf(confFiles[i]);
                        if (NetworkEngine.ValidateConfForWireGuard(confFiles[i], out err))
                        {
                            sb.AppendLine(string.Format("  ConfCheck[{0}] (len={1}, ep={2}): OK", cn, cn.Length, ep));
                        }
                        else
                        {
                            badConfs++;
                            sb.AppendLine(string.Format("  ConfCheck[{0}] (len={1}, ep={2}): FAIL -> {3}", cn, cn.Length, ep, err));
                        }
                    }
                }
                sb.AppendLine("BadConfs: " + badConfs);

                // Testar ciclo do mutex singleton usando nome dedicado de teste (nao colide com app ja aberto)
                string smokeMutexName = @"Local\LAGFREE_SMOKE_TEST_" + Process.GetCurrentProcess().Id;
                bool m1 = TryAcquireSingleton(smokeMutexName, 0);
                ReleaseSingletonMutex();
                bool m2 = TryAcquireSingleton(smokeMutexName, 0);
                ReleaseSingletonMutex();
                bool mutexOk = m1 && m2;
                sb.AppendLine("MutexCycleOK: " + mutexOk);

                // Testar enumeracao leve de processos
                HashSet<string> procNames = NetworkEngine.GetRunningProcessNames();
                bool procsOk = procNames.Count > 0;
                sb.AppendLine("RunningProcsCount: " + procNames.Count);

                AppConfig cfg = ConfigStore.Load(baseDir);
                sb.AppendLine("ConfigGamesCount: " + cfg.Games.Count);
                for (int i = 0; i < cfg.Games.Count; i++)
                {
                    sb.AppendLine(string.Format("  Game[{0}]: {1} | Proc={2} | Route={3} | Region={4}",
                        i, cfg.Games[i].Name, cfg.Games[i].ProcessName, cfg.Games[i].RouteFile, cfg.Games[i].RegionId));
                }

                RegionTarget va = Catalog.FindRegion("us-east-1");
                double tcpMs = NetworkEngine.MeasureTcpRttAsync(va.ProbeHost, va.ProbePort, 3000).GetAwaiter().GetResult();
                sb.AppendLine("DirectTcpRtt_Virginia: " + tcpMs + " ms");

                string naConf = Path.Combine(configsDir, "warp-arc-raiders-NA.conf");
                OffVsOnResult benchFull = NetworkEngine.RunOffVsOnBenchmarkAsync(baseDir, naConf, va, 3, null).GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(benchFull.Error))
                {
                    sb.AppendLine("BenchFullError: " + benchFull.Error);
                }
                else
                {
                    sb.AppendLine(string.Format("BenchFullOK: OffAvgMs={0:0.0} | OnAvgMs={1:0.0} | DeltaMs={2:0.0} | WarpVerified={3}",
                        benchFull.OffAvgMs, benchFull.OnAvgMs, benchFull.DeltaMs, benchFull.WarpVerified));
                }

                string splitConf = Path.Combine(configsDir, "warp-arc-na-split.conf");
                OffVsOnResult benchSplit = NetworkEngine.RunOffVsOnBenchmarkAsync(baseDir, splitConf, va, 3, null).GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(benchSplit.Error))
                {
                    sb.AppendLine("BenchSplitError: " + benchSplit.Error);
                }
                else
                {
                    sb.AppendLine(string.Format("BenchSplitOK: OffAvgMs={0:0.0} | OnAvgMs={1:0.0} | DeltaMs={2:0.0} | WarpVerified={3}",
                        benchSplit.OffAvgMs, benchSplit.OnAvgMs, benchSplit.DeltaMs, benchSplit.WarpVerified));
                }

                // Testar MatchDetector (filtro IP, CIDR offline, tabela nativa, GeoIP real + baseline perf)
                IpFilterAndCidrHelper.EnsureSplitCidrsLoaded(configsDir);
                bool filterOk = IpFilterAndCidrHelper.IsIgnorableRemoteIp("192.168.1.1")
                    && IpFilterAndCidrHelper.IsIgnorableRemoteIp("172.16.0.2")
                    && IpFilterAndCidrHelper.IsIgnorableRemoteIp("188.114.96.1")
                    && !IpFilterAndCidrHelper.IsIgnorableRemoteIp("54.239.28.85");
                Stopwatch swCidr = Stopwatch.StartNew();
                bool cidrOfflineOk = IpFilterAndCidrHelper.IsAwsUsEast1Ipv4("54.82.12.34");
                for (int i = 0; i < 1000; i++) IpFilterAndCidrHelper.IsAwsUsEast1Ipv4("54.82.12.34");
                swCidr.Stop();
                sb.AppendLine(string.Format("MatchFilterOK: {0} | CidrOfflineUsEast1OK: {1} | Perf_Cidr1000LookupsMs: {2:0.00}", filterOk, cidrOfflineOk, swCidr.Elapsed.TotalMilliseconds));

                bool nativeTableOk = false;
                try
                {
                    HashSet<int> testPids = new HashSet<int>();
                    testPids.Add(Process.GetCurrentProcess().Id);
                    Process[] activeProcs = Process.GetProcessesByName("svchost");
                    if (activeProcs.Length == 0) activeProcs = Process.GetProcessesByName("steam");
                    for (int i = 0; i < activeProcs.Length; i++)
                    {
                        if (i < 5) testPids.Add(activeProcs[i].Id);
                        activeProcs[i].Dispose();
                    }
                    List<ObservedEndpoint> tmpTcp;
                    int tmpUdp;
                    Stopwatch swNat = Stopwatch.StartNew();
                    NativeIpTableReader.ReadForPids(testPids, out tmpTcp, out tmpUdp);
                    swNat.Stop();
                    nativeTableOk = true;
                    sb.AppendLine(string.Format("NativeIpTableOK: True (PIDs={0}, TCP={1}, UDP={2}, Perf_NativeIpTableMs={3:0.00})", testPids.Count, tmpTcp.Count, tmpUdp, swNat.Elapsed.TotalMilliseconds));
                }
                catch (Exception ex)
                {
                    sb.AppendLine("NativeIpTableOK: False -> " + ex.Message);
                }

                MatchDetector md = new MatchDetector(configsDir);
                ServerGeoInfo geoUs = md.ResolveServerGeoAsync("54.239.28.85").GetAwaiter().GetResult();
                ServerGeoInfo geoGcp = md.ResolveServerGeoAsync("34.85.254.101").GetAwaiter().GetResult();
                ServerGeoInfo geoBr = md.ResolveServerGeoAsync("18.228.0.1").GetAwaiter().GetResult();
                ServerGeoInfo geoEu = md.ResolveServerGeoAsync("3.120.0.1").GetAwaiter().GetResult();
                ServerGeoInfo geoLon = md.ResolveServerGeoAsync("3.8.0.1").GetAwaiter().GetResult();
                ServerGeoInfo geoJp = md.ResolveServerGeoAsync("13.112.0.1").GetAwaiter().GetResult();
                md.Dispose();
                bool regionsCountOk = Catalog.GetRegions().Count == 8;
                bool warpPoolOk = SmartRouter.CandidateEndpoints.Length == 21;
                bool geoOk = geoUs.Ok && geoUs.MappedRegionId == "us-east-1"
                    && geoGcp.Ok && geoGcp.MappedRegionId == "us-east-1"
                    && geoBr.Ok && geoBr.MappedRegionId == "sa-east-1"
                    && geoEu.Ok && geoEu.MappedRegionId == "eu-central-1"
                    && geoLon.Ok && geoLon.MappedRegionId == "eu-west-2"
                    && geoJp.Ok && geoJp.MappedRegionId == "ap-northeast-1";
                sb.AppendLine(string.Format("RegionsCountOK: {0} ({1}) | WarpPoolOK: {2} ({3})",
                    regionsCountOk, Catalog.GetRegions().Count, warpPoolOk, SmartRouter.CandidateEndpoints.Length));
                sb.AppendLine(string.Format("GeoCheckOK: {0} | US={1}({2}) | GCP_DC={3}({4}) | BR={5}({6}) | EU={7}({8}) | LON={9}({10}) | JP={11}({12})",
                    geoOk,
                    geoUs.MappedRegionId, geoUs.Source,
                    geoGcp.MappedRegionId, geoGcp.Source,
                    geoBr.MappedRegionId, geoBr.Source,
                    geoEu.MappedRegionId, geoEu.Source,
                    geoLon.MappedRegionId, geoLon.Source,
                    geoJp.MappedRegionId, geoJp.Source));

                // Testar SmartRouter (calibracao paralela das 8 regioes contra 21 WARP + ranking + cache + warp-auto-match.conf)
                Stopwatch swCalib = Stopwatch.StartNew();
                List<RegionRouteBenchmark> calib = SmartRouter.CalibrateAllRegionsAsync(baseDir, null).GetAwaiter().GetResult();
                swCalib.Stop();
                bool calibOk = calib.Count == 8;
                sb.AppendLine(string.Format("SmartCalibCount: {0} | Perf_CalibAllMs: {1:0}", calib.Count, swCalib.Elapsed.TotalMilliseconds));
                for (int i = 0; i < calib.Count; i++)
                {
                    RegionRouteBenchmark r = calib[i];
                    if (r.DirectAvgMs <= 0 || r.BestWarpAvgMs <= 0) calibOk = false;
                    sb.AppendLine(string.Format("  Calib[{0}]: Direct={1:0.0}ms(j={2:0.0}) | Best={3:0.0}ms(j={4:0.0}) via {5} | Delta={6:0.0}ms | UseTunnel={7} | {8}",
                        r.ShortName, r.DirectAvgMs, r.DirectJitterMs, r.BestWarpAvgMs, r.BestWarpJitterMs, SmartRouter.FormatServerDisplay(r.BestEndpoint), r.DeltaMs, r.UseTunnel, r.Reason));
                }
                bool cacheReloadOk = SmartRouter.IsCacheCompleteAndFresh(baseDir);
                sb.AppendLine("RouteCacheFreshOK: " + cacheReloadOk);

                Stopwatch swRank = Stopwatch.StartNew();
                List<EndpointRankItem> rankEu = NetworkEngine.OptimizeBestEndpointAsync(baseDir, naConf, Catalog.FindRegion("eu-central-1"), null).GetAwaiter().GetResult();
                swRank.Stop();
                bool rankOk = rankEu.Count >= 21 && rankEu[0].Ok;
                sb.AppendLine(string.Format("OptimizeRankOK: {0} | Count={1} | Best={2}({3:0.0}ms) | Perf_RankMs: {4:0}",
                    rankOk, rankEu.Count, rankEu.Count > 0 ? rankEu[0].Endpoint : "-", rankEu.Count > 0 ? rankEu[0].AvgMs : -1, swRank.Elapsed.TotalMilliseconds));

                // Testar descoberta e YAML de servidor customizado temporario em configs\servers\
                bool customServerOk = false;
                string serversDir = SmartRouter.GetCustomServersDir(baseDir);
                string tmpCustomPath = Path.Combine(serversDir, "_smoke_custom_srv.conf");
                bool serversDirExisted = Directory.Exists(serversDir);
                try
                {
                    Directory.CreateDirectory(serversDir);
                    File.Copy(naConf, tmpCustomPath, true);
                    NetworkEngine.UpdateEndpointInConf(tmpCustomPath, "162.159.195.1:908");
                    List<CustomServerEntry> loadedCustom = SmartRouter.LoadCustomServers(baseDir);
                    bool foundTmp = false;
                    for (int i = 0; i < loadedCustom.Count; i++)
                    {
                        if (string.Equals(loadedCustom[i].FileName, "_smoke_custom_srv.conf", StringComparison.OrdinalIgnoreCase))
                            foundTmp = true;
                    }
                    GameEntry customTestGame = cfg.Games.Count > 0 ? cfg.Games[0] : new GameEntry { Name = "ARC Raiders", ProcessName = "PioneerGame" };
                    string customYaml = PerAppTunnel.BuildPerAppYaml(baseDir, PerAppTunnel.BuildGameProcessRules(customTestGame), "CUSTOM:_smoke_custom_srv.conf", 19192, 19193, true);
                    string customValOut = "";
                    bool customYamlValid = customYaml.Contains("CUSTOM-smoke_custom_srv")
                        && PerAppTunnel.ValidateYamlWithMihomo(baseDir, customYaml, out customValOut);
                    customServerOk = foundTmp && customYamlValid;
                    sb.AppendLine(string.Format("CustomServerOK: {0} | LoadedCount={1} | YamlValid={2}", customServerOk, loadedCustom.Count, customYamlValid));
                    if (!customYamlValid) sb.AppendLine("  CustomYamlErr: " + customValOut.Replace("\r", " ").Replace("\n", " "));
                }
                catch (Exception ex)
                {
                    sb.AppendLine("CustomServerOK: False -> " + ex.Message);
                }
                finally
                {
                    try { if (File.Exists(tmpCustomPath)) File.Delete(tmpCustomPath); } catch { }
                    if (!serversDirExisted)
                    {
                        try { if (Directory.Exists(serversDir) && Directory.GetFiles(serversDir).Length == 0) Directory.Delete(serversDir); } catch { }
                    }
                }

                string splitEuPath = SmartRouter.WriteAutoMatchConf(baseDir, "188.114.96.1:2408", "3.120.15.42", "eu-central-1", true);
                string splitEuErr;
                bool splitEuOk = NetworkEngine.ValidateConfForWireGuard(splitEuPath, out splitEuErr)
                    && File.ReadAllText(splitEuPath).Contains("AllowedIPs = 3.120.0.0/16");

                string splitUsPath = SmartRouter.WriteAutoMatchConf(baseDir, "188.114.96.1:2408", "54.82.12.34", "us-east-1", true);
                string splitUsErr;
                bool splitUsOk = NetworkEngine.ValidateConfForWireGuard(splitUsPath, out splitUsErr)
                    && File.ReadAllText(splitUsPath).Contains("AllowedIPs = ");

                string autoConfPath = SmartRouter.WriteAutoMatchConf(baseDir, "188.114.96.1:2408");
                string autoConfErr;
                bool autoConfValid = NetworkEngine.ValidateConfForWireGuard(autoConfPath, out autoConfErr);
                List<RouteProfile> routesAfterAuto = Catalog.LoadRoutes(configsDir);
                bool autoConfHidden = true;
                for (int i = 0; i < routesAfterAuto.Count; i++)
                {
                    if (string.Equals(routesAfterAuto[i].FileName, SmartRouter.AutoMatchConfFileName, StringComparison.OrdinalIgnoreCase))
                        autoConfHidden = false;
                }
                sb.AppendLine(string.Format("AutoMatchConfOK: {0} | SplitEuOK: {1} | SplitUsOK: {2} | HiddenFromCatalog: {3} {4}",
                    autoConfValid, splitEuOk, splitUsOk, autoConfHidden, string.IsNullOrEmpty(autoConfErr) ? "" : ("-> " + autoConfErr)));

                // Testar PerAppTunnel (isolamento SOMENTE NO JOGO + validacao YAML TUN + hot-switch REST API)
                bool perAppDefaultOk = cfg.PerAppRoutingOnly;
                bool perAppAvail = PerAppTunnel.IsAvailable(baseDir);
                GameEntry testGame = cfg.Games.Count > 0 ? cfg.Games[0] : new GameEntry { Name = "ARC Raiders", ProcessName = "PioneerGame" };
                List<string> gameRules = PerAppTunnel.BuildGameProcessRules(testGame);
                string tunYaml = PerAppTunnel.BuildPerAppYaml(baseDir, gameRules, "188.114.96.1:2408", 19190, 19191, true);
                string tunValOut;
                bool tunYamlOk = PerAppTunnel.ValidateYamlWithMihomo(baseDir, tunYaml, out tunValOut);
                sb.AppendLine(string.Format("PerAppDefaultOK: {0} | PerAppAvail: {1} | TunYamlValidOK: {2} | Rules={3}",
                    perAppDefaultOk, perAppAvail, tunYamlOk, string.Join(",", gameRules.ToArray())));
                if (!tunYamlOk) sb.AppendLine("  TunYamlErr: " + tunValOut.Replace("\r", " ").Replace("\n", " "));

                bool perAppLiveOk = false;
                try
                {
                    PerAppTunnel.StartAsync(baseDir, testGame, "188.114.96.1:2408", false).GetAwaiter().GetResult();
                    Thread.Sleep(1200); // aguardar handshake WireGuard inicial em conta nova
                    TraceInfo winDirect = NetworkEngine.GetCloudflareTraceAsync().GetAwaiter().GetResult();
                    TraceInfo gameWarp1 = NetworkEngine.GetCloudflareTraceViaSocks5Async(PerAppTunnel.ProbePort).GetAwaiter().GetResult();
                    for (int retry = 0; retry < 3 && !gameWarp1.WarpOn; retry++)
                    {
                        Thread.Sleep(1200);
                        gameWarp1 = NetworkEngine.GetCloudflareTraceViaSocks5Async(PerAppTunnel.ProbePort).GetAwaiter().GetResult();
                    }
                    double realRtt = NetworkEngine.MeasureSocks5HttpRttAsync("127.0.0.1", PerAppTunnel.ProbePort, "dynamodb.us-east-1.amazonaws.com", 80, 4000).GetAwaiter().GetResult();
                    bool realRttOk = realRtt >= 50.0 && realRtt < 500.0;
                    bool swDirectOk = PerAppTunnel.SwitchEndpointAsync("DIRECT").GetAwaiter().GetResult();
                    string selAfterDirect = PerAppTunnel.GetSelectedProxy();
                    TraceInfo gameDirect = NetworkEngine.GetCloudflareTraceViaSocks5Async(PerAppTunnel.ProbePort).GetAwaiter().GetResult();
                    bool swWarp2Ok = PerAppTunnel.SwitchEndpointAsync("188.114.98.1:2408").GetAwaiter().GetResult();
                    string selAfterWarp2 = PerAppTunnel.GetSelectedProxy();
                    TraceInfo gameWarp2 = NetworkEngine.GetCloudflareTraceViaSocks5Async(PerAppTunnel.ProbePort).GetAwaiter().GetResult();
                    if (!gameWarp2.WarpOn)
                    {
                        Thread.Sleep(1000);
                        gameWarp2 = NetworkEngine.GetCloudflareTraceViaSocks5Async(PerAppTunnel.ProbePort).GetAwaiter().GetResult();
                    }
                    PerAppTunnel.Stop();

                    bool cleanFiles = !File.Exists(Path.Combine(configsDir, "_perapp_active.yaml"))
                        && !File.Exists(Path.Combine(configsDir, "_perapp_state.json"));
                    perAppLiveOk = winDirect.Ok && !winDirect.WarpOn
                        && gameWarp1.Ok && gameWarp1.WarpOn
                        && realRttOk
                        && swDirectOk && selAfterDirect == "DIRECT" && gameDirect.Ok && !gameDirect.WarpOn
                        && swWarp2Ok && selAfterWarp2 == "WARP-188.114.98.1:2408" && gameWarp2.Ok && gameWarp2.WarpOn
                        && cleanFiles;
                    sb.AppendLine(string.Format("PerAppLiveOK: {0} | RealRttMs={1:0.0} | WinWarp={2} | Game1Warp={3} | AfterDirect={4}(warp={5}) | AfterWarp2={6}(warp={7}) | CleanFiles={8}",
                        perAppLiveOk, realRtt, winDirect.WarpOn, gameWarp1.WarpOn, selAfterDirect, gameDirect.WarpOn, selAfterWarp2, gameWarp2.WarpOn, cleanFiles));
                }
                catch (Exception ex)
                {
                    PerAppTunnel.Stop();
                    sb.AppendLine("PerAppLiveOK: False -> " + ex.Message);
                }

                // Instanciar e descartar OverlayForm e MainForm sem exibir loop infinito
                OverlayForm ov = new OverlayForm();
                ov.UpdateTelemetry("ARC Raiders", "NA-VA", true, false, 120.5, 0.8, 0, "AUTO");
                IntPtr ovH = ov.Handle;
                ov.Dispose();
                sb.AppendLine("OverlayFormOK: " + (ovH != IntPtr.Zero));

                Stopwatch swMf = Stopwatch.StartNew();
                MainForm mf = new MainForm(baseDir);
                IntPtr mfH = mf.Handle;
                swMf.Stop();
                mf.Dispose();
                sb.AppendLine(string.Format("MainFormOK: {0} | Perf_MainFormInitMs: {1:0.00}", (mfH != IntPtr.Zero), swMf.Elapsed.TotalMilliseconds));

                bool otaVerOk = AutoUpdater.IsNewerVersion("1.2.0", "1.1.0")
                    && !AutoUpdater.IsNewerVersion("1.1.0", "1.1.0")
                    && !AutoUpdater.IsNewerVersion("1.0.9", "1.1.0");
                string localHash = AutoUpdater.ComputeFileSha256(Application.ExecutablePath);
                string fakeSums = localHash + "  LAGFREE.exe\n" + new string('A', 64) + "  LAGFREE-Setup.exe\n";
                bool otaHashOk = localHash.Length == 64
                    && string.Equals(AutoUpdater.ParseExpectedSha256(fakeSums, "LAGFREE.exe"), localHash, StringComparison.OrdinalIgnoreCase);
                bool otaSelfTestOk = otaVerOk && otaHashOk;
                sb.AppendLine(string.Format("OtaSelfTestOK: {0} | Version={1} | HashLen={2}", otaSelfTestOk, AppMeta.Version, localHash.Length));

                bool passed = routes.Count >= 6
                    && badConfs == 0
                    && mutexOk
                    && procsOk
                    && cfg.Games.Count >= 1
                    && tcpMs > 0
                    && string.IsNullOrEmpty(benchFull.Error) && benchFull.OffAvgMs > 0 && benchFull.OnAvgMs > 0
                    && string.IsNullOrEmpty(benchSplit.Error) && benchSplit.OffAvgMs > 0 && benchSplit.OnAvgMs > 0
                    && filterOk && cidrOfflineOk && nativeTableOk && regionsCountOk && warpPoolOk && geoOk
                    && calibOk && cacheReloadOk && rankOk && customServerOk && autoConfValid && splitEuOk && splitUsOk && autoConfHidden
                    && perAppDefaultOk && perAppAvail && tunYamlOk && perAppLiveOk && otaSelfTestOk;
                sb.AppendLine("SMOKE_RESULT: " + (passed ? "PASS" : "FAIL"));
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
                return passed ? 0 : 2;
            }
            catch (Exception ex)
            {
                sb.AppendLine("EXCEPTION: " + ex.ToString());
                sb.AppendLine("SMOKE_RESULT: FAIL");
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
                return 1;
            }
        }
    }
}
