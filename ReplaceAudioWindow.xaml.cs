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

        public ReplaceAudioWindow(string filePath, string title, string artist)
        {
            InitializeComponent();
            _originalFilePath = filePath;
            _originalTitle    = title;
            _originalArtist   = artist;

            TxtWindowTitle.Text = $"🔄 Sustituir — {artist} · {title}";
            // Búsqueda inicial automática: artista + título + audio
            TxtQuery.Text = $"{artist} {title} audio".Trim();

            CmbQuality.SelectedIndex = SettingsService.Current.DefaultConvertBitrate switch
            {
                128 => 0,
                256 => 2,
                320 => 3,
                _ => 1
            };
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

        private void LstResults_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            BtnDownloadReplace.IsEnabled = LstResults.SelectedItem is YtSearchResult;
        }

        // ─── Descarga y sustitución ───────────────────────────────────────────────

        private async void BtnDownloadReplace_Click(object sender, RoutedEventArgs e)
        {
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
                    });

                if (!dlResult.Success)
                {
                    SetDownloadingState(false);
                    MessageBox.Show($"Error al descargar:\n{dlResult.Error}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                // 2. Si el bitrate pedido es menor que el descargado, re-codificar
                TxtProgress.Text = "Ajustando bitrate y copiando etiquetas…";

                string downloadedMp3 = dlResult.DownloadedFilePath;

                if (bitrateKbps < 320)
                {
                    bool reencoded = await VolumeService.ConvertBitrateAsync(downloadedMp3, bitrateKbps);
                    if (!reencoded)
                    {
                        // No es fatal – seguimos con lo que yt-dlp entregó
                    }
                }

                // 3. Copiar todas las etiquetas originales al archivo nuevo
                TxtProgress.Text = "Copiando metadatos originales…";
                bool tagsCopied = false;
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
                    MessageBox.Show($"No se pudieron copiar las etiquetas: {ex.Message}\n\nEl archivo se sustituirá sin metadatos originales.",
                        "Aviso de etiquetas", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                // 4. Sustituir archivo original en disco
                TxtProgress.Text = "Sustituyendo archivo en disco…";
                bool replaced = false;
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        File.Copy(downloadedMp3, _originalFilePath, overwrite: true);
                        replaced = true;
                        break;
                    }
                    catch
                    {
                        await Task.Delay(300);
                    }
                }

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
            CmbQuality.IsEnabled         = !downloading;
            PanelProgress.Visibility     = downloading ? Visibility.Visible : Visibility.Collapsed;
            TxtStatusMsg.Text            = downloading ? "Descargando, por favor espera…" : string.Empty;
        }

        private int GetSelectedBitrate() => CmbQuality.SelectedIndex switch
        {
            0 => 128,
            2 => 256,
            3 => 320,
            _ => 192   // índice 1 = 192k (por defecto)
        };
    }
}
