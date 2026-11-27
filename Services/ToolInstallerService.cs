using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MP3StudioPro.Services
{
    public static class ToolInstallerService
    {
        private static readonly HttpClient _httpClient = new()
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        static ToolInstallerService()
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MP3StudioPro/1.0");
        }

        private const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        private static readonly string[] FfmpegZipUrls =
        {
            "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
            "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
        };

        public static async Task<string> InstallYtDlpAsync(
            IProgress<(string Status, double Percent)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(SettingsService.ToolsBinDirectory);
            string destPath = Path.Combine(SettingsService.ToolsBinDirectory, "yt-dlp.exe");
            string tempPath = destPath + ".part";

            progress?.Report(("Conectando con GitHub para descargar yt-dlp...", 0));
            await DownloadFileWithProgressAsync(YtDlpUrl, tempPath, "Descargando yt-dlp.exe", progress, cancellationToken);

            File.Move(tempPath, destPath, overwrite: true);
            DownloadService.ResetCache();
            progress?.Report(("yt-dlp instalado correctamente.", 100));
            return destPath;
        }

        public static async Task<string> InstallFfmpegAsync(
            IProgress<(string Status, double Percent)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(SettingsService.ToolsBinDirectory);
            string destPath = Path.Combine(SettingsService.ToolsBinDirectory, "ffmpeg.exe");
            string tempZip = Path.Combine(Path.GetTempPath(), $"ffmpeg_dl_{Guid.NewGuid():N}.zip");

            try
            {
                Exception? lastError = null;
                bool downloaded = false;

                foreach (string url in FfmpegZipUrls)
                {
                    try
                    {
                        progress?.Report(("Descargando paquete oficial de FFmpeg (~85 MB)...", 0));
                        await DownloadFileWithProgressAsync(url, tempZip, "Descargando FFmpeg", progress, cancellationToken);
                        downloaded = true;
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                    }
                }

                if (!downloaded)
                    throw lastError ?? new InvalidOperationException("No se pudo descargar FFmpeg.");

                progress?.Report(("Extrayendo ffmpeg.exe...", 92));
                await Task.Run(() =>
                {
                    using var archive = ZipFile.OpenRead(tempZip);
                    var entry = archive.Entries.FirstOrDefault(e =>
                        e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));

                    if (entry == null)
                        throw new FileNotFoundException("El archivo descargado no contiene ffmpeg.exe.");

                    string tempExe = destPath + ".part";
                    entry.ExtractToFile(tempExe, overwrite: true);
                    File.Move(tempExe, destPath, overwrite: true);
                }, cancellationToken);

                VolumeService.ResetCache();
                progress?.Report(("FFmpeg instalado correctamente.", 100));
                return destPath;
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        private static async Task DownloadFileWithProgressAsync(
            string url,
            string destinationPath,
            string label,
            IProgress<(string Status, double Percent)>? progress,
            CancellationToken cancellationToken)
        {
            using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;
            var lastReport = DateTime.UtcNow;

            while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                totalRead += bytesRead;

                if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 120)
                {
                    lastReport = DateTime.UtcNow;
                    double mb = totalRead / (1024.0 * 1024.0);
                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        double pct = Math.Min(99.0, totalRead * 100.0 / totalBytes.Value);
                        double totalMb = totalBytes.Value / (1024.0 * 1024.0);
                        progress?.Report(($"{label}: {mb:F1} / {totalMb:F1} MB ({pct:F0}%)", pct));
                    }
                    else
                    {
                        progress?.Report(($"{label}: {mb:F1} MB...", 30));
                    }
                }
            }
        }
    }
}
