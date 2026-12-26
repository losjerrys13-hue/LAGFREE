using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace LagFree
{
    public static class AppMeta
    {
        public const string Version = "1.1.0";
        public const string RepoOwner = "losjerrys13-hue";
        public const string RepoName = "LAGFREE";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/" + RepoOwner + "/" + RepoName + "/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases/latest";
    }

    public class UpdateCheckResult
    {
        public bool Ok { get; set; }
        public bool UpdateAvailable { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string TagName { get; set; }
        public string ReleaseName { get; set; }
        public string ReleaseNotes { get; set; }
        public string HtmlUrl { get; set; }
        public string ExeDownloadUrl { get; set; }
        public string SetupDownloadUrl { get; set; }
        public string SumsDownloadUrl { get; set; }
        public bool RequiresFullInstaller { get; set; }
        public string Error { get; set; }

        public UpdateCheckResult()
        {
            CurrentVersion = AppMeta.Version;
            LatestVersion = "";
            TagName = "";
            ReleaseName = "";
            ReleaseNotes = "";
            HtmlUrl = AppMeta.ReleasesPageUrl;
            ExeDownloadUrl = "";
            SetupDownloadUrl = "";
            SumsDownloadUrl = "";
            Error = "";
        }
    }

    public static class AutoUpdater
    {
        public static Version NormalizeVersion(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(1);
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            int plus = s.IndexOf('+');
            if (plus > 0) s = s.Substring(0, plus);
            s = s.Trim();
            if (string.IsNullOrEmpty(s)) return null;

            string[] parts = s.Split('.');
            if (parts.Length == 2) s = s + ".0";
            else if (parts.Length == 1) s = s + ".0.0";

            Version v;
            if (Version.TryParse(s, out v)) return v;
            return null;
        }

        public static bool IsNewerVersion(string latest, string current)
        {
            Version vLatest = NormalizeVersion(latest);
            Version vCurrent = NormalizeVersion(current);
            if (vLatest == null || vCurrent == null) return false;
            return vLatest > vCurrent;
        }

        public static Task<UpdateCheckResult> CheckForUpdateAsync()
        {
            return Task.Run(delegate
            {
                UpdateCheckResult res = new UpdateCheckResult();
                try
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(AppMeta.LatestReleaseApiUrl);
                    req.Method = "GET";
                    req.UserAgent = "LAGFREE/" + AppMeta.Version;
                    req.Accept = "application/vnd.github+json";
                    req.Timeout = 8000;
                    req.ReadWriteTimeout = 8000;

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream stream = resp.GetResponseStream())
                    using (StreamReader sr = new StreamReader(stream, Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                        if (root == null)
                        {
                            res.Error = "Resposta vazia da API do GitHub.";
                            return res;
                        }

                        res.TagName = GetStr(root, "tag_name");
                        res.ReleaseName = GetStr(root, "name");
                        res.ReleaseNotes = GetStr(root, "body");
                        string html = GetStr(root, "html_url");
                        if (!string.IsNullOrEmpty(html)) res.HtmlUrl = html;

                        Version vParsed = NormalizeVersion(res.TagName);
                        res.LatestVersion = vParsed != null ? vParsed.ToString() : res.TagName.TrimStart('v', 'V');
                        res.RequiresFullInstaller = !string.IsNullOrEmpty(res.ReleaseNotes)
                            && res.ReleaseNotes.IndexOf("[FULL-INSTALLER]", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (root.ContainsKey("assets") && root["assets"] is ArrayList)
                        {
                            ArrayList assets = (ArrayList)root["assets"];
                            for (int i = 0; i < assets.Count; i++)
                            {
                                Dictionary<string, object> a = assets[i] as Dictionary<string, object>;
                                if (a == null) continue;
                                string name = GetStr(a, "name");
                                string url = GetStr(a, "browser_download_url");
                                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;

                                if (string.Equals(name, "LAGFREE.exe", StringComparison.OrdinalIgnoreCase))
                                    res.ExeDownloadUrl = url;
                                else if (string.Equals(name, "LAGFREE-Setup.exe", StringComparison.OrdinalIgnoreCase))
                                    res.SetupDownloadUrl = url;
                                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                                    res.SumsDownloadUrl = url;
                            }
                        }

                        res.UpdateAvailable = IsNewerVersion(res.LatestVersion, AppMeta.Version);
                        res.Ok = true;
                    }
                }
                catch (WebException wex)
                {
                    res.Error = "Falha de rede ao consultar atualizações: " + wex.Message;
                }
                catch (Exception ex)
                {
                    res.Error = "Erro ao verificar atualização: " + ex.Message;
                }
                return res;
            });
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("X2"));
                return sb.ToString();
            }
        }

        public static string ParseExpectedSha256(string sumsContent, string fileName)
        {
            if (string.IsNullOrEmpty(sumsContent) || string.IsNullOrEmpty(fileName))
                return "";
            string[] lines = sumsContent.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                Match m = Regex.Match(lines[i].Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
                if (!m.Success) continue;
                string entryName = Path.GetFileName(m.Groups[2].Value.Trim());
                if (string.Equals(entryName, fileName, StringComparison.OrdinalIgnoreCase))
                    return m.Groups[1].Value.ToUpperInvariant();
            }
            return "";
        }

        public static string DownloadText(string url, int timeoutMs)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "LAGFREE/" + AppMeta.Version;
            req.AllowAutoRedirect = true;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream stream = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(stream, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        public static void DownloadFile(string url, string destPath, int timeoutMs)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "LAGFREE/" + AppMeta.Version;
            req.AllowAutoRedirect = true;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;

            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream stream = resp.GetResponseStream())
            using (FileStream fs = File.Create(destPath))
            {
                byte[] buf = new byte[65536];
                int read;
                while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    fs.Write(buf, 0, read);
                }
            }
        }

        public static Task<bool> DownloadAndVerifyAssetAsync(string assetUrl, string sumsUrl, string assetName, string destPath, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                if (string.IsNullOrEmpty(assetUrl))
                    throw new InvalidOperationException("URL do arquivo de atualização não encontrada na release.");
                if (string.IsNullOrEmpty(sumsUrl))
                    throw new InvalidOperationException("Release sem SHA256SUMS.txt. Atualização cancelada por segurança.");

                if (onProgress != null) onProgress("Baixando tabela de integridade SHA256SUMS.txt...");
                string sums = DownloadText(sumsUrl, 12000);
                string expected = ParseExpectedSha256(sums, assetName);
                if (string.IsNullOrEmpty(expected))
                    throw new InvalidOperationException("Hash SHA-256 de '" + assetName + "' não encontrado em SHA256SUMS.txt.");

                if (onProgress != null) onProgress("Baixando " + assetName + "...");
                DownloadFile(assetUrl, destPath, 120000);

                if (onProgress != null) onProgress("Verificando assinatura de integridade SHA-256...");
                string actual = ComputeFileSha256(destPath);
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
                    throw new InvalidOperationException("Falha na verificação SHA-256! Esperado: " + expected + " | Recebido: " + actual);
                }
                return true;
            });
        }

        public static bool CanWriteToDirectory(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
                string tmp = Path.Combine(dir, "_ota_write_test_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                File.WriteAllText(tmp, "ok");
                File.Delete(tmp);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static Task<string> ApplyUpdateAndRestartAsync(UpdateCheckResult info, Action<string> onProgress)
        {
            return Task.Run(delegate
            {
                if (info == null || !info.UpdateAvailable)
                    throw new InvalidOperationException("Nenhuma atualização disponível.");

                string exePath = Application.ExecutablePath;
                string exeDir = Path.GetDirectoryName(exePath);

                // 1) Fast OTA: substitui apenas LAGFREE.exe quando permitido
                if (!info.RequiresFullInstaller && !string.IsNullOrEmpty(info.ExeDownloadUrl) && CanWriteToDirectory(exeDir))
                {
                    string newPath = exePath + ".new";
                    string bakPath = exePath + ".bak";
                    DownloadAndVerifyAssetAsync(info.ExeDownloadUrl, info.SumsDownloadUrl, "LAGFREE.exe", newPath, onProgress).GetAwaiter().GetResult();

                    if (onProgress != null) onProgress("Aplicando atualização OTA e reiniciando...");
                    try { if (File.Exists(bakPath)) File.Delete(bakPath); } catch { }

                    File.Move(exePath, bakPath);
                    try
                    {
                        File.Move(newPath, exePath);
                    }
                    catch
                    {
                        try { if (File.Exists(bakPath) && !File.Exists(exePath)) File.Move(bakPath, exePath); } catch { }
                        throw;
                    }

                    Program.ReleaseSingletonMutex();
                    string args = NetworkEngine.IsAdministrator()
                        ? ("--restarting --no-elevate --updated-from " + AppMeta.Version)
                        : ("--restarting --updated-from " + AppMeta.Version);

                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = exePath;
                    psi.Arguments = args;
                    psi.WorkingDirectory = exeDir;
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return "FAST_OTA";
                }

                // 2) Fallback: baixa e executa o instalador completo LAGFREE-Setup.exe
                if (!string.IsNullOrEmpty(info.SetupDownloadUrl))
                {
                    string safeVer = Regex.Replace(info.LatestVersion ?? "latest", @"[^0-9A-Za-z._-]", "");
                    string setupPath = Path.Combine(Path.GetTempPath(), "LAGFREE-Setup-" + safeVer + ".exe");
                    DownloadAndVerifyAssetAsync(info.SetupDownloadUrl, info.SumsDownloadUrl, "LAGFREE-Setup.exe", setupPath, onProgress).GetAwaiter().GetResult();

                    if (onProgress != null) onProgress("Iniciando instalador oficial v" + info.LatestVersion + "...");
                    Program.ReleaseSingletonMutex();
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = setupPath;
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return "FULL_INSTALLER";
                }

                throw new InvalidOperationException("Nenhum arquivo instalável compatível encontrado na release.");
            });
        }

        public static void CleanupOldBackupExe(string exePath)
        {
            try
            {
                string bak = exePath + ".bak";
                if (File.Exists(bak)) File.Delete(bak);
            }
            catch { }
            try
            {
                string n = exePath + ".new";
                if (File.Exists(n)) File.Delete(n);
            }
            catch { }
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null) return v.ToString();
            return "";
        }
    }
}
