using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MP3StudioPro.Services
{
    public class VolumeAnalysisResult
    {
        public bool Success { get; set; }
        public double MaxVolumeDb { get; set; } = double.NaN;
        public double MeanVolumeDb { get; set; } = double.NaN;
        public string Summary { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    public static class VolumeService
    {
        private static string? _cachedFfmpeg;

        public static void ResetCache() => _cachedFfmpeg = null;

        public static string? FindFfmpeg()
        {
            string? custom = SettingsService.Current?.CustomFfmpegPath;
            if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom))
                return custom;

            if (!string.IsNullOrEmpty(_cachedFfmpeg) && File.Exists(_cachedFfmpeg))
                return _cachedFfmpeg;

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] candidates =
            {
                Path.Combine(SettingsService.ToolsBinDirectory, "ffmpeg.exe"),
                Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
                Path.Combine(AppContext.BaseDirectory, "bin", "ffmpeg.exe"),
                Path.Combine(userProfile, ".spotdl", "ffmpeg.exe"),
                Path.Combine(localAppData, "DescargadorMedios", "bin", "ffmpeg.exe"),
                @"C:\ProgramData\chocolatey\bin\ffmpeg.exe"
            };

            foreach (var c in candidates)
            {
                if (File.Exists(c))
                {
                    _cachedFfmpeg = c;
                    return c;
                }
            }

            string? inPath = ProcessHelper.FindExecutableInPath("ffmpeg.exe");
            if (!string.IsNullOrEmpty(inPath))
            {
                _cachedFfmpeg = inPath;
                return inPath;
            }

            return null;
        }

        public static async Task<VolumeAnalysisResult> AnalyzeVolumeAsync(string filePath)
        {
            string? ffmpeg = FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
            {
                return new VolumeAnalysisResult { Success = false, Error = "No se encontró el ejecutable FFmpeg para analizar audio." };
            }

            try
            {
                var res = await ProcessHelper.RunAsync(
                    ffmpeg,
                    new[] { "-i", filePath, "-af", "volumedetect", "-vn", "-sn", "-dn", "-f", "null", "NUL" },
                    timeoutMs: 30_000);

                if (res.TimedOut)
                    return new VolumeAnalysisResult { Success = false, Error = "Tiempo de espera agotado al analizar el volumen." };

                string stderr = res.StandardError;

                    // Extraer max_volume y mean_volume
                    // [Parsed_volumedetect_0 @ 0000021c37b8b700] max_volume: -0.0 dB
                    // [Parsed_volumedetect_0 @ 0000021c37b8b700] mean_volume: -14.2 dB
                    var maxMatch = Regex.Match(stderr, @"max_volume:\s*(-?[\d\.]+)\s*dB");
                    var meanMatch = Regex.Match(stderr, @"mean_volume:\s*(-?[\d\.]+)\s*dB");

                    double maxVol = double.NaN;
                    double meanVol = double.NaN;

                    if (maxMatch.Success && double.TryParse(maxMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double mx))
                        maxVol = mx;

                    if (meanMatch.Success && double.TryParse(meanMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double mn))
                        meanVol = mn;

                    if (!double.IsNaN(meanVol))
                    {
                        string summary = $"Media: {meanVol:F1} dB | Pico: {maxVol:F1} dB";
                        return new VolumeAnalysisResult
                        {
                            Success = true,
                            MaxVolumeDb = maxVol,
                            MeanVolumeDb = meanVol,
                            Summary = summary
                        };
                    }

                    return new VolumeAnalysisResult { Success = false, Error = "No se pudieron calcular las estadísticas de volumen." };
            }
            catch (Exception ex)
            {
                return new VolumeAnalysisResult { Success = false, Error = ex.Message };
            }
        }

        public static async Task<bool> NormalizeVolumeDirectAsync(string filePath, double targetMeanDb, bool useLoudnorm)
        {
            string? ffmpeg = FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg) || !System.IO.File.Exists(ffmpeg)) return false;

            return await Task.Run(async () =>
            {
                string tempOut = Path.Combine(Path.GetTempPath(), $"norm_{Guid.NewGuid():N}.mp3");

                try
                {
                    string filterArg;
                    if (useLoudnorm)
                    {
                        // EBU R128 loudness normalization con formato cultural invariante (punto decimal indispensable para FFmpeg)
                        string targetStr = targetMeanDb.ToString("F1", CultureInfo.InvariantCulture);
                        filterArg = $"loudnorm=I={targetStr}:LRA=11:TP=-1.5";
                    }
                    else
                    {
                        // Ganancia relativa calculada sobre la media actual
                        var analysis = await AnalyzeVolumeAsync(filePath);
                        if (!analysis.Success || double.IsNaN(analysis.MeanVolumeDb))
                        {
                            return false;
                        }

                        double gain = targetMeanDb - analysis.MeanVolumeDb;
                        // Evitar clipping excesivo si el pico subiría más allá de -0.2 dB
                        if (!double.IsNaN(analysis.MaxVolumeDb) && analysis.MaxVolumeDb + gain > -0.2)
                        {
                            gain = -0.2 - analysis.MaxVolumeDb;
                        }

                        filterArg = $"volume={gain.ToString("F1", CultureInfo.InvariantCulture)}dB";
                    }

                    // Detectar bitrate original del archivo para conservarlo y no inflar el tamaño
                    int originalBitrate = 0;
                    try
                    {
                        using var tagFile = TagLib.File.Create(filePath);
                        originalBitrate = tagFile.Properties?.AudioBitrate ?? 0;
                    }
                    catch { }

                    string bitrateVal = (originalBitrate >= 32 && originalBitrate <= 320)
                        ? $"{originalBitrate}k"
                        : "320k";

                    var res = await ProcessHelper.RunAsync(
                        ffmpeg,
                        new[] { "-y", "-i", filePath, "-vn", "-af", filterArg, "-c:a", "libmp3lame", "-b:a", bitrateVal, tempOut },
                        timeoutMs: 180_000);

                    if (!res.TimedOut && res.ExitCode == 0 && System.IO.File.Exists(tempOut) && new FileInfo(tempOut).Length > 1000)
                    {
                        // Preservar todas las etiquetas ID3v2.3, carátula y letras originales en el archivo normalizado
                        bool tagsCopied = false;
                        try
                        {
                            using var origFile = TagLib.File.Create(filePath);
                            using var normFile = TagLib.File.Create(tempOut);
                            if (origFile.Tag != null)
                            {
                                origFile.Tag.CopyTo(normFile.Tag, true);
                                normFile.Save();
                            }
                            tagsCopied = true;
                        }
                        catch { }

                        if (!tagsCopied)
                            return false;

                        // Reemplazar archivo original de forma segura con reintentos para evitar bloqueos transitorios
                        bool replaced = false;
                        for (int attempt = 0; attempt < 10; attempt++)
                        {
                            try
                            {
                                System.IO.File.Copy(tempOut, filePath, true);
                                replaced = true;
                                break;
                            }
                            catch
                            {
                                await Task.Delay(250);
                            }
                        }

                        if (replaced)
                        {
                            try { System.IO.File.Delete(tempOut); } catch { }
                            return true;
                        }
                    }
                }
                catch { }
                finally
                {
                    try { if (System.IO.File.Exists(tempOut)) System.IO.File.Delete(tempOut); } catch { }
                }

                return false;
            });
        }

        public static async Task<bool> ConvertBitrateAsync(string filePath, int targetBitrateKbps = 192)
        {
            string? ffmpeg = FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return false;

            return await Task.Run(async () =>
            {
                string tempOut = Path.Combine(Path.GetTempPath(), $"reenc_{Guid.NewGuid():N}.mp3");

                try
                {
                    var res = await ProcessHelper.RunAsync(
                        ffmpeg,
                        new[] { "-y", "-i", filePath, "-vn", "-c:a", "libmp3lame", "-b:a", $"{targetBitrateKbps}k", tempOut },
                        timeoutMs: 180_000);

                    if (!res.TimedOut && res.ExitCode == 0 && File.Exists(tempOut) && new FileInfo(tempOut).Length > 1000)
                    {
                        // Preservar todas las etiquetas ID3v2.3, carátula y letras originales
                        bool tagsCopied = false;
                        try
                        {
                            using var origFile = TagLib.File.Create(filePath);
                            using var newFile = TagLib.File.Create(tempOut);
                            if (origFile.Tag != null)
                            {
                                origFile.Tag.CopyTo(newFile.Tag, true);
                                newFile.Save();
                            }
                            tagsCopied = true;
                        }
                        catch { }

                        if (!tagsCopied)
                            return false;

                        // Reemplazar archivo original de forma segura con reintentos
                        bool replaced = false;
                        for (int attempt = 0; attempt < 10; attempt++)
                        {
                            try
                            {
                                File.Copy(tempOut, filePath, true);
                                replaced = true;
                                break;
                            }
                            catch
                            {
                                await Task.Delay(250);
                            }
                        }

                        if (replaced)
                        {
                            try { File.Delete(tempOut); } catch { }
                            return true;
                        }
                    }
                }
                catch { }
                finally
                {
                    try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
                }

                return false;
            });
        }
    }
}
