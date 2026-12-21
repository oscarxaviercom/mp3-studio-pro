using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using MP3StudioPro.Models;

namespace MP3StudioPro
{
    public partial class DuplicateHunterWindow : Window
    {
        public List<SongItem> DeletedSongs { get; } = new();
        private readonly List<DuplicateGroupViewModel> _groups = new();

        public DuplicateHunterWindow(IEnumerable<SongItem> songs)
        {
            InitializeComponent();
            AnalyzeDuplicates(songs);
        }

        private void AnalyzeDuplicates(IEnumerable<SongItem> songs)
        {
            _groups.Clear();

            // Agrupar canciones por clave normalizada (Artista + Título) o nombre de archivo
            var grouped = songs
                .GroupBy(s => ComputeNormalizedKey(s))
                .Where(g => g.Count() > 1)
                .OrderBy(g => g.Key)
                .ToList();

            int totalRedundant = 0;
            long totalBytesSaved = 0;

            foreach (var g in grouped)
            {
                // Ordenar para encontrar la mejor calidad:
                // 1º Mayor bitrate
                // 2º Mayor tamaño de archivo
                // 3º Tiene carátula o letra
                var sorted = g.OrderByDescending(s => s.Bitrate)
                              .ThenByDescending(s => GetFileSizeBytes(s.FilePath))
                              .ThenByDescending(s => s.HasCover)
                              .ThenByDescending(s => s.HasLyrics)
                              .ToList();

                // No auto-marcar si las duraciones difieren > 2 s o si alguna parece directo/remix/versión distinta
                int minDur = sorted.Min(s => s.DurationSeconds);
                int maxDur = sorted.Max(s => s.DurationSeconds);
                bool durationDiffers = (minDur > 0 && maxDur > 0 && (maxDur - minDur) > 2);
                bool hasVersionVariant = sorted.Any(s => HasVersionKeyword(s.Title) || HasVersionKeyword(s.FileName));
                bool isPossibleOnly = durationDiffers || hasVersionVariant;

                var groupVm = new DuplicateGroupViewModel
                {
                    GroupTitle = !string.IsNullOrWhiteSpace(sorted[0].Title) ? sorted[0].Title : sorted[0].FileName,
                    GroupArtist = !string.IsNullOrWhiteSpace(sorted[0].Artist) ? sorted[0].Artist : "Artista desconocido",
                    CountText = isPossibleOnly
                        ? $"{sorted.Count} versiones · posible duplicado"
                        : $"{sorted.Count} versiones"
                };

                for (int i = 0; i < sorted.Count; i++)
                {
                    var song = sorted[i];
                    bool isBest = (i == 0);
                    bool autoMark = !isBest && !isPossibleOnly;
                    var itemVm = new DuplicateItemViewModel(this)
                    {
                        Song = song,
                        IsBestQuality = isBest,
                        IsMarkedForDeletion = autoMark
                    };

                    if (autoMark)
                    {
                        totalRedundant++;
                        totalBytesSaved += GetFileSizeBytes(song.FilePath);
                    }

                    groupVm.Items.Add(itemVm);
                }

                _groups.Add(groupVm);
            }

            ItemsDuplicateGroups.ItemsSource = _groups;

            double mbSaved = totalBytesSaved / (1024.0 * 1024.0);
            TxtSummary.Text = $"Se han localizado {_groups.Count} grupos de canciones repetidas con {totalRedundant} versiones redundantes ({mbSaved:F1} MB).";
            UpdateSelectionCount();
        }

        private static readonly Regex VersionKeywordRegex = new(
            @"\b(live|en\s+vivo|directo|remix|mix|acoustic|ac[uú]stic[oa]|demo|instrumental|karaoke|radio\s+edit|extended|vip|club|version|versi[oó]n|cover)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static bool HasVersionKeyword(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return VersionKeywordRegex.IsMatch(text);
        }

        private static string ComputeNormalizedKey(SongItem song)
        {
            string artist = song.Artist?.Trim() ?? "";
            string title = song.Title?.Trim() ?? "";

            if (!string.IsNullOrWhiteSpace(title))
            {
                string normA = NormalizeString(artist);
                string normT = NormalizeString(title);
                return $"{normA}|{normT}";
            }

            // Fallback al nombre de archivo
            string baseFile = Path.GetFileNameWithoutExtension(song.FileName);
            return NormalizeString(baseFile);
        }

        private static string NormalizeString(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string clean = text.ToLowerInvariant();

            // Quitar ruido común
            clean = Regex.Replace(clean, @"\s*[\(\[](?:official\s+(?:audio|video|music\s+video)|video\s+oficial|audio\s+oficial|lyric\s+video|lyrics|remastered|hd|4k|audio)[\)\]]", "", RegexOptions.IgnoreCase);
            clean = Regex.Replace(clean, @"\s*-\s*single\s*", "", RegexOptions.IgnoreCase);

            // Quitar tildes y acentos
            clean = clean.Replace('á', 'a').Replace('é', 'e').Replace('í', 'i').Replace('ó', 'o').Replace('ú', 'u').Replace('ñ', 'n');

            // Quitar signos de puntuación
            clean = Regex.Replace(clean, @"[^\w\s]", "");
            clean = Regex.Replace(clean, @"\s+", " ").Trim();
            return clean;
        }

