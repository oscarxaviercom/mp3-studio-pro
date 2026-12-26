using MP3StudioPro.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace MP3StudioPro
{
    // Modelo que representa un resultado de búsqueda de YouTube
    public class YtSearchResult
    {
        public string VideoId   { get; set; } = string.Empty;
        public string Title     { get; set; } = string.Empty;
        public string Channel   { get; set; } = string.Empty;
        public string Duration  { get; set; } = string.Empty;
        public string Views     { get; set; } = string.Empty;
        public string Url       => $"https://www.youtube.com/watch?v={VideoId}";

        // Palabras que suelen indicar vídeo oficial o directo
        private static readonly string[] _videoKeywords = {
            "official video", "music video", "video oficial", "vídeo oficial",
            "official mv", "live", "en vivo", "concierto", "concert", "tour",
            "clip oficial", "videoclip", "making of", "behind the scenes"
        };

        public bool IsLikelyVideo
        {
            get
            {
                string lower = Title.ToLowerInvariant();
                foreach (var kw in _videoKeywords)
                    if (lower.Contains(kw)) return true;
                return false;
            }
        }

        // UI helpers
        public string WarningIcon    => IsLikelyVideo ? "⚠️" : "🎵";
        public string WarningTooltip => IsLikelyVideo
            ? "Este resultado podría ser el vídeo oficial. Puede contener introducción o conversaciones."
            : "Parece audio puro. Recomendado.";
        public string Badge      => IsLikelyVideo ? "VIDEO" : "AUDIO";
        public string BadgeColor => IsLikelyVideo ? "#DC2626" : "#16A34A";
    }

    public partial class ReplaceAudioWindow : Window
    {
        private readonly string _originalFilePath;
        private readonly string _originalTitle;
        private readonly string _originalArtist;
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _probeCts;
        private readonly MediaPlayer _previewPlayer = new();
        private bool _isPreviewPlaying = false;
        private string? _previewTempFile;
        private bool _isInitializingSelectors = false;
        public string ReplacedFilePath { get; private set; } = string.Empty;

        private sealed record StreamQualityInfo(string Codec, string Ext, int BitrateKbps)
        {
            public string RecommendedFormat =>
                Codec.Contains("opus", StringComparison.OrdinalIgnoreCase) || Ext.Equals("opus", StringComparison.OrdinalIgnoreCase) || Ext.Equals("webm", StringComparison.OrdinalIgnoreCase)
                    ? "opus"
                    : "m4a";

            public int RecommendedBitrateFor(string fmt)
            {
                bool srcIsOpus = RecommendedFormat == "opus";
                double equiv = fmt switch
                {
                    "opus" => srcIsOpus ? BitrateKbps : BitrateKbps * 0.85,
                    "m4a" or "aac" => srcIsOpus ? BitrateKbps * 1.2 : BitrateKbps,
                    "mp3" => srcIsOpus ? BitrateKbps * 1.45 : BitrateKbps * 1.3,
                    _ => 0
                };
                if (fmt == "flac") return 0;
                int[] steps = fmt == "opus" ? new[] { 96, 128, 160, 192, 256 } : new[] { 128, 160, 192, 256, 320 };
                foreach (int s in steps)
                {
                    if (s >= equiv - 10) return s;
                }
                return steps[^1];
            }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, StreamQualityInfo> _streamInfoCache =
            new(StringComparer.OrdinalIgnoreCase);
        private StreamQualityInfo? _currentStreamInfo;

        public ReplaceAudioWindow(string filePath, string title, string artist)
        {
            InitializeComponent();
            _originalFilePath = filePath;
            ReplacedFilePath  = filePath;
            _originalTitle    = title;
            _originalArtist   = artist;

            TxtWindowTitle.Text = $"🔄 Sustituir — {artist} · {title}";
            // Búsqueda inicial automática: artista + título + audio
            TxtQuery.Text = $"{artist} {title} audio".Trim();

            _isInitializingSelectors = true;
            string defaultFmt = (SettingsService.Current.DefaultConvertFormat ?? "mp3").Trim().TrimStart('.').ToLowerInvariant();
            for (int i = 0; i < CmbFormat.Items.Count; i++)
            {
                if (CmbFormat.Items[i] is System.Windows.Controls.ComboBoxItem ci &&
                    string.Equals(ci.Tag?.ToString(), defaultFmt, StringComparison.OrdinalIgnoreCase))
                {
                    CmbFormat.SelectedIndex = i;
                    break;
                }
            }
            if (CmbFormat.SelectedIndex < 0) CmbFormat.SelectedIndex = 0;
            PopulateBitrateCombo(GetSelectedFormat(), SettingsService.Current.DefaultConvertBitrate);
            _isInitializingSelectors = false;

            _previewPlayer.MediaEnded += (_, _) => StopPreview();
            Closing += (_, _) => { _probeCts?.Cancel(); StopPreview(); };
        }

        // ─── Búsqueda ─────────────────────────────────────────────────────────────

        private async void BtnSearch_Click(object sender, RoutedEventArgs e)
        {
            string query = TxtQuery.Text.Trim();
            if (string.IsNullOrWhiteSpace(query)) return;

            SetSearchingState(true);
            LstResults.Visibility = Visibility.Collapsed;
            TxtResultsHint.Visibility = Visibility.Visible;
            TxtResultsHint.Text = "Buscando en YouTube…";
            BtnDownloadReplace.IsEnabled = false;

            try
            {
                var results = await SearchYouTubeAsync(query);
                LstResults.ItemsSource = results;

                if (results.Count == 0)
                {
                    TxtResultsHint.Text = "No se encontraron resultados. Prueba a ajustar la búsqueda.";
                }
                else
                {
                    TxtResultsHint.Visibility = Visibility.Collapsed;
                    LstResults.Visibility = Visibility.Visible;
                    // Preseleccionar el primer resultado que NO parezca vídeo
                    for (int i = 0; i < results.Count; i++)
                    {
                        if (!results[i].IsLikelyVideo)
                        {
                            LstResults.SelectedIndex = i;
                            break;
                        }
                    }
                    if (LstResults.SelectedIndex < 0 && results.Count > 0)
                        LstResults.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                TxtResultsHint.Text = $"Error al buscar: {ex.Message}";
            }
            finally
            {
                SetSearchingState(false);
            }
        }

        private static async Task<List<YtSearchResult>> SearchYouTubeAsync(string query)
        {
            string? ytdlp = DownloadService.FindYtDlp();
            if (string.IsNullOrEmpty(ytdlp) || !File.Exists(ytdlp))
                throw new InvalidOperationException("No se encontró yt-dlp en el sistema.");

            // yt-dlp --flat-playlist --dump-single-json "ytsearch8:QUERY"
            var res = await ProcessHelper.RunAsync(
                ytdlp,
                new[] { "--flat-playlist", "--dump-single-json", $"ytsearch8:{query}" },
                timeoutMs: 30_000);

            if (res.TimedOut || res.ExitCode != 0)
                throw new InvalidOperationException("yt-dlp no devolvió resultados. Comprueba tu conexión.");

            var list = new List<YtSearchResult>();
            using var doc = JsonDocument.Parse(res.StandardOutput);

            if (!doc.RootElement.TryGetProperty("entries", out var entries)) return list;

            foreach (var entry in entries.EnumerateArray())
            {
                try
                {
                    string id      = entry.TryGetProperty("id", out var idProp)       ? idProp.GetString() ?? "" : "";
                    string title   = entry.TryGetProperty("title", out var tProp)     ? tProp.GetString() ?? "" : "";
                    string channel = entry.TryGetProperty("channel", out var chProp)  ? chProp.GetString() ?? ""
                                   : entry.TryGetProperty("uploader", out var upProp) ? upProp.GetString() ?? "" : "";
                    long   viewRaw = entry.TryGetProperty("view_count", out var vProp) && vProp.ValueKind == JsonValueKind.Number
                                   ? vProp.GetInt64() : 0;
                    double durSecs = entry.TryGetProperty("duration", out var dProp)  && dProp.ValueKind == JsonValueKind.Number
                                   ? dProp.GetDouble() : 0;

                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

                    list.Add(new YtSearchResult
                    {
                        VideoId  = id,
                        Title    = title,
                        Channel  = channel,
                        Duration = durSecs > 0 ? TimeSpan.FromSeconds(durSecs).ToString(@"m\:ss") : "—",
                        Views    = viewRaw > 0 ? FormatViews(viewRaw) : "—"
                    });
                }
                catch { /* entrada mal formada, se ignora */ }
            }
            return list;
        }

        private static string FormatViews(long views) =>
            views >= 1_000_000 ? $"{views / 1_000_000.0:F1}M vistas"
          : views >= 1_000     ? $"{views / 1_000}K vistas"
          : $"{views} vistas";

        // ─── Selección ────────────────────────────────────────────────────────────

        private async void LstResults_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            StopPreview();
            _probeCts?.Cancel();
            _currentStreamInfo = null;

            bool hasSelection = LstResults.SelectedItem is YtSearchResult;
            BtnDownloadReplace.IsEnabled = hasSelection;
            BtnPreviewAudio.IsEnabled = hasSelection;

            if (LstResults.SelectedItem is not YtSearchResult selected)
            {
                BorderQualityAdvice.Visibility = Visibility.Collapsed;
                return;
            }

            if (_streamInfoCache.TryGetValue(selected.Url, out var cached))
            {
                _currentStreamInfo = cached;
                UpdateQualityAdviceUi();
                return;
            }

            BorderQualityAdvice.Visibility = Visibility.Visible;
            TxtSourceQuality.Text = "Consultando calidad máxima real de audio del vídeo…";
            TxtQualityWarning.Visibility = Visibility.Collapsed;
            BtnUseRecommended.Visibility = Visibility.Collapsed;

            _probeCts = new CancellationTokenSource();
            var ct = _probeCts.Token;
            var info = await ProbeBestAudioStreamAsync(selected.Url, ct);
            if (ct.IsCancellationRequested || LstResults.SelectedItem != selected) return;

            if (info != null)
            {
                _streamInfoCache[selected.Url] = info;
                _currentStreamInfo = info;
                UpdateQualityAdviceUi();
            }
            else
            {
                TxtSourceQuality.Text = "No se pudo consultar el bitrate máximo de este vídeo.";
                TxtQualityWarning.Visibility = Visibility.Collapsed;
                BtnUseRecommended.Visibility = Visibility.Collapsed;
            }
        }

        private static async Task<StreamQualityInfo?> ProbeBestAudioStreamAsync(string url, CancellationToken ct)
        {
            string? ytdlp = DownloadService.FindYtDlp();
            if (string.IsNullOrEmpty(ytdlp) || !File.Exists(ytdlp)) return null;

            try
            {
                var res = await ProcessHelper.RunAsync(
                    ytdlp,
                    new[] { "-J", "--no-download", "--no-playlist", "--no-warnings", url },
                    timeoutMs: 20_000,
                    cancellationToken: ct);
                if (res.TimedOut || res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StandardOutput))
                    return null;

                using var doc = System.Text.Json.JsonDocument.Parse(res.StandardOutput);
                if (!doc.RootElement.TryGetProperty("formats", out var formats) || formats.ValueKind != System.Text.Json.JsonValueKind.Array)
                    return null;

                StreamQualityInfo? best = null;
                double bestAbr = 0;
                foreach (var f in formats.EnumerateArray())
                {
                    string vcodec = f.TryGetProperty("vcodec", out var vc) && vc.ValueKind == System.Text.Json.JsonValueKind.String ? vc.GetString() ?? "" : "";
                    string acodec = f.TryGetProperty("acodec", out var ac) && ac.ValueKind == System.Text.Json.JsonValueKind.String ? ac.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(acodec) || acodec == "none") continue;
                    // Preferir streams solo de audio
                    if (!string.IsNullOrWhiteSpace(vcodec) && vcodec != "none") continue;

                    double abr = f.TryGetProperty("abr", out var abrProp) && abrProp.ValueKind == System.Text.Json.JsonValueKind.Number
                        ? abrProp.GetDouble()
                        : 0;
                    string ext = f.TryGetProperty("ext", out var extProp) && extProp.ValueKind == System.Text.Json.JsonValueKind.String
                        ? extProp.GetString() ?? ""
                        : "";

                    if (abr > bestAbr)
                    {
                        bestAbr = abr;
                        best = new StreamQualityInfo(acodec, ext, (int)Math.Round(abr));
                    }
                }
                return best;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex)
            {
                LogService.LogError("ReplaceAudio.ProbeStream", ex, url);
                return null;
            }
        }

        private void CmbFormat_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_isInitializingSelectors || CmbQuality == null) return;
            int prev = GetSelectedBitrate();
            PopulateBitrateCombo(GetSelectedFormat(), prev);
            UpdateQualityAdviceUi();
        }

        private void CmbQuality_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_isInitializingSelectors || BorderQualityAdvice == null) return;
            UpdateQualityAdviceUi();
        }

        private void PopulateBitrateCombo(string fmt, int preferredBitrate)
        {
            _isInitializingSelectors = true;
            CmbQuality.Items.Clear();
            if (fmt == "flac")
            {
                CmbQuality.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = "Lossless", Tag = 0 });
                CmbQuality.SelectedIndex = 0;
                CmbQuality.IsEnabled = false;
            }
            else
            {
                CmbQuality.IsEnabled = true;
                int[] steps = fmt == "opus" ? new[] { 96, 128, 160, 192, 256 } : new[] { 128, 160, 192, 256, 320 };
                int bestIdx = 0;
                for (int i = 0; i < steps.Length; i++)
                {
                    CmbQuality.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = $"{steps[i]} kbps", Tag = steps[i] });
                    if (steps[i] == preferredBitrate || (preferredBitrate > 0 && Math.Abs(steps[i] - preferredBitrate) < Math.Abs(steps[bestIdx] - preferredBitrate)))
                        bestIdx = i;
                }
                CmbQuality.SelectedIndex = bestIdx;
            }
            _isInitializingSelectors = false;
        }

        private void UpdateQualityAdviceUi()
        {
            if (_currentStreamInfo == null)
            {
                BorderQualityAdvice.Visibility = Visibility.Collapsed;
                return;
            }

            var info = _currentStreamInfo;
            string codecLabel = info.Codec.Contains("opus", StringComparison.OrdinalIgnoreCase) ? "Opus"
                : info.Codec.Contains("mp4a", StringComparison.OrdinalIgnoreCase) ? "AAC/M4A"
                : info.Codec;

            int recOpus = info.RecommendedBitrateFor("opus");
            int recM4a = info.RecommendedBitrateFor("m4a");
            int recMp3 = info.RecommendedBitrateFor("mp3");

            TxtSourceQuality.Text = $"Fuente real: {codecLabel} ~{info.BitrateKbps} kbps  ·  Equivalencia: Opus {recOpus}k  |  AAC/M4A {recM4a}k  |  MP3 {recMp3}k";

            string selFmt = GetSelectedFormat();
            int selBr = GetSelectedBitrate();
            int recForSel = info.RecommendedBitrateFor(selFmt);

            bool isOver = selFmt == "flac" || selBr > recForSel;
            if (isOver)
            {
                TxtQualityWarning.Text = selFmt == "flac"
                    ? $"⚠ El origen es con pérdida ({codecLabel} ~{info.BitrateKbps}k): FLAC ocupará mucho más sin ganar calidad real."
                    : $"⚠ Elegiste {selFmt.ToUpperInvariant()} {selBr}k sobre una fuente {codecLabel} ~{info.BitrateKbps}k: solo aumentará el tamaño sin mejorar la calidad real.";
                TxtQualityWarning.Visibility = Visibility.Visible;
                BtnUseRecommended.Visibility = Visibility.Visible;
            }
            else
            {
                TxtQualityWarning.Visibility = Visibility.Collapsed;
                BtnUseRecommended.Visibility = Visibility.Collapsed;
            }
            BorderQualityAdvice.Visibility = Visibility.Visible;
        }

        private void BtnUseRecommended_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStreamInfo == null) return;
            string selFmt = GetSelectedFormat();
            string targetFmt = selFmt == "flac" ? _currentStreamInfo.RecommendedFormat : selFmt;
            int recBr = _currentStreamInfo.RecommendedBitrateFor(targetFmt);

            _isInitializingSelectors = true;
            for (int i = 0; i < CmbFormat.Items.Count; i++)
            {
                if (CmbFormat.Items[i] is System.Windows.Controls.ComboBoxItem ci &&
                    string.Equals(ci.Tag?.ToString(), targetFmt, StringComparison.OrdinalIgnoreCase))
                {
                    CmbFormat.SelectedIndex = i;
                    break;
                }
            }
            PopulateBitrateCombo(targetFmt, recBr);
            _isInitializingSelectors = false;
            UpdateQualityAdviceUi();
        }

        private async void BtnPreviewAudio_Click(object sender, RoutedEventArgs e)
        {
            if (_isPreviewPlaying)
            {
                StopPreview();
                return;
            }

            if (LstResults.SelectedItem is not YtSearchResult selected) return;
            string? ytdlp = DownloadService.FindYtDlp();
            if (string.IsNullOrEmpty(ytdlp) || !File.Exists(ytdlp)) return;

            BtnPreviewAudio.IsEnabled = false;
            BtnPreviewAudio.Content = "⏳ Cargando...";
            TxtStatusMsg.Text = "Descargando fragmento de prueba (20s)…";

            try
            {
                StopPreview();
                string tempFile = Path.Combine(Path.GetTempPath(), $"mp3sp_prev_{Guid.NewGuid():N}.mp3");
                _previewTempFile = tempFile;

                var args = new List<string>
                {
                    "--no-playlist", "--no-warnings",
                    "--download-sections", "*0:00-0:20",
                    "-x", "--audio-format", "mp3", "--audio-quality", "128K",
                    "-o", tempFile
                };

                string? ffmpeg = VolumeService.FindFfmpeg();
                if (!string.IsNullOrEmpty(ffmpeg) && File.Exists(ffmpeg))
                {
                    string? ffDir = Path.GetDirectoryName(ffmpeg);
                    if (!string.IsNullOrEmpty(ffDir))
                    {
                        args.Add("--ffmpeg-location");
                        args.Add(ffDir);
                    }
                }
                args.Add(selected.Url);

                var res = await ProcessHelper.RunAsync(ytdlp, args, timeoutMs: 25_000);

                if (!res.TimedOut && File.Exists(tempFile) && new FileInfo(tempFile).Length > 1000)
                {
                    _previewPlayer.Open(new Uri(tempFile));
                    _previewPlayer.Volume = 0.5;
                    _previewPlayer.Play();
                    _isPreviewPlaying = true;
                    BtnPreviewAudio.Content = "⏹ Detener previa";
                    TxtStatusMsg.Text = $"Reproduciendo previa (20s): {selected.Title}";
                }
                else
                {
                    TxtStatusMsg.Text = "No se pudo obtener la previa de audio.";
                    BtnPreviewAudio.Content = "▶ Escuchar previa";
                }
            }
            catch
            {
                TxtStatusMsg.Text = "Error al reproducir la previa.";
                BtnPreviewAudio.Content = "▶ Escuchar previa";
            }
            finally
            {
                BtnPreviewAudio.IsEnabled = LstResults.SelectedItem is YtSearchResult;
            }
        }

        private void StopPreview()
        {
            if (_isPreviewPlaying)
            {
                try { _previewPlayer.Stop(); _previewPlayer.Close(); } catch { }
                _isPreviewPlaying = false;
            }
            if (!string.IsNullOrEmpty(_previewTempFile))
            {
                try { if (File.Exists(_previewTempFile)) File.Delete(_previewTempFile); } catch { }
                _previewTempFile = null;
            }
            if (BtnPreviewAudio != null)
                BtnPreviewAudio.Content = "▶ Escuchar previa";
        }

        // ─── Descarga y sustitución ───────────────────────────────────────────────

        private async void BtnDownloadReplace_Click(object sender, RoutedEventArgs e)
        {
            StopPreview();
            if (LstResults.SelectedItem is not YtSearchResult selected) return;

            if (selected.IsLikelyVideo)
            {
                var confirm = MessageBox.Show(
                    $"El resultado seleccionado parece un vídeo oficial:\n\n\"{selected.Title}\"\n\nEs posible que contenga introducción o conversaciones no deseadas.\n\n¿Deseas continuar igualmente?",
                    "Posible vídeo oficial", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
            }

            int bitrateKbps = GetSelectedBitrate();

            SetDownloadingState(true);
            _cts = new CancellationTokenSource();

            try
            {
                // 1. Descargar a carpeta temporal
                string tempFolder = Path.Combine(Path.GetTempPath(), $"mp3sp_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempFolder);

                TxtProgress.Text = $"Descargando: {selected.Title}…";

                string targetFmt = GetSelectedFormat();

                var dlResult = await DownloadService.DownloadAudioAsync(
                    selected.Url,
                    tempFolder,
                    (line, pct) =>
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (!string.IsNullOrWhiteSpace(line))
                                TxtProgress.Text = line.Length > 80 ? line[..80] + "…" : line;
                        });
                    },
                    format: targetFmt,
                    bitrateKbps: bitrateKbps);

                if (!dlResult.Success)
                {
                    SetDownloadingState(false);
                    MessageBox.Show($"Error al descargar:\n{dlResult.Error}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                // 2. Si el bitrate pedido es menor que el descargado, re-codificar
                TxtProgress.Text = "Ajustando bitrate y copiando etiquetas…";

                string downloadedMp3 = dlResult.DownloadedFilePath;

                if (targetFmt != "flac" && bitrateKbps < 320)
                {
                    var conv = await VolumeService.ConvertAudioAsync(
                        downloadedMp3,
                        targetFmt,
                        bitrateKbps,
                        normalize: false,
                        replaceOriginal: true);
                    if (conv.Success && File.Exists(conv.OutputPath))
                    {
                        downloadedMp3 = conv.OutputPath;
                    }
                }

                // 3. Copiar todas las etiquetas originales al archivo nuevo
                TxtProgress.Text = "Copiando metadatos originales…";
                bool tagsCopied = false;
                if (targetFmt != "aac")
                {
                    try
                    {
                        using var origFile = TagLib.File.Create(_originalFilePath);
                        using var newFile  = TagLib.File.Create(downloadedMp3);
                        origFile.Tag.CopyTo(newFile.Tag, overwrite: true);
                        if (!string.IsNullOrWhiteSpace(origFile.Tag.Lyrics))
                            newFile.Tag.Lyrics = origFile.Tag.Lyrics;
                        newFile.Save();
                        tagsCopied = true;
                    }
                    catch (Exception ex)
                    {
                        LogService.LogError("ReplaceAudio.CopyTags", ex, _originalFilePath);
                        MessageBox.Show($"No se pudieron copiar las etiquetas: {ex.Message}\n\nEl archivo se sustituirá sin metadatos originales.",
                            "Aviso de etiquetas", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }

                // 4. Sustituir archivo original en disco (si cambia extensión, guarda con la nueva y envía el antiguo a papelera)
                TxtProgress.Text = "Sustituyendo archivo en disco…";
                string origDir = Path.GetDirectoryName(_originalFilePath) ?? "";
                string origBase = Path.GetFileNameWithoutExtension(_originalFilePath);
                string newExt = Path.GetExtension(downloadedMp3);
                if (string.IsNullOrWhiteSpace(newExt)) newExt = $".{targetFmt}";
                string finalDestPath = Path.Combine(origDir, origBase + newExt);

                bool replaced = false;
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        File.Copy(downloadedMp3, finalDestPath, overwrite: true);
                        replaced = true;
                        break;
                    }
                    catch
                    {
                        await Task.Delay(300);
                    }
                }

                if (replaced && !string.Equals(finalDestPath, _originalFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    try { LogService.SendToRecycleBin(_originalFilePath); }
                    catch (Exception delEx) { LogService.LogError("ReplaceAudio.DeleteOld", delEx, _originalFilePath); }
                }
                if (replaced) ReplacedFilePath = finalDestPath;

                // 5. Limpiar temporal
                try { Directory.Delete(tempFolder, recursive: true); } catch { }

                if (!replaced)
                {
                    MessageBox.Show("No se pudo reemplazar el archivo original. Puede que esté en uso por otro programa.",
                        "Error al reemplazar", MessageBoxButton.OK, MessageBoxImage.Error);
                    SetDownloadingState(false);
                    return;
                }

                // Éxito
                DialogResult = true;
                MessageBox.Show(
                    $"✅ Archivo sustituido correctamente.\n\n" +
                    $"Fuente: {selected.Title}\n" +
                    $"Canal: {selected.Channel}\n" +
                    (tagsCopied ? "🏷 Etiquetas, letras y carátula conservadas." : ""),
                    "Sustitución completada", MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception ex)
            {
                SetDownloadingState(false);
                MessageBox.Show($"Error inesperado:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ─── Cancelar ─────────────────────────────────────────────────────────────

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            StopPreview();
            _cts?.Cancel();
            Close();
        }

        // ─── Helpers de UI ────────────────────────────────────────────────────────

        private void SetSearchingState(bool searching)
        {
            BtnSearch.IsEnabled = !searching;
            TxtQuery.IsEnabled  = !searching;
            if (searching)
            {
                PanelProgress.Visibility = Visibility.Collapsed;
            }
        }

        private void SetDownloadingState(bool downloading)
        {
            BtnDownloadReplace.IsEnabled = !downloading;
            BtnSearch.IsEnabled          = !downloading;
            LstResults.IsEnabled         = !downloading;
            TxtQuery.IsEnabled           = !downloading;
            CmbFormat.IsEnabled          = !downloading;
            CmbQuality.IsEnabled         = !downloading && GetSelectedFormat() != "flac";
            BtnUseRecommended.IsEnabled  = !downloading;
            PanelProgress.Visibility     = downloading ? Visibility.Visible : Visibility.Collapsed;
            TxtStatusMsg.Text            = downloading ? "Descargando, por favor espera…" : string.Empty;
        }

        private string GetSelectedFormat() =>
            (CmbFormat.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString()?.ToLowerInvariant() ?? "mp3";

        private int GetSelectedBitrate() =>
            (CmbQuality.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag is int br ? br : 192;
    }
}
