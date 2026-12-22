using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MP3StudioPro.Services;

namespace MP3StudioPro
{
    public partial class SettingsWindow : Window
    {
        private string? _customFfmpeg;
        private string? _customYtDlp;
        private CancellationTokenSource? _toolCts;

        public bool LibraryPathChanged { get; private set; }
        private readonly string _initialLibraryPath;

        public SettingsWindow()
        {
            InitializeComponent();
            var s = SettingsService.Current;
            _initialLibraryPath = s.MusicLibraryPath;

            TxtLibraryPath.Text = s.MusicLibraryPath;
            ChkAutoLoadLibrary.IsChecked = s.AutoLoadLibraryOnStart;
            ChkDefaultLoudnorm.IsChecked = s.UseLoudnormByDefault;
            ChkAutoCheckUpdates.IsChecked = s.AutoCheckUpdates;

            _customFfmpeg = s.CustomFfmpegPath;
            _customYtDlp = s.CustomYtDlpPath;

            SelectComboByTag(CmbLanguage, s.Language);
            SelectComboByTag(CmbRegion, s.AppleMusicRegion);
            SelectComboByTag(CmbDefaultFormat, s.DefaultConvertFormat);
            SelectComboByTag(CmbDefaultBitrate, s.DefaultConvertBitrate.ToString());
            CmbDefaultBitrate.IsEnabled = !string.Equals(s.DefaultConvertFormat, "flac", StringComparison.OrdinalIgnoreCase);
            CmbDefaultVolume.SelectedIndex = Math.Clamp(s.DefaultVolumeTargetIndex, 0, 2);

            TxtCurrentVersion.Text = $"Versión instalada: v{UpdateService.GetCurrentVersion().ToString(3)}";
            RefreshToolsStatus();
        }

