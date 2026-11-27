using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MP3StudioPro.Models;
using MP3StudioPro.Services;

namespace MP3StudioPro
{
    public partial class AssistedPreviewWindow : Window
    {
        public SongItem Song { get; }
        private readonly string _baseMusicFolder;
        private bool _isUpdatingUi = false;

        public AssistedPreviewWindow(SongItem song, string? baseMusicFolder = null)
        {
            InitializeComponent();
            Song = song;
            _baseMusicFolder = !string.IsNullOrWhiteSpace(baseMusicFolder)
                ? baseMusicFolder
                : (Path.GetDirectoryName(song.FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));

            Owner = Application.Current.MainWindow;
            LoadSongData();
        }

        private void LoadSongData()
        {
            _isUpdatingUi = true;

            // Extraer colaborador si ya viene en el título o artista
            string cleanTitle = Song.Title;
            string cleanArtist = Song.Artist;
            string collab = "";

            var featRegex = new Regex(@"\s*[\(\[]?(?:feat\.?|ft\.?|featuring)\s+([^\]\)\-]+)[\)\]]?", RegexOptions.IgnoreCase);
            var matchInTitle = featRegex.Match(cleanTitle);
            if (matchInTitle.Success)
            {
                collab = matchInTitle.Groups[1].Value.Trim();
                cleanTitle = cleanTitle.Remove(matchInTitle.Index, matchInTitle.Length).Trim();
            }
            else
            {
                var matchInArtist = featRegex.Match(cleanArtist);
                if (matchInArtist.Success)
                {
                    collab = matchInArtist.Groups[1].Value.Trim();
                    cleanArtist = cleanArtist.Remove(matchInArtist.Index, matchInArtist.Length).Trim();
                }
            }

            TxtTitle.Text = cleanTitle;
            TxtArtist.Text = cleanArtist;
            TxtFeat.Text = collab;
            TxtAlbum.Text = Song.Album;
            TxtYear.Text = Song.Year > 0 ? Song.Year.ToString() : "";
            TxtTrack.Text = Song.Track > 0 ? Song.Track.ToString() : "";
            TxtGenre.Text = Song.Genre;
            TxtLyrics.Text = Song.Lyrics;

            ImgCover.Source = Song.CoverImage;

            TxtBadgeLyrics.Text = Song.HasLyrics ? "✓ Letra incluida (LRCLIB)" : "— Sin letra disponible";
            TxtBadgeVolume.Text = !string.IsNullOrEmpty(Song.VolumeInfo) && Song.VolumeInfo != "No analizado"
                ? $"✓ {Song.VolumeInfo}"
                : "✓ Volumen listo para normalizar";

            _isUpdatingUi = false;
            RecalculateFileName();
        }

