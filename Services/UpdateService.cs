using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MP3StudioPro.Services
{
    public class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool UpdateAvailable { get; set; }
        public string CurrentVersion { get; set; } = "1.0.0";
        public string LatestVersion { get; set; } = string.Empty;
        public string ReleaseNotes { get; set; } = string.Empty;
        public string HtmlUrl { get; set; } = "https://github.com/oscarxaviercom/mp3-studio-pro/releases";
        public string? AssetDownloadUrl { get; set; }
        public string? AssetFileName { get; set; }
        public string? AssetSha256 { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public static class UpdateService
    {
        public const string GitHubRepo = "oscarxaviercom/mp3-studio-pro";
        private const string LatestReleaseApiUrl = $"https://api.github.com/repos/{GitHubRepo}/releases/latest";

        private static readonly HttpClient _httpClient = new()
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        static UpdateService()
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MP3StudioPro-Updater/1.0");
            _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        }

        public static Version GetCurrentVersion()
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? new Version(1, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
        {
            Version current = GetCurrentVersion();
            var result = new UpdateCheckResult
            {
                CurrentVersion = current.ToString(3)
            };

            try
            {
                using var response = await _httpClient.GetAsync(LatestReleaseApiUrl, cancellationToken);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    result.Success = true;
                    result.UpdateAvailable = false;
                    result.Message = "Aún no hay versiones publicadas en GitHub Releases.";
                    return result;
                }

                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string tagName = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "") : "";
                string cleanTag = tagName.Trim().TrimStart('v', 'V');
                string htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? (urlProp.GetString() ?? result.HtmlUrl) : result.HtmlUrl;
                string body = root.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "") : "";

                result.HtmlUrl = htmlUrl;
                result.ReleaseNotes = body;

                if (!Version.TryParse(cleanTag, out var latest))
                {
                    result.Success = false;
                    result.Message = $"Formato de versión no reconocido en GitHub: {tagName}";
                    return result;
                }

                var latestNorm = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
                result.LatestVersion = latestNorm.ToString(3);
                result.Success = true;

                if (latestNorm > current)
                {
                    result.UpdateAvailable = true;
                    result.Message = $"Nueva versión disponible: v{result.LatestVersion} (actual: v{result.CurrentVersion})";

                    if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                    {
                        string? exeUrl = null, exeName = null;
                        string? zipUrl = null, zipName = null;

                        foreach (var asset in assetsProp.EnumerateArray())
                        {
                            string name = asset.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? "") : "";
                            string dlUrl = asset.TryGetProperty("browser_download_url", out var dProp) ? (dProp.GetString() ?? "") : "";
                            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dlUrl)) continue;

                            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && zipUrl == null)
                            {
                                zipUrl = dlUrl;
                                zipName = name;
                                if (asset.TryGetProperty("digest", out var digProp))
                                {
                                    string dig = digProp.GetString() ?? "";
                                    if (dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                                        result.AssetSha256 = dig.Substring(7).Trim();
                                }
                            }
                            else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exeUrl == null)
                            {
                                exeUrl = dlUrl;
                                exeName = name;
                            }
                        }

                        // Preferir .zip (paquete completo) y si no, .exe directo
                        result.AssetDownloadUrl = zipUrl ?? exeUrl;
                        result.AssetFileName = zipName ?? exeName;
                    }
                }
                else
                {
                    result.UpdateAvailable = false;
                    result.Message = $"Ya tienes la última versión (v{result.CurrentVersion}).";
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"No se pudo comprobar actualizaciones: {ex.Message}";
            }

            return result;
        }

        public static async Task DownloadAndApplyUpdateAsync(
            UpdateCheckResult update,
            IProgress<(string Status, double Percent)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(update.AssetDownloadUrl) || string.IsNullOrEmpty(update.AssetFileName))
                throw new InvalidOperationException("El release de GitHub no contiene un archivo instalable (.zip o .exe).");

            string workDir = Path.Combine(Path.GetTempPath(), $"MP3StudioPro_Update_{Guid.NewGuid():N}");
            Directory.CreateDirectory(workDir);
            string downloadPath = Path.Combine(workDir, update.AssetFileName);

            using var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            dlClient.DefaultRequestHeaders.UserAgent.ParseAdd("MP3StudioPro-Updater/1.0");

            progress?.Report(("Descargando actualización...", 0));
            using (var response = await dlClient.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                long? totalBytes = response.Content.Headers.ContentLength;
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var fs = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int read;
                var lastReport = DateTime.UtcNow;

                while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    totalRead += read;

                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 120)
                    {
                        lastReport = DateTime.UtcNow;
                        double mb = totalRead / (1024.0 * 1024.0);
                        double pct = totalBytes.HasValue && totalBytes.Value > 0
                            ? Math.Min(95.0, totalRead * 100.0 / totalBytes.Value)
                            : 40;
                        progress?.Report(($"Descargando v{update.LatestVersion}: {mb:F1} MB ({pct:F0}%)", pct));
                    }
                }
            }

            string sourceDir = Path.Combine(workDir, "payload");
            Directory.CreateDirectory(sourceDir);

            if (downloadPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(update.AssetSha256))
                {
                    progress?.Report(("Verificando integridad SHA-256...", 95));
                    await using var hashStream = File.OpenRead(downloadPath);
                    byte[] hashBytes = await System.Security.Cryptography.SHA256.HashDataAsync(hashStream, cancellationToken);
                    string actualHash = Convert.ToHexString(hashBytes);
                    if (!string.Equals(actualHash, update.AssetSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        LogService.LogInfo("UpdateService", $"SHA-256 inválido (esperado {update.AssetSha256}, obtenido {actualHash})");
                        throw new InvalidDataException("La verificación SHA-256 de la actualización ha fallado. No se ha instalado nada.");
                    }
                }

                progress?.Report(("Extrayendo archivos de actualización...", 96));
                using (var checkZip = ZipFile.OpenRead(downloadPath))
                {
                    bool hasAppBinary = checkZip.Entries.Any(e =>
                        e.Name.Equals("MP3StudioPro.exe", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.Equals("MP3StudioPro.dll", StringComparison.OrdinalIgnoreCase));
                    if (!hasAppBinary)
                        throw new InvalidDataException("El ZIP de actualización no contiene MP3StudioPro.exe ni MP3StudioPro.dll.");
                }
                ZipFile.ExtractToDirectory(downloadPath, sourceDir, overwriteFiles: true);

                // Si el zip contiene una única subcarpeta raíz, usarla como origen
                var entries = Directory.GetFileSystemEntries(sourceDir);
                if (entries.Length == 1 && Directory.Exists(entries[0]))
                    sourceDir = entries[0];
            }
            else
            {
                string destExe = Path.Combine(sourceDir, "MP3StudioPro.exe");
                File.Copy(downloadPath, destExe, overwrite: true);
            }

            string appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string exePath = Environment.ProcessPath ?? Path.Combine(appDir, "MP3StudioPro.exe");
            int pid = Environment.ProcessId;

            string batPath = Path.Combine(workDir, "apply_update.bat");
            string batContent = $@"@echo off
setlocal
:waitloop
tasklist /FI ""PID eq {pid}"" 2>NUL | find /I ""{pid}"" >NUL
if ""%ERRORLEVEL%""==""0"" (
    timeout /t 1 /nobreak >NUL
    goto waitloop
)
xcopy /E /Y /I ""{sourceDir}\*"" ""{appDir}\"" >NUL
start """" ""{exePath}""
rd /s /q ""{workDir}""
";
            File.WriteAllText(batPath, batContent);

            progress?.Report(("Reiniciando para aplicar actualización...", 100));

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{batPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
    }
}