        private void CmbDefaultFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbDefaultBitrate == null) return;
            string fmt = (CmbDefaultFormat.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "mp3";
            CmbDefaultBitrate.IsEnabled = !string.Equals(fmt, "flac", StringComparison.OrdinalIgnoreCase);
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private void RefreshToolsStatus()
        {
            VolumeService.ResetCache();
            DownloadService.ResetCache();

            // Temporalmente aplicar rutas editadas en pantalla para comprobar
            string? prevFfmpeg = SettingsService.Current.CustomFfmpegPath;
            string? prevYt = SettingsService.Current.CustomYtDlpPath;
            SettingsService.Current.CustomFfmpegPath = _customFfmpeg;
            SettingsService.Current.CustomYtDlpPath = _customYtDlp;

            string? ffmpeg = VolumeService.FindFfmpeg();
            string? ytdlp = DownloadService.FindYtDlp();

            SettingsService.Current.CustomFfmpegPath = prevFfmpeg;
            SettingsService.Current.CustomYtDlpPath = prevYt;

            if (!string.IsNullOrEmpty(ffmpeg) && File.Exists(ffmpeg))
            {
                TxtFfmpegStatus.Text = "✅ FFmpeg: Listo";
                TxtFfmpegStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#059669"));
                TxtFfmpegPath.Text = ffmpeg;
                BtnDownloadFfmpeg.Content = "🔄 Reinstalar";
            }
            else
            {
                TxtFfmpegStatus.Text = "⚠️ FFmpeg: No encontrado";
                TxtFfmpegStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                TxtFfmpegPath.Text = "Necesario para normalizar volumen y convertir bitrate.";
                BtnDownloadFfmpeg.Content = "⬇ Descargar";
            }

            if (!string.IsNullOrEmpty(ytdlp) && File.Exists(ytdlp))
            {
                TxtYtDlpStatus.Text = "✅ yt-dlp: Listo";
                TxtYtDlpStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#059669"));
                TxtYtDlpPath.Text = ytdlp;
                BtnDownloadYtDlp.Content = "🔄 Actualizar";
            }
            else
            {
                TxtYtDlpStatus.Text = "⚠️ yt-dlp: No encontrado";
                TxtYtDlpStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                TxtYtDlpPath.Text = "Necesario para buscar y sustituir audio limpio desde YouTube.";
                BtnDownloadYtDlp.Content = "⬇ Descargar";
            }
        }

        private void BtnBrowseLibrary_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Selecciona la carpeta principal de tu audioteca MP3",
                InitialDirectory = Directory.Exists(TxtLibraryPath.Text)
                    ? TxtLibraryPath.Text
                    : AppSettings.GetDefaultMusicPath()
            };
            if (dlg.ShowDialog() == true)
            {
                TxtLibraryPath.Text = dlg.FolderName;
            }
        }

        private void BtnClearCache_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(
                "¿Deseas limpiar la caché de la biblioteca?\n\nLa próxima vez que abras o refresques la aplicación se volverán a leer los archivos desde el disco.",
                "Limpiar caché", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                bool deleted = SettingsService.ClearLibraryCache();
                MessageBox.Show(
                    deleted ? "Caché eliminada correctamente." : "No había archivo de caché guardado.",
                    "Caché", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async void BtnDownloadFfmpeg_Click(object sender, RoutedEventArgs e)
        {
            await DownloadToolAsync(isFfmpeg: true);
        }

        private async void BtnDownloadYtDlp_Click(object sender, RoutedEventArgs e)
        {
            await DownloadToolAsync(isFfmpeg: false);
        }

        private async System.Threading.Tasks.Task DownloadToolAsync(bool isFfmpeg)
        {
            _toolCts?.Cancel();
            _toolCts = new CancellationTokenSource();

            BtnDownloadFfmpeg.IsEnabled = false;
            BtnDownloadYtDlp.IsEnabled = false;
            PanelToolProgress.Visibility = Visibility.Visible;
            ProgToolDownload.Value = 0;

            var progress = new Progress<(string Status, double Percent)>(p =>
            {
                TxtToolProgress.Text = p.Status;
                ProgToolDownload.Value = p.Percent;
            });

            try
            {
                if (isFfmpeg)
                {
                    string path = await ToolInstallerService.InstallFfmpegAsync(progress, _toolCts.Token);
                    _customFfmpeg = path;
                }
                else
                {
                    string path = await ToolInstallerService.InstallYtDlpAsync(progress, _toolCts.Token);
                    _customYtDlp = path;
                }
                RefreshToolsStatus();
            }
            catch (OperationCanceledException)
            {
                TxtToolProgress.Text = "Descarga cancelada.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al descargar la herramienta:\n\n{ex.Message}",
                    "Error de descarga", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnDownloadFfmpeg.IsEnabled = true;
                BtnDownloadYtDlp.IsEnabled = true;
                PanelToolProgress.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnBrowseFfmpeg_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Localizar ffmpeg.exe",
                Filter = "Ejecutable FFmpeg (ffmpeg.exe)|ffmpeg.exe|Todos los ejecutables (*.exe)|*.exe"
            };
            if (dlg.ShowDialog() == true)
            {
                _customFfmpeg = dlg.FileName;
                RefreshToolsStatus();
            }
        }

        private void BtnBrowseYtDlp_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Localizar yt-dlp.exe",
                Filter = "Ejecutable yt-dlp (yt-dlp.exe)|yt-dlp.exe|Todos los ejecutables (*.exe)|*.exe"
            };
            if (dlg.ShowDialog() == true)
            {
                _customYtDlp = dlg.FileName;
                RefreshToolsStatus();
            }
        }

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            BtnCheckUpdates.IsEnabled = false;
            TxtUpdateStatus.Visibility = Visibility.Visible;
            TxtUpdateStatus.Text = "Comprobando actualizaciones en GitHub...";

            var result = await UpdateService.CheckForUpdatesAsync();
            TxtUpdateStatus.Text = result.Message;

            if (result.Success && result.UpdateAvailable)
            {
                if (string.IsNullOrEmpty(result.AssetDownloadUrl))
                {
                    MessageBox.Show(
                        $"{result.Message}\n\nPuedes descargarla manualmente desde:\n{result.HtmlUrl}",
                        "Actualización disponible", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    string notes = string.IsNullOrWhiteSpace(result.ReleaseNotes)
                        ? ""
                        : $"\n\nNovedades:\n{result.ReleaseNotes}";

                    if (MessageBox.Show(
                        $"Hay una nueva versión disponible: v{result.LatestVersion} (actual: v{result.CurrentVersion}).{notes}\n\n¿Deseas descargarla e instalarla ahora?",
                        "Actualización disponible", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        await ApplyUpdateAsync(result);
                    }
                }
            }

            BtnCheckUpdates.IsEnabled = true;
        }

        private async System.Threading.Tasks.Task ApplyUpdateAsync(UpdateCheckResult result)
        {
            PanelUpdateProgress.Visibility = Visibility.Visible;
            ProgUpdate.Value = 0;

            var progress = new Progress<(string Status, double Percent)>(p =>
            {
                TxtUpdateProgress.Text = p.Status;
                ProgUpdate.Value = p.Percent;
            });

            try
            {
                await UpdateService.DownloadAndApplyUpdateAsync(result, progress);
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                PanelUpdateProgress.Visibility = Visibility.Collapsed;
                MessageBox.Show($"No se pudo aplicar la actualización:\n\n{ex.Message}",
                    "Error al actualizar", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            string libPath = TxtLibraryPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(libPath))
                libPath = AppSettings.GetDefaultMusicPath();

            var s = SettingsService.Current;
            s.MusicLibraryPath = libPath;
            s.AutoLoadLibraryOnStart = ChkAutoLoadLibrary.IsChecked == true;
            s.UseLoudnormByDefault = ChkDefaultLoudnorm.IsChecked == true;
            s.AutoCheckUpdates = ChkAutoCheckUpdates.IsChecked == true;

            if (CmbLanguage.SelectedItem is ComboBoxItem langItem && langItem.Tag != null)
                s.Language = langItem.Tag.ToString() ?? "es";

            if (CmbRegion.SelectedItem is ComboBoxItem regItem && regItem.Tag != null)
                s.AppleMusicRegion = regItem.Tag.ToString() ?? "both";

            if (CmbDefaultFormat.SelectedItem is ComboBoxItem fmtItem && fmtItem.Tag != null)
                s.DefaultConvertFormat = fmtItem.Tag.ToString() ?? "mp3";

            if (CmbDefaultBitrate.SelectedItem is ComboBoxItem brItem && int.TryParse(brItem.Tag?.ToString(), out int br))
                s.DefaultConvertBitrate = br;

            s.DefaultVolumeTargetIndex = Math.Clamp(CmbDefaultVolume.SelectedIndex, 0, 2);
            s.CustomFfmpegPath = _customFfmpeg;
            s.CustomYtDlpPath = _customYtDlp;

            SettingsService.Save();
            VolumeService.ResetCache();
            DownloadService.ResetCache();

            LibraryPathChanged = !string.Equals(_initialLibraryPath, libPath, StringComparison.OrdinalIgnoreCase);
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            _toolCts?.Cancel();
            DialogResult = false;
            Close();
        }
    }
}