        private void TxtTitleOrArtist_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isUpdatingUi)
            {
                RecalculateFileName();
            }
        }

        private void RecalculateFileName()
        {
            if (TxtFinalFileName == null) return;

            string artist = TxtArtist?.Text?.Trim() ?? "";
            string title = TxtTitle?.Text?.Trim() ?? "";
            string feat = TxtFeat?.Text?.Trim() ?? "";

            if (string.IsNullOrWhiteSpace(artist)) artist = "Artista";
            if (string.IsNullOrWhiteSpace(title)) title = "Título";

            string safeArtist = SanitizeFolderName(artist);
            if (TxtTargetFolderPreview != null)
            {
                TxtTargetFolderPreview.Text = Path.Combine(_baseMusicFolder, safeArtist);
            }

            string finalName = !string.IsNullOrWhiteSpace(feat)
                ? $"{artist} - {title} (feat. {feat}).mp3"
                : $"{artist} - {title}.mp3";

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                finalName = finalName.Replace(c, '_');
            }

            TxtFinalFileName.Text = Regex.Replace(finalName, @"\s+", " ").Trim();
        }

        private static string SanitizeFolderName(string raw)
        {
            string clean = raw.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                clean = clean.Replace(c, '_');
            }
            return string.IsNullOrWhiteSpace(clean) ? "Artista Desconocido" : clean;
        }

        private void BtnChangeCover_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Seleccionar Imagen de Carátula",
                Filter = "Imágenes (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp|Todos los archivos (*.*)|*.*"
            };

            if (dlg.ShowDialog() == true && File.Exists(dlg.FileName))
            {
                try
                {
                    Song.CoverBytes = File.ReadAllBytes(dlg.FileName);
                    ImgCover.Source = Song.CoverImage;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error al cargar la imagen:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnChooseAlbum_Click(object sender, RoutedEventArgs e)
        {
            string title = TxtTitle.Text.Trim();
            string artist = TxtArtist.Text.Trim();

            var dlg = new SelectMatchWindow(title, artist)
            {
                Owner = this
            };

            if (dlg.ShowDialog() == true && dlg.Result != null)
            {
                var match = dlg.Result;
                _isUpdatingUi = true;

                if (!string.IsNullOrWhiteSpace(match.Title)) TxtTitle.Text = match.Title;
                if (!string.IsNullOrWhiteSpace(match.Artist)) TxtArtist.Text = match.Artist;
                if (!string.IsNullOrWhiteSpace(match.Album)) TxtAlbum.Text = match.Album;
                if (match.Year > 0) TxtYear.Text = match.Year.ToString();
                if (match.TrackNumber > 0) TxtTrack.Text = match.TrackNumber.ToString();
                if (!string.IsNullOrWhiteSpace(match.Genre)) TxtGenre.Text = match.Genre;

                if (match.CoverBytes != null && match.CoverBytes.Length > 0)
                {
                    Song.CoverBytes = match.CoverBytes;
                    ImgCover.Source = Song.CoverImage;
                }

                _isUpdatingUi = false;
                RecalculateFileName();
            }
        }

        private async void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            // 1. Sincronizar datos al objeto SongItem
            string artist = TxtArtist.Text.Trim();
            string title = TxtTitle.Text.Trim();
            string feat = TxtFeat.Text.Trim();

            // Si hay colaborador, incluirlo en el título en las etiquetas ID3
            if (!string.IsNullOrWhiteSpace(feat))
            {
                Song.Title = $"{title} (feat. {feat})";
            }
            else
            {
                Song.Title = title;
            }

            Song.Artist = artist;
            Song.Album = TxtAlbum.Text.Trim();

            Song.Year = uint.TryParse(TxtYear.Text.Trim(), out uint yr) ? yr : 0;
            Song.Track = uint.TryParse(TxtTrack.Text.Trim(), out uint tr) ? tr : 0;

            Song.Genre = TxtGenre.Text.Trim();
            Song.Lyrics = TxtLyrics.Text;

            // 2. Guardar etiquetas en el MP3
            try
            {
                Song.SaveTags();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al guardar etiquetas:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // 3. Normalizar volumen si está marcado
            if (ChkNormalizeVolume.IsChecked == true)
            {
                IsEnabled = false;
                Title = "Normalizando volumen con EBU R128...";
                await VolumeService.NormalizeVolumeDirectAsync(Song.FilePath, -14.0, true);
                var updated = await VolumeService.AnalyzeVolumeAsync(Song.FilePath);
                if (updated.Success)
                {
                    Song.VolumeInfo = updated.Summary;
                }
                IsEnabled = true;
            }

            // 4. Guardar en subcarpeta por Artista: [BaseFolder]/[Artista]/[Artista - Título (feat. Colaborador).mp3]
            string safeArtistFolder = SanitizeFolderName(artist);
            string artistDir = Path.Combine(_baseMusicFolder, safeArtistFolder);
            if (!Directory.Exists(artistDir))
            {
                Directory.CreateDirectory(artistDir);
            }

            string targetFileName = TxtFinalFileName.Text.Trim();
            string newPath = Path.Combine(artistDir, targetFileName);

            if (!string.Equals(Song.FilePath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (File.Exists(newPath))
                    {
                        var overwrite = MessageBox.Show(
                            $"Ya existe un archivo en destino:\n{newPath}\n\n¿Deseas sobrescribirlo? (Si eliges 'No', se guardará con un sufijo numérico).",
                            "Archivo Existente",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);

                        if (overwrite == MessageBoxResult.Yes)
                        {
                            File.Delete(newPath);
                        }
                        else
                        {
                            string baseName = Path.GetFileNameWithoutExtension(targetFileName);
                            string ext = Path.GetExtension(targetFileName);
                            int suffix = 1;
                            do
                            {
                                targetFileName = $"{baseName}_{suffix++}{ext}";
                                newPath = Path.Combine(artistDir, targetFileName);
                            } while (File.Exists(newPath));
                        }
                    }
                    File.Move(Song.FilePath, newPath);
                    Song.FilePath = newPath;
                    Song.FileName = targetFileName;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Aviso al mover el archivo a la carpeta del artista:\n{ex.Message}", "Aviso", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            Song.Status = "✓ Finalizado (Asistido)";
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
