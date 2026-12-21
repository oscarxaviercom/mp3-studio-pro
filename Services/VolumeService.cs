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

        public static async Task<VolumeAnalysisResult> AnalyzeVolumeAsync(
            string filePath,
            System.Threading.CancellationToken cancellationToken = default)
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
                    timeoutMs: 30_000,
                    cancellationToken: cancellationToken);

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

        public record ConvertAudioResult(bool Success, string OutputPath, int ActualBitrateKbps, string? Error = null);

        private static string NormalizeExtension(string? extOrFormat)
        {
            string s = (extOrFormat ?? "").Trim().TrimStart('.').ToLowerInvariant();
            return s switch
            {
                "mp3" => ".mp3",
                "opus" => ".opus",
                "m4a" => ".m4a",
                "aac" => ".aac",
                "flac" => ".flac",
                "wav" => ".wav",
                _ => ".mp3"
            };
        }

        private static List<string> BuildCodecArguments(string ext, int bitrateKbps)
        {
            var args = new List<string>();
            int safeBitrate = Math.Clamp(bitrateKbps <= 0 ? 192 : bitrateKbps, 64, 320);
            switch (ext)
            {
                case ".opus":
                    args.AddRange(new[] { "-c:a", "libopus", "-b:a", $"{Math.Clamp(safeBitrate, 64, 256)}k" });
                    break;
                case ".m4a":
                    args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{safeBitrate}k" });
                    break;
                case ".aac":
                    args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{safeBitrate}k", "-f", "adts" });
                    break;
                case ".flac":
                    args.AddRange(new[] { "-c:a", "flac" });
                    break;
                case ".wav":
                    args.AddRange(new[] { "-c:a", "pcm_s16le" });
                    break;
                default:
                    args.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", $"{safeBitrate}k" });
                    break;
            }
            return args;
        }

        private static string GetTempPathBesideTarget(string targetPath, string prefix, string ext)
        {
            string? dir = Path.GetDirectoryName(targetPath);
            string fileName = $".{prefix}_{Guid.NewGuid():N}{ext}";
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                return Path.Combine(dir, fileName);
            }
            return Path.Combine(Path.GetTempPath(), fileName);
        }

        private static bool VerifyEncodedAudioFile(string origPath, string candidatePath, string ext, out int actualBitrate, out string? error)
        {
            actualBitrate = 0;
            error = null;
            try
            {
                if (!File.Exists(candidatePath) || new FileInfo(candidatePath).Length <= 1000)
                {
                    error = "Archivo generado vacío o demasiado pequeño.";
                    return false;
                }

                double origDur = 0;
                try
                {
                    using var orig = TagLib.File.Create(origPath);
                    origDur = orig.Properties?.Duration.TotalSeconds ?? 0;
                }
                catch { }

                if (ext is not ".wav" and not ".aac")
                {
                    using var cand = TagLib.File.Create(candidatePath);
                    double newDur = cand.Properties?.Duration.TotalSeconds ?? 0;
                    actualBitrate = cand.Properties?.AudioBitrate ?? 0;
                    if (origDur > 5.0 && Math.Abs(newDur - origDur) > Math.Max(3.0, origDur * 0.05))
                    {
                        error = $"Duración sospechosa ({newDur:F1}s vs {origDur:F1}s original).";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"Verificación TagLib fallida: {ex.Message}";
                return false;
            }
        }

        private static async Task<bool> AtomicReplaceAsync(string tempPath, string destPath)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    File.Move(tempPath, destPath, overwrite: true);
                    return true;
                }
                catch
                {
                    await Task.Delay(250);
                }
            }
            return false;
        }

        public static async Task<bool> NormalizeVolumeDirectAsync(
            string filePath,
            double targetMeanDb,
            bool useLoudnorm,
            System.Threading.CancellationToken cancellationToken = default)
        {
            string? ffmpeg = FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg) || !System.IO.File.Exists(ffmpeg)) return false;

            string ext = NormalizeExtension(Path.GetExtension(filePath));
            return await Task.Run(async () =>
            {
                string tempOut = GetTempPathBesideTarget(filePath, "norm", ext);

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

                    int targetKbps = (originalBitrate >= 64 && originalBitrate <= 320) ? originalBitrate : 192;
                    var ffArgs = new List<string> { "-y", "-i", filePath, "-vn", "-af", filterArg };
                    ffArgs.AddRange(BuildCodecArguments(ext, targetKbps));
                    ffArgs.Add(tempOut);

                    var res = await ProcessHelper.RunAsync(
                        ffmpeg,
                        ffArgs.ToArray(),
                        timeoutMs: 180_000,
                        cancellationToken: cancellationToken);

                    if (!res.TimedOut && res.ExitCode == 0 && System.IO.File.Exists(tempOut) && new FileInfo(tempOut).Length > 1000)
                    {
                        if (ext is not ".wav" and not ".aac")
                        {
                            try
                            {
                                using var origFile = TagLib.File.Create(filePath);
                                using var normFile = TagLib.File.Create(tempOut);
                                if (origFile.Tag != null)
                                {
                                    origFile.Tag.CopyTo(normFile.Tag, true);
                                    normFile.Save();
                                }
                            }
                            catch (Exception tagEx)
                            {
                                LogService.LogError("VolumeService.Normalize.CopyTags", tagEx, filePath);
                                return false;
                            }
                        }

                        if (!VerifyEncodedAudioFile(filePath, tempOut, ext, out _, out string? verifyErr))
                        {
                            LogService.LogInfo("VolumeService.Normalize", $"Verificación fallida en {filePath}: {verifyErr}");
                            return false;
                        }

                        if (await AtomicReplaceAsync(tempOut, filePath))
                        {
                            return true;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    LogService.LogError("VolumeService.Normalize", ex, filePath);
                }
                finally
                {
                    try { if (System.IO.File.Exists(tempOut)) System.IO.File.Delete(tempOut); } catch { }
                }

                return false;
            });
        }

        public static async Task<ConvertAudioResult> ConvertAudioAsync(
            string filePath,
            string targetFormat,
            int targetBitrateKbps = 192,
            bool normalize = false,
            double targetLufs = -14.0,
            bool replaceOriginal = true,
            System.Threading.CancellationToken cancellationToken = default)
        {
            string? ffmpeg = FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
                return new ConvertAudioResult(false, filePath, 0, "FFmpeg no encontrado.");

            string targetExt = NormalizeExtension(targetFormat);
            string dir = Path.GetDirectoryName(filePath) ?? "";
            string baseName = Path.GetFileNameWithoutExtension(filePath);
            string desiredOutputPath = Path.Combine(dir, baseName + targetExt);

            if (!replaceOriginal && string.Equals(desiredOutputPath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                string suffix = targetExt == ".flac" ? " (FLAC)" : $" ({targetBitrateKbps}k)";
                desiredOutputPath = Path.Combine(dir, baseName + suffix + targetExt);
            }

            return await Task.Run(async () =>
            {
                string tempOut = GetTempPathBesideTarget(desiredOutputPath, "reenc", targetExt);
                try
                {
                    var ffArgs = new List<string> { "-y", "-i", filePath, "-vn" };
                    if (normalize)
                    {
                        string targetStr = targetLufs.ToString("F1", CultureInfo.InvariantCulture);
                        ffArgs.AddRange(new[] { "-af", $"loudnorm=I={targetStr}:LRA=11:TP=-1.5" });
                    }
                    ffArgs.AddRange(BuildCodecArguments(targetExt, targetBitrateKbps));
                    ffArgs.Add(tempOut);

                    var res = await ProcessHelper.RunAsync(ffmpeg, ffArgs.ToArray(), timeoutMs: 240_000, cancellationToken: cancellationToken);
                    if (res.TimedOut || res.ExitCode != 0 || !File.Exists(tempOut) || new FileInfo(tempOut).Length <= 1000)
                    {
                        return new ConvertAudioResult(false, filePath, 0, "Error de FFmpeg al recodificar.");
                    }

                    int actualBitrate = targetBitrateKbps;
                    if (targetExt is not ".wav" and not ".aac")
                    {
                        try
                        {
                            using var origFile = TagLib.File.Create(filePath);
                            using var newFile = TagLib.File.Create(tempOut);
                            if (origFile.Tag != null)
                            {
                                origFile.Tag.CopyTo(newFile.Tag, true);
                                newFile.Save();
                            }
                            if (newFile.Properties?.AudioBitrate > 0)
                            {
                                actualBitrate = newFile.Properties.AudioBitrate;
                            }
                        }
                        catch (Exception tagEx)
                        {
                            LogService.LogError("VolumeService.Convert.CopyTags", tagEx, filePath);
                            return new ConvertAudioResult(false, filePath, 0, $"Error copiando etiquetas: {tagEx.Message}");
                        }
                    }

                    if (!VerifyEncodedAudioFile(filePath, tempOut, targetExt, out int verifiedBitrate, out string? verifyErr))
                    {
                        LogService.LogInfo("VolumeService.Convert", $"Verificación fallida en {filePath}: {verifyErr}");
                        return new ConvertAudioResult(false, filePath, 0, verifyErr ?? "Archivo resultante inválido.");
                    }
                    if (verifiedBitrate > 0) actualBitrate = verifiedBitrate;

                    if (!await AtomicReplaceAsync(tempOut, desiredOutputPath))
                        return new ConvertAudioResult(false, filePath, 0, "No se pudo reemplazar el archivo de destino.");

                    if (replaceOriginal && !string.Equals(desiredOutputPath, filePath, StringComparison.OrdinalIgnoreCase))
                    {
                        try { LogService.SendToRecycleBin(filePath); }
                        catch (Exception delEx) { LogService.LogError("VolumeService.Convert.DeleteOld", delEx, filePath); }
                    }

                    return new ConvertAudioResult(true, desiredOutputPath, actualBitrate);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    LogService.LogError("VolumeService.Convert", ex, filePath);
                    return new ConvertAudioResult(false, filePath, 0, ex.Message);
                }
                finally
                {
                    try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
                }
            });
        }

        public static async Task<bool> ConvertBitrateAsync(string filePath, int targetBitrateKbps = 192)
        {
            var res = await ConvertAudioAsync(filePath, Path.GetExtension(filePath), targetBitrateKbps, normalize: false, replaceOriginal: true);
            return res.Success;
        }
    }
}