        private static long GetFileSizeBytes(string path)
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
            }
            catch { }
            return 0;
        }

        public void UpdateSelectionCount()
        {
            int marked = _groups.SelectMany(g => g.Items).Count(i => i.IsMarkedForDeletion);
            TxtSelectionStatus.Text = $"{marked} archivos duplicados marcados para eliminar";
        }

        private void BtnAutoSelectWorse_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _groups)
            {
                bool isPossibleOnly = g.CountText.Contains("posible duplicado", StringComparison.OrdinalIgnoreCase);
                foreach (var item in g.Items)
                {
                    item.IsMarkedForDeletion = !isPossibleOnly && !item.IsBestQuality;
                }
            }
            UpdateSelectionCount();
        }

        private void BtnDeleteMarked_Click(object sender, RoutedEventArgs e)
        {
            var toDelete = _groups.SelectMany(g => g.Items).Where(i => i.IsMarkedForDeletion).ToList();
            if (toDelete.Count == 0)
            {
                MessageBox.Show("No hay ningún archivo duplicado marcado para eliminar.\n\nMarca las casillas de las copias que deseas borrar o pulsa '🎯 Auto-Marcar Peor Calidad'.",
                    "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"¿Deseas enviar a la papelera de reciclaje los {toDelete.Count} archivos duplicados seleccionados?\n\n" +
                "✓ Se conservarán intactas las mejores versiones de cada canción en tu colección.\n" +
                "✓ Si la carpeta de un artista queda vacía tras el borrado, se limpiará automáticamente.",
                "Confirmar Eliminación de Duplicados",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            int deletedCount = 0;
            var deletedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in toDelete)
            {
                try
                {
                    if (File.Exists(item.Song.FilePath))
                    {
                        MP3StudioPro.Services.LogService.SendToRecycleBin(item.Song.FilePath);
                        DeletedSongs.Add(item.Song);
                        deletedCount++;

                        // Comprobar si la carpeta del artista quedó vacía
                        string? parentDir = Path.GetDirectoryName(item.Song.FilePath);
                        if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir))
                        {
                            var remaining = Directory.GetFileSystemEntries(parentDir);
                            if (remaining.Length == 0)
                            {
                                try
                                {
                                    Directory.Delete(parentDir);
                                    deletedFolders.Add(parentDir);
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"No se pudo eliminar el archivo '{item.Song.FileName}':\n{ex.Message}", "Error al eliminar", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }

            string folderMsg = deletedFolders.Count > 0 ? $"\n✓ {deletedFolders.Count} carpeta(s) vacía(s) eliminada(s)." : "";
            MessageBox.Show($"¡Limpieza de duplicados completada con éxito!\n\n✓ {deletedCount} archivos duplicados eliminados del disco.{folderMsg}",
                "Duplicados Eliminados", MessageBoxButton.OK, MessageBoxImage.Information);

            DialogResult = true;
            Close();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }

    public class DuplicateGroupViewModel
    {
        public string GroupTitle { get; set; } = string.Empty;
        public string GroupArtist { get; set; } = string.Empty;
        public string CountText { get; set; } = string.Empty;
        public List<DuplicateItemViewModel> Items { get; set; } = new();
    }

    public class DuplicateItemViewModel : INotifyPropertyChanged
    {
        private readonly DuplicateHunterWindow _parent;
        private bool _isMarkedForDeletion;

        public event PropertyChangedEventHandler? PropertyChanged;

        public DuplicateItemViewModel(DuplicateHunterWindow parent)
        {
            _parent = parent;
        }

        public SongItem Song { get; set; } = null!;
        public bool IsBestQuality { get; set; }

        public string QualityBadge => IsBestQuality 
            ? (Song.Bitrate > 0 ? $"★ MEJOR ({Song.Bitrate}k)" : "★ MEJOR CALIDAD") 
            : (Song.Bitrate > 0 ? $"{Song.Bitrate} kbps" : "Copia inferior");

        public string QualityColor => IsBestQuality ? "#15803D" : "#64748B";
        public string QualityBg => IsBestQuality ? "#DCFCE7" : "#F1F5F9";

        public bool IsMarkedForDeletion
        {
            get => _isMarkedForDeletion;
            set
            {
                if (_isMarkedForDeletion != value)
                {
                    _isMarkedForDeletion = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarkedForDeletion)));
                    _parent.UpdateSelectionCount();
                }
            }
        }

        public string FileName => Song.FileName;
        public string FilePath => Song.FilePath;
        public string Duration => Song.Duration;

        public string FileSizeFormatted
        {
            get
            {
                try
                {
                    if (File.Exists(Song.FilePath))
                    {
                        long b = new FileInfo(Song.FilePath).Length;
                        return $"{b / (1024.0 * 1024.0):F1} MB";
                    }
                }
                catch { }
                return "—";
            }
        }
    }
}
