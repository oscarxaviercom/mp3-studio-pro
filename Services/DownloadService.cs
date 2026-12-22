using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MP3StudioPro.Services
{
    public class DownloadResult
    {
        public bool Success { get; set; }
        public string DownloadedFilePath { get; set; } = string.Empty;
        public string VideoTitle { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    public static class DownloadService
    {
        private static string? _cachedYtDlp;
        private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(5) };

        public static void ResetCache() => _cachedYtDlp = null;

        public static string? FindYtDlp()
        {
            string? custom = SettingsService.Current?.CustomYtDlpPath;
            if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom))
                return custom;

            if (!string.IsNullOrEmpty(_cachedYtDlp) && File.Exists(_cachedYtDlp))
                return _cachedYtDlp;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(SettingsService.ToolsBinDirectory, "yt-dlp.exe"),
                Path.Combine(baseDir, "yt-dlp.exe"),
                Path.Combine(baseDir, "bin", "yt-dlp.exe"),
                Path.Combine(localAppData, "DescargadorMedios", "bin", "yt-dlp.exe"),
                Path.Combine(localAppData, "Programs", "Python", "Python313", "Scripts", "yt-dlp.exe"),
                Path.Combine(localAppData, "Programs", "Python", "Python312", "Scripts", "yt-dlp.exe"),
                Path.Combine(localAppData, "Programs", "Python", "Python311", "Scripts", "yt-dlp.exe")
            };

            foreach (var c in candidates)
            {
                if (File.Exists(c))
                {
                    _cachedYtDlp = c;
                    return c;
                }
            }

            string? inPath = ProcessHelper.FindExecutableInPath("yt-dlp.exe");
            if (!string.IsNullOrEmpty(inPath))
            {
                _cachedYtDlp = inPath;
                return inPath;
            }

            return null;
        }

        public static async Task<(string Title, string Author)> GetVideoInfoFastAsync(string url)
        {
            string cleanUrl = url.Trim();
            // 1. Intentar con oEmbed de YouTube (muy rápido, ~100-200ms por HTTP)
            if (cleanUrl.Contains("youtube.com") || cleanUrl.Contains("youtu.be"))
            {
                try
                {
                    string oembedUrl = $"https://www.youtube.com/oEmbed?url={Uri.EscapeDataString(cleanUrl)}&format=json";
                    string json = await _httpClient.GetStringAsync(oembedUrl);
                    using var doc = JsonDocument.Parse(json);
                    string title = doc.RootElement.TryGetProperty("title", out var tProp) ? tProp.GetString() ?? "" : "";
                    string author = doc.RootElement.TryGetProperty("author_name", out var aProp) ? aProp.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        return (title, author);
                    }
                }
                catch { }
            }

            // 2. Si falla oEmbed, probar con yt-dlp --print "%(title)s"
            string? ytdlp = FindYtDlp();
            if (!string.IsNullOrEmpty(ytdlp) && File.Exists(ytdlp))
            {
                try
                {
                    var res = await ProcessHelper.RunAsync(
                        ytdlp,
                        new[] { "--print", "%(title)s", "--no-playlist", cleanUrl },
                        timeoutMs: 10_000);
                    string title = res.StandardOutput.Trim();
                    if (!res.TimedOut && !string.IsNullOrWhiteSpace(title))
                    {
                        return (title, "");
                    }
                }
                catch { }
            }

            return ("", "");
        }

        public static async Task<DownloadResult> DownloadAudioAsync(
            string url,
            string outputFolder,
            Action<string, double>? progressCallback = null,
            string? format = null,
            int? bitrateKbps = null)
        {
            string? ytdlp = FindYtDlp();
            if (string.IsNullOrEmpty(ytdlp) || !File.Exists(ytdlp))
            {
                return new DownloadResult { Success = false, Error = "No se encontró el motor de descarga yt-dlp." };
            }

            string? ffmpeg = VolumeService.FindFfmpeg();

            string targetFmt = (format ?? SettingsService.Current.DefaultConvertFormat ?? "mp3").Trim().TrimStart('.').ToLowerInvariant();
            if (targetFmt is not ("mp3" or "opus" or "m4a" or "aac" or "flac")) targetFmt = "mp3";
            int targetBr = bitrateKbps ?? SettingsService.Current.DefaultConvertBitrate;
            if (targetBr <= 0) targetBr = 192;

            if (!Directory.Exists(outputFolder))
            {
                Directory.CreateDirectory(outputFolder);
            }

            return await Task.Run(() =>
            {
                string downloadedPath = string.Empty;
                string videoTitle = string.Empty;

                try
                {
                    string outTemplate = Path.Combine(outputFolder, "%(title)s.%(ext)s");

                    var psi = new ProcessStartInfo
                    {
                        FileName = ytdlp,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    psi.ArgumentList.Add("-x");
                    psi.ArgumentList.Add("--audio-format");
                    psi.ArgumentList.Add(targetFmt);
                    psi.ArgumentList.Add("--audio-quality");
                    psi.ArgumentList.Add(targetFmt == "flac" ? "0" : $"{targetBr}K");
                    if (!string.IsNullOrEmpty(ffmpeg) && File.Exists(ffmpeg))
                    {
                        string? ffDir = Path.GetDirectoryName(ffmpeg);
                        if (!string.IsNullOrEmpty(ffDir))
                        {
                            psi.ArgumentList.Add("--ffmpeg-location");
                            psi.ArgumentList.Add(ffDir);
                        }
                    }
                    psi.ArgumentList.Add("--no-playlist");
                    psi.ArgumentList.Add("--newline");
                    psi.ArgumentList.Add("-o");
                    psi.ArgumentList.Add(outTemplate);
                    psi.ArgumentList.Add(url);

                    using var proc = Process.Start(psi);
                    if (proc == null) return new DownloadResult { Success = false, Error = "No se pudo iniciar el proceso de descarga." };

                    var stderrTask = proc.StandardError.ReadToEndAsync();

                    while (!proc.StandardOutput.EndOfStream)
                    {
                        string? line = proc.StandardOutput.ReadLine();
                        if (line == null) break;

                        // Parsear porcentaje
                        var pctMatch = Regex.Match(line, @"\[download\]\s+(\d+(?:\.\d+)?)%");
                        double pct = 0;
                        if (pctMatch.Success && double.TryParse(pctMatch.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double parsedPct))
                        {
                            pct = parsedPct;
                        }

                        // Parsear destino
                        var destMatch = Regex.Match(line, @"\[(?:download|ExtractAudio)\] Destination:\s*(.+)");
                        if (destMatch.Success)
                        {
                            downloadedPath = destMatch.Groups[1].Value.Trim();
                        }

                        progressCallback?.Invoke(line, pct);
                    }

                    bool exited = proc.WaitForExit(180_000);
                    if (!exited)
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                        return new DownloadResult { Success = false, Error = "Tiempo de espera agotado (3 min) al descargar el audio." };
                    }
                    string stderr = stderrTask.GetAwaiter().GetResult();

                    if (proc.ExitCode == 0)
                    {
                        // Si no capturamos la ruta exacta desde stdout, buscar el MP3 más reciente en la carpeta destino
                        if (string.IsNullOrEmpty(downloadedPath) || !File.Exists(downloadedPath))
                        {
                            var di = new DirectoryInfo(outputFolder);
                            var recent = di.GetFiles($"*.{targetFmt}")
                                .OrderByDescending(f => f.LastWriteTime)
                                .FirstOrDefault();

                            if (recent != null && (DateTime.Now - recent.LastWriteTime).TotalMinutes < 3)
                            {
                                downloadedPath = recent.FullName;
                            }
                        }

                        if (!string.IsNullOrEmpty(downloadedPath) && File.Exists(downloadedPath))
                        {
                            return new DownloadResult
                            {
                                Success = true,
                                DownloadedFilePath = downloadedPath,
                                VideoTitle = Path.GetFileNameWithoutExtension(downloadedPath)
                            };
                        }
                    }

                    return new DownloadResult
                    {
                        Success = false,
                        Error = !string.IsNullOrWhiteSpace(stderr) ? stderr : "La descarga finalizó pero no se generó el archivo MP3."
                    };
                }
                catch (Exception ex)
                {
                    return new DownloadResult { Success = false, Error = ex.Message };
                }
            });
        }

        public static string GetYtDlpVersion()
        {
            string? ytdlp = FindYtDlp();
            if (string.IsNullOrEmpty(ytdlp) || !File.Exists(ytdlp)) return "No instalado";

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ytdlp,
                    Arguments = "--version",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                };

                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    string ver = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit(5000);
                    return ver;
                }
            }
            catch { }
            return "Desconocida";
        }

        public static async Task<(bool Success, string Message)> UpdateYtDlpAsync()
        {
            var sb = new System.Text.StringBuilder();
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            // 1. Intentar actualizar mediante python -m pip install --upgrade yt-dlp
            string[] pythonCandidates =
            {
                Path.Combine(localAppData, @"Programs\Python\Python313\python.exe"),
                Path.Combine(localAppData, @"Programs\Python\Python312\python.exe"),
                Path.Combine(localAppData, @"Programs\Python\Python311\python.exe")
            };

            string? pythonPath = null;
            foreach (var p in pythonCandidates)
            {
                if (File.Exists(p)) { pythonPath = p; break; }
            }
            pythonPath ??= ProcessHelper.FindExecutableInPath("python.exe");

            if (!string.IsNullOrEmpty(pythonPath))
            {
                try
                {
                    var res = await ProcessHelper.RunAsync(
                        pythonPath,
                        new[] { "-m", "pip", "install", "--upgrade", "yt-dlp" },
                        timeoutMs: 120_000);

                    if (!res.TimedOut && res.ExitCode == 0)
                    {
                        return (true, "Motor yt-dlp actualizado con éxito a la última versión disponible mediante pip.");
                    }
                    sb.AppendLine(res.StandardError);
                }
                catch { }
            }

            // 2. Si falló pip o no hay python, intentar yt-dlp -U
            string? ytdlp = FindYtDlp();
            if (!string.IsNullOrEmpty(ytdlp) && File.Exists(ytdlp))
            {
                try
                {
                    var res = await ProcessHelper.RunAsync(ytdlp, new[] { "-U" }, timeoutMs: 120_000);
                    string outStr = res.StandardOutput;
                    if (!res.TimedOut && (res.ExitCode == 0 || outStr.Contains("is up to date") || outStr.Contains("Updated")))
                    {
                        return (true, $"Actualización completada:\n\n{outStr.Trim()}");
                    }
                    sb.AppendLine(res.StandardError);
                }
                catch { }
            }

            return (false, "No se pudo actualizar automáticamente. " + sb.ToString().Trim());
        }
    }
}
