using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using MP3StudioPro.Models;
using MP3StudioPro.Services;

namespace MP3StudioPro
{
    public partial class MainWindow : Window
    {
        private static readonly Geometry GeomPlay = Geometry.Parse("M 4 2 L 18 10 L 4 18 Z");
        private static readonly Geometry GeomPause = Geometry.Parse("M 3 2 H 7 V 16 H 3 Z M 11 2 H 15 V 16 H 11 Z");
        private bool _isCurrentlyPlaying = false;

        private readonly ObservableCollection<SongItem> _allSongs = new();
        private readonly ObservableCollection<SongItem> _displaySongs = new();
        private readonly HashSet<string> _loadedFolders = new(StringComparer.OrdinalIgnoreCase);
        private SongItem? _currentSong;
        private SongItem? _playingSong;

        private readonly MediaPlayer _player = new();
        private readonly DispatcherTimer _playerTimer = new();
        private bool _isDraggingSlider = false;
        private bool _isUpdatingDetailUi = false;
        private string _baseMusicDirectory;
        private CancellationTokenSource? _coverLoadCts;
        private readonly SemaphoreSlim _cacheSaveLock = new(1, 1);

        public MainWindow()
        {
            InitializeComponent();
            GridSongs.ItemsSource = _displaySongs;

            var appSettings = SettingsService.Load();
            _baseMusicDirectory = !string.IsNullOrWhiteSpace(appSettings.MusicLibraryPath)
                ? appSettings.MusicLibraryPath
                : AppSettings.GetDefaultMusicPath();
            if (!Directory.Exists(_baseMusicDirectory))
            {
                try { Directory.CreateDirectory(_baseMusicDirectory); } catch { }
            }
            _loadedFolders.Add(_baseMusicDirectory);

            if (CmbTargetVolume != null)
                CmbTargetVolume.SelectedIndex = Math.Clamp(appSettings.DefaultVolumeTargetIndex, 0, 2);
            if (ChkUseLoudnorm != null)
                ChkUseLoudnorm.IsChecked = appSettings.UseLoudnormByDefault;

            _playerTimer.Interval = TimeSpan.FromMilliseconds(500);
            _playerTimer.Tick += PlayerTimer_Tick;

            SldPosition.PreviewMouseLeftButtonDown += (s, e) => _isDraggingSlider = true;
            SldPosition.PreviewMouseLeftButtonUp += (s, e) => _isDraggingSlider = false;

            _player.MediaEnded += (s, e) =>
            {
                _playerTimer.Stop();
                SetPlayState(false);
                SldPosition.Value = 0;
                TxtCurrentTime.Text = "00:00";
            };

            Closing += MainWindow_Closing;
            Loaded += MainWindow_Loaded;
            LoadLibraryCache();
            UpdateConvertBitrateButton();
            UpdateGridColumnHeaders();
            UpdateGlobalStatus();
        }

        private void UpdateGridColumnHeaders()
        {
            if (GridSongs?.Columns == null || GridSongs.Columns.Count < 13) return;
            string[] keys =
            {
                "", // 0: checkbox
                "Str_ColCover",
                "Str_ColTitle",
                "Str_ColArtist",
                "Str_ColAlbum",
                "Str_ColTrack",
                "Str_ColYear",
                "Str_ColDuration",
                "Str_ColBitrate",
                "Str_ColLyrics",
                "Str_ColVolume",
                "Str_ColStatus",
                "Str_ColFile"
            };
            for (int i = 1; i < keys.Length; i++)
            {
                GridSongs.Columns[i].Header = LocalizationService.Get(keys[i]);
            }
        }

        private void UpdateConvertBitrateButton()
        {
            if (BtnBatchConvertBitrate == null) return;
            int br = SettingsService.Current.DefaultConvertBitrate;
            BtnBatchConvertBitrate.Content = LocalizationService.Format("Str_BtnConvertBitrateFmt", br);
            BtnBatchConvertBitrate.ToolTip = LocalizationService.Format("Str_TipConvertBitrateFmt", br);
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            var s = SettingsService.Current;

            if (s.AutoLoadLibraryOnStart && _allSongs.Count == 0 && Directory.Exists(_baseMusicDirectory))
            {
                await AddFilesOrDirectoriesAsync(new[] { _baseMusicDirectory });
            }

            if (s.AutoCheckUpdates)
            {
                _ = CheckForUpdatesSilentlyAsync();
            }
        }

        private async Task CheckForUpdatesSilentlyAsync()
        {
            var result = await UpdateService.CheckForUpdatesAsync();
            if (!result.Success || !result.UpdateAvailable) return;

            await Dispatcher.InvokeAsync(async () =>
            {
                if (string.IsNullOrEmpty(result.AssetDownloadUrl))
                {
                    MessageBox.Show(
                        $"{result.Message}\n\nPuedes descargarla en:\n{result.HtmlUrl}",
                        "Actualización disponible", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (MessageBox.Show(
                    $"Hay una nueva versión disponible de MP3 Studio Pro: v{result.LatestVersion} (actual: v{result.CurrentVersion}).\n\n¿Deseas descargarla e instalarla ahora?",
                    "Actualización disponible", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    ProgOperations.Visibility = Visibility.Visible;
                    ProgOperations.Maximum = 100;
                    ProgOperations.Value = 0;

                    var progress = new Progress<(string Status, double Percent)>(p =>
                    {
                        TxtGlobalStatus.Text = p.Status;
                        ProgOperations.Value = p.Percent;
                    });

                    try
                    {
                        await UpdateService.DownloadAndApplyUpdateAsync(result, progress);
                        Application.Current.Shutdown();
                    }
                    catch (Exception ex)
                    {
                        ProgOperations.Visibility = Visibility.Collapsed;
                        UpdateGlobalStatus();
                        MessageBox.Show($"Error al aplicar la actualización:\n{ex.Message}",
                            "Error al actualizar", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            });
        }

        private async void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SettingsWindow { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                var s = SettingsService.Current;
                LocalizationService.ApplyLanguage(s.Language);
                UpdateConvertBitrateButton();
                UpdateGridColumnHeaders();
                UpdateGlobalStatus();
                if (_playingSong == null)
                {
                    TxtNowPlayingTitle.Text = LocalizationService.Get("Str_PlayerIdleTitle");
                    TxtNowPlayingArtist.Text = LocalizationService.Get("Str_PlayerIdleSub");
                }
                _baseMusicDirectory = s.MusicLibraryPath;
                if (CmbTargetVolume != null)
                    CmbTargetVolume.SelectedIndex = Math.Clamp(s.DefaultVolumeTargetIndex, 0, 2);
                if (ChkUseLoudnorm != null)
                    ChkUseLoudnorm.IsChecked = s.UseLoudnormByDefault;

                if (dlg.LibraryPathChanged && Directory.Exists(_baseMusicDirectory))
                {
                    _loadedFolders.Clear();
                    _loadedFolders.Add(_baseMusicDirectory);
                    if (MessageBox.Show(
                        $"Has cambiado la ubicación de la audioteca a:\n{_baseMusicDirectory}\n\n¿Deseas cargar las canciones de esta carpeta ahora?",
                        "Audioteca actualizada", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        _allSongs.Clear();
                        _displaySongs.Clear();
                        await AddFilesOrDirectoriesAsync(new[] { _baseMusicDirectory });
                    }
                }
            }
        }

        private void SetPlayState(bool isPlaying)
        {
            _isCurrentlyPlaying = isPlaying;
            if (PathPlayPause != null)
            {
                PathPlayPause.Data = isPlaying ? GeomPause : GeomPlay;
                PathPlayPause.Margin = isPlaying ? new Thickness(0) : new Thickness(1, 0, 0, 0);
            }
        }

        #region Drag and Drop & Carga de Archivos

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effects = DragDropEffects.Copy;
            else
                e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0)
                {
                    _ = AddFilesOrDirectoriesAsync(files);
                }
            }
        }

        private void BtnAddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Seleccionar Archivos de Audio MP3",
                Filter = "Archivos de Audio (*.mp3;*.m4a;*.flac;*.wav)|*.mp3;*.m4a;*.flac;*.wav|Todos los archivos (*.*)|*.*",
                Multiselect = true
            };

            if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
            {
                _ = AddFilesOrDirectoriesAsync(dlg.FileNames);
            }
        }

        private void BtnAddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Seleccionar Carpeta con Canciones MP3"
            };

            if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.FolderName))
            {
                _ = AddFilesOrDirectoriesAsync(new[] { dlg.FolderName });
            }
        }

        private async Task AddFilesOrDirectoriesAsync(string[] paths)
        {
            ProgOperations.Visibility = Visibility.Visible;
            TxtGlobalStatus.Text = "Escaneando archivos...";

            foreach (var path in paths)
            {
                if (Directory.Exists(path))
                {
                    _loadedFolders.Add(Path.GetFullPath(path));
                }
                else if (File.Exists(path))
                {
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        _loadedFolders.Add(Path.GetFullPath(dir));
                    }
                }
            }

            var mp3Paths = new List<string>();

            await Task.Run(() =>
            {
                foreach (var path in paths)
                {
                    if (File.Exists(path))
                    {
                        string ext = Path.GetExtension(path).ToLowerInvariant();
                        if (ext is ".mp3" or ".m4a" or ".flac" or ".wav")
                        {
                            mp3Paths.Add(path);
                        }
                    }
                    else if (Directory.Exists(path))
                    {
                        try
                        {
                            var files = Directory.GetFiles(path, "*.*", SearchOption.AllDirectories)
                                .Where(f =>
                                {
                                    string ext = Path.GetExtension(f).ToLowerInvariant();
                                    return ext is ".mp3" or ".m4a" or ".flac" or ".wav";
                                });
                            mp3Paths.AddRange(files);
                        }
                        catch { }
                    }
                }
            });

            // Evitar duplicados normalizando rutas completas
            var existingPaths = new HashSet<string>(_allSongs.Select(s => Path.GetFullPath(s.FilePath).TrimEnd('\\', '/')), StringComparer.OrdinalIgnoreCase);
            var toLoad = mp3Paths
                .Where(p => !existingPaths.Contains(Path.GetFullPath(p).TrimEnd('\\', '/')))
                .GroupBy(p => Path.GetFullPath(p).TrimEnd('\\', '/'), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (toLoad.Count == 0)
            {
                ProgOperations.Visibility = Visibility.Collapsed;
                UpdateGlobalStatus();
                if (mp3Paths.Count > 0)
                {
                    MessageBox.Show("Todas las canciones seleccionadas ya están presentes en la lista.\nNo se han añadido duplicados.", "Sin Duplicados", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            ProgOperations.Maximum = toLoad.Count;
            ProgOperations.Value = 0;

            int count = 0;
            foreach (var p in toLoad)
            {
                count++;
                TxtGlobalStatus.Text = $"Cargando metadatos ({count}/{toLoad.Count})...";
                ProgOperations.Value = count;

                SongItem? item = null;
                await Task.Run(() =>
                {
                    item = SongItem.FromFile(p);
                });

                if (item != null)
                {
                    _allSongs.Add(item);
                }
            }

            ApplyFilter();
            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();
            _ = Task.Run(SaveLibraryCache);

            if (GridSongs.SelectedItem == null && _displaySongs.Count > 0)
            {
                GridSongs.SelectedIndex = 0;
            }
        }

        private async void BtnRefreshLibrary_Click(object sender, RoutedEventArgs e)
        {
            await RefreshLibraryAsync();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5)
            {
                e.Handled = true;
                _ = RefreshLibraryAsync();
            }
        }

        private async Task RefreshLibraryAsync()
        {
            TxtGlobalStatus.Text = LocalizationService.Get("Str_SyncingLibrary");
            ProgOperations.Visibility = Visibility.Visible;
            if (BusyOverlay != null)
            {
                TxtBusyOverlay.Text = LocalizationService.Get("Str_SyncingLibrary");
                BusyOverlay.Visibility = Visibility.Visible;
            }

            int removedCount = 0;
            int addedCount = 0;

            try
            {
                // 1. Quitar canciones cuyos archivos hayan sido borrados externamente (en segundo plano para no congelar la UI)
                var snapshot = _allSongs.ToList();
                var missingSongs = await Task.Run(() => snapshot.Where(s => !File.Exists(s.FilePath)).ToList());
            foreach (var missing in missingSongs)
            {
                if (_playingSong == missing) StopPlayback();
                _allSongs.Remove(missing);
                _displaySongs.Remove(missing);
                if (_currentSong == missing)
                {
                    _currentSong = null;
                    ClearDetailPanel();
                }
                removedCount++;
            }

            // 2. Recopilar carpetas a escanear
            var foldersToScan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var f in _loadedFolders)
            {
                if (Directory.Exists(f)) foldersToScan.Add(Path.GetFullPath(f));
            }

            if (!string.IsNullOrWhiteSpace(_baseMusicDirectory) && Directory.Exists(_baseMusicDirectory))
            {
                foldersToScan.Add(Path.GetFullPath(_baseMusicDirectory));
            }

            foreach (var s in _allSongs)
            {
                string? dir = Path.GetDirectoryName(s.FilePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    foldersToScan.Add(Path.GetFullPath(dir));
                }
            }

            if (foldersToScan.Count == 0)
            {
                ProgOperations.Visibility = Visibility.Collapsed;
                UpdateGlobalStatus();
                MessageBox.Show("No hay carpetas activas para refrescar.\n\nUtiliza 'Añadir Carpeta...' o configura la 'Carpeta Base de Música' para sincronizar tu colección.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 3. Buscar nuevos archivos de audio en las carpetas
            var existingPaths = new HashSet<string>(_allSongs.Select(s => Path.GetFullPath(s.FilePath).TrimEnd('\\', '/')), StringComparer.OrdinalIgnoreCase);
            var newFiles = new List<string>();

            await Task.Run(() =>
            {
                foreach (var folder in foldersToScan)
                {
                    try
                    {
                        var found = Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories)
                            .Where(f =>
                            {
                                string ext = Path.GetExtension(f).ToLowerInvariant();
                                return ext is ".mp3" or ".m4a" or ".flac" or ".wav";
                            });

                        foreach (var file in found)
                        {
                            string norm = Path.GetFullPath(file).TrimEnd('\\', '/');
                            if (!existingPaths.Contains(norm))
                            {
                                existingPaths.Add(norm);
                                newFiles.Add(file);
                            }
                        }
                    }
                    catch { }
                }
            });

            if (newFiles.Count > 0)
            {
                ProgOperations.Maximum = newFiles.Count;
                ProgOperations.Value = 0;

                for (int i = 0; i < newFiles.Count; i++)
                {
                    string p = newFiles[i];
                    TxtGlobalStatus.Text = $"Cargando canciones nuevas ({i + 1}/{newFiles.Count})...";
                    ProgOperations.Value = i + 1;

                    SongItem? item = null;
                    await Task.Run(() =>
                    {
                        item = SongItem.FromFile(p);
                    });

                    if (item != null)
                    {
                        _allSongs.Add(item);
                        addedCount++;
                    }
                }
            }

                ApplyFilter();
                UpdateGlobalStatus();
                _ = Task.Run(SaveLibraryCache);
            }
            finally
            {
                ProgOperations.Visibility = Visibility.Collapsed;
                if (BusyOverlay != null) BusyOverlay.Visibility = Visibility.Collapsed;
            }

            if (addedCount > 0 || removedCount > 0)
            {
                string msg = "✓ Sincronización de biblioteca completada:";
                if (addedCount > 0) msg += $"\n• {addedCount} canción(es) nueva(s) agregada(s) a la lista.";
                if (removedCount > 0) msg += $"\n• {removedCount} canción(es) eliminada(s) del disco retirada(s).";
                MessageBox.Show(msg, "Biblioteca Sincronizada", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show("✓ Tu biblioteca ya está completamente sincronizada con el disco.\n\nNo se detectaron canciones nuevas ni eliminadas.", "Biblioteca al Día", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnClearList_Click(object sender, RoutedEventArgs e)
        {
            _coverLoadCts?.Cancel();
            StopPlayback();
            _allSongs.Clear();
            _displaySongs.Clear();
            _loadedFolders.Clear();
            _currentSong = null;
            ClearDetailPanel();
            UpdateGlobalStatus();
            DeleteLibraryCache();
        }

        #endregion

        #region Persistencia y Caché de Biblioteca

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            _coverLoadCts?.Cancel();
            _coverLoadCts?.Dispose();
            _coverLoadCts = null;
            StopPlayback();
            if (_allSongs.Count > 0)
            {
                SaveLibraryCacheInternal();
            }
        }

        private void LoadLibraryCache()
        {
            try
            {
                string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MP3StudioPro");
                string cacheFile = Path.Combine(cacheDir, "library_cache.json");

                if (!File.Exists(cacheFile)) return;

                string json = File.ReadAllText(cacheFile);
                var options = new System.Text.Json.JsonSerializerOptions
                {
                    NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
                };
                var cache = System.Text.Json.JsonSerializer.Deserialize<LibraryCache>(json, options);
                if (cache == null || cache.Songs == null || cache.Songs.Count == 0) return;

                if (!string.IsNullOrEmpty(cache.BaseMusicDirectory) && Directory.Exists(cache.BaseMusicDirectory))
                {
                    _baseMusicDirectory = cache.BaseMusicDirectory;
                }

                if (cache.LoadedFolders != null)
                {
                    foreach (var f in cache.LoadedFolders)
                    {
                        if (Directory.Exists(f)) _loadedFolders.Add(f);
                    }
                }

                _allSongs.Clear();
                foreach (var dto in cache.Songs)
                {
                    if (File.Exists(dto.FilePath))
                    {
                        _allSongs.Add(SongItem.FromCacheDto(dto));
                    }
                }

                ApplyFilter();
                UpdateGlobalStatus();
                TxtGlobalStatus.Text = $"{_allSongs.Count} canciones restauradas de la biblioteca";

                // Iniciar la carga progresiva de carátulas en segundo plano
                StartProgressiveCoverLoading();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error cargando caché: {ex.Message}");
            }
        }

        private static string GetLocalCoverCachePath(string filePath)
        {
            string coversDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MP3StudioPro", "covers");
            if (!Directory.Exists(coversDir))
            {
                Directory.CreateDirectory(coversDir);
            }
            string hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(filePath.ToLowerInvariant())));
            return Path.Combine(coversDir, $"{hash}.jpg");
        }

        private static void SaveLocalCoverCache(string filePath, byte[]? bytes)
        {
            try
            {
                if (bytes == null || bytes.Length == 0) return;
                string localCache = GetLocalCoverCachePath(filePath);
                File.WriteAllBytes(localCache, bytes);
            }
            catch { }
        }

        private static void DeleteLocalCoverCache(string filePath)
        {
            try
            {
                string localCache = GetLocalCoverCachePath(filePath);
                if (File.Exists(localCache)) File.Delete(localCache);
            }
            catch { }
        }

        private void StartProgressiveCoverLoading()
        {
            _coverLoadCts?.Cancel();
            _coverLoadCts?.Dispose();
            _coverLoadCts = new CancellationTokenSource();
            var token = _coverLoadCts.Token;

            List<SongItem> songsToLoad;
            lock (_allSongs)
            {
                var displayList = _displaySongs.Where(s => s.HasCover && s.CoverImage == null).ToList();
                var remaining = _allSongs.Where(s => s.HasCover && s.CoverImage == null && !displayList.Contains(s)).ToList();
                songsToLoad = displayList.Concat(remaining).ToList();
            }

            if (songsToLoad.Count == 0) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    int count = 0;
                    foreach (var song in songsToLoad)
                    {
                        if (token.IsCancellationRequested) break;
                        if (song.CoverImage != null) continue;

                        try
                        {
                            string localCache = GetLocalCoverCachePath(song.FilePath);
                            byte[]? rawBytes = null;
                            BitmapImage? frozenBmp = null;

                            // 1. Probar desde caché local en SSD ultrarrápido
                            if (File.Exists(localCache))
                            {
                                try
                                {
                                    rawBytes = await File.ReadAllBytesAsync(localCache, token);
                                    if (rawBytes != null && rawBytes.Length > 0)
                                    {
                                        frozenBmp = SongItem.CreateFrozenBitmap(rawBytes, 80);
                                    }
                                }
                                catch { }
                            }

                            // 2. Si aún no está en caché local, leer de las etiquetas del archivo
                            if (frozenBmp == null && File.Exists(song.FilePath))
                            {
                                try
                                {
                                    using var file = TagLib.File.Create(song.FilePath);
                                    if (file.Tag.Pictures != null && file.Tag.Pictures.Length > 0)
                                    {
                                        rawBytes = file.Tag.Pictures[0].Data.Data;
                                        if (rawBytes != null && rawBytes.Length > 0)
                                        {
                                            frozenBmp = SongItem.CreateFrozenBitmap(rawBytes, 80);
                                            SaveLocalCoverCache(song.FilePath, rawBytes);
                                        }
                                    }
                                    else
                                    {
                                        _ = Dispatcher.InvokeAsync(() => song.HasCover = false,
                                            System.Windows.Threading.DispatcherPriority.Background);
                                    }
                                }
                                catch { }
                            }

                            // 3. Si se obtuvo carátula, aplicarla suavemente en la UI
                            if (frozenBmp != null)
                            {
                                _ = Dispatcher.InvokeAsync(() =>
                                {
                                    song.SetCoverSilently(rawBytes, frozenBmp);
                                    if (_currentSong == song)
                                    {
                                        ImgDetailCover.Source = frozenBmp;
                                    }
                                }, System.Windows.Threading.DispatcherPriority.Background);
                            }
                        }
                        catch { }

                        count++;

                        // Cadencia suave: primeras 25 (en pantalla) cargan en ~5ms, resto con 12ms para no saturar disco/red
                        int delay = count <= 25 ? 5 : 12;
                        await Task.Delay(delay, token);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error en carga progresiva: {ex.Message}");
                }
            }, token);
        }

        private void SaveLibraryCache()
        {
            if (_allSongs.Count == 0) return;
            SaveLibraryCacheInternal();
        }

        private void SaveLibraryCacheInternal()
        {
            _cacheSaveLock.Wait();
            try
            {
                List<CachedSongDto> snapshot;
                string baseDir;
                List<string> folders;

                if (Dispatcher.CheckAccess())
                {
                    snapshot = _allSongs.Select(s => s.ToCacheDto()).ToList();
                    baseDir = _baseMusicDirectory;
                    folders = _loadedFolders.ToList();
                }
                else
                {
                    snapshot = Dispatcher.Invoke(() => _allSongs.Select(s => s.ToCacheDto()).ToList());
                    baseDir = Dispatcher.Invoke(() => _baseMusicDirectory);
                    folders = Dispatcher.Invoke(() => _loadedFolders.ToList());
                }

                if (snapshot.Count == 0) return;

                string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MP3StudioPro");
                Directory.CreateDirectory(cacheDir);
                string cacheFile = Path.Combine(cacheDir, "library_cache.json");

                var cache = new LibraryCache
                {
                    BaseMusicDirectory = baseDir,
                    LoadedFolders = folders,
                    Songs = snapshot
                };

                var options = new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = false,
                    NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
                };
                string json = System.Text.Json.JsonSerializer.Serialize(cache, options);
                File.WriteAllText(cacheFile, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error guardando caché: {ex.Message}");
            }
            finally
            {
                _cacheSaveLock.Release();
            }
        }

        private void DeleteLibraryCache()
        {
            try
            {
                string cacheFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MP3StudioPro", "library_cache.json");
                if (File.Exists(cacheFile))
                {
                    File.Delete(cacheFile);
                }
            }
            catch { }
        }

        #endregion

        #region Cazador de Duplicados

        private void BtnFindDuplicates_Click(object sender, RoutedEventArgs e)
        {
            if (_allSongs.Count == 0)
            {
                MessageBox.Show("Carga primero canciones en la biblioteca para buscar duplicados.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new DuplicateHunterWindow(_allSongs)
            {
                Owner = this
            };

            if (dlg.ShowDialog() == true || dlg.DeletedSongs.Count > 0)
            {
                foreach (var deleted in dlg.DeletedSongs)
                {
                    if (_playingSong == deleted) StopPlayback();
                    _allSongs.Remove(deleted);
                    _displaySongs.Remove(deleted);
                    if (_currentSong == deleted)
                    {
                        _currentSong = null;
                        ClearDetailPanel();
                    }
                }

                ApplyFilter();
                UpdateGlobalStatus();
                _ = Task.Run(SaveLibraryCache);
            }
        }

        #endregion

        #region Búsqueda y Selección

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (BtnClearSearch != null)
                BtnClearSearch.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Collapsed : Visibility.Visible;
            ApplyFilter();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtSearch.Text = string.Empty;
            TxtSearch.Focus();
        }

        private void ApplyFilter()
        {
            string query = TxtSearch?.Text?.Trim().ToLowerInvariant() ?? "";
            _displaySongs.Clear();

            var filtered = string.IsNullOrEmpty(query)
                ? _allSongs
                : _allSongs.Where(s =>
                    (s.Title?.ToLowerInvariant().Contains(query) ?? false) ||
                    (s.Artist?.ToLowerInvariant().Contains(query) ?? false) ||
                    (s.Album?.ToLowerInvariant().Contains(query) ?? false) ||
                    (s.FileName?.ToLowerInvariant().Contains(query) ?? false));

            foreach (var item in filtered
                .OrderBy(s => s.Artist ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(s => s.Title ?? string.Empty, StringComparer.CurrentCultureIgnoreCase))
            {
                _displaySongs.Add(item);
            }

            if (GridSongs?.Columns != null && GridSongs.Columns.Count > 3)
            {
                foreach (var col in GridSongs.Columns) col.SortDirection = null;
                GridSongs.Columns[3].SortDirection = System.ComponentModel.ListSortDirection.Ascending;
            }

            UpdateGlobalStatus();
        }

        private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var s in _displaySongs) s.IsSelected = true;
            UpdateGlobalStatus();
        }

        private void ChkSelectAllHeader_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.CheckBox chk)
            {
                bool check = chk.IsChecked == true;
                foreach (var s in _displaySongs) s.IsSelected = check;
                UpdateGlobalStatus();
            }
        }

        private void BtnDeselectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var s in _allSongs) s.IsSelected = false;
            UpdateGlobalStatus();
        }

        private void GridSongs_CellEditEnding(object sender, System.Windows.Controls.DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != System.Windows.Controls.DataGridEditAction.Commit) return;
            if (e.Row.Item is not SongItem song) return;

            if (e.EditingElement is System.Windows.Controls.TextBox tb)
            {
                tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            }

            if (_currentSong == song)
            {
                LoadSongIntoDetail(song);
            }

            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    if (_playingSong == song)
                    {
                        StopPlayback();
                        await Task.Delay(200);
                    }

                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try
                        {
                            song.SaveTags();
                            break;
                        }
                        catch (IOException) when (attempt < 3)
                        {
                            await Task.Delay(150);
                        }
                    }

                    if (_currentSong == song) LoadSongIntoDetail(song);
                    TxtGlobalStatus.Text = $"✓ Guardado: {song.Artist} - {song.Title}";
                    _ = Task.Run(SaveLibraryCache);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error al guardar: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void UpdateGlobalStatus()
        {
            int total = _allSongs.Count;
            int sel = _allSongs.Count(s => s.IsSelected);
            TxtGlobalStatus.Text = LocalizationService.Format("Str_StatusSummaryFmt", total, sel);
            if (EmptyStatePanel != null)
                EmptyStatePanel.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Library_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private async void Library_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
                paths.Length > 0)
            {
                await AddFilesOrDirectoriesAsync(paths);
            }
        }

        #endregion

        #region Panel de Detalle y Edición

        private void GridSongs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_currentSong != null && !_isUpdatingDetailUi)
            {
                SyncDetailToSong(_currentSong);
                if (_currentSong.IsDirty)
                {
                    try { _currentSong.SaveTags(); } catch { }
                }
            }

            if (GridSongs.SelectedItem is SongItem item)
            {
                LoadSongIntoDetail(item);
            }
        }

        private void LoadSongIntoDetail(SongItem item)
        {
            _isUpdatingDetailUi = true;
            _currentSong = item;

            TxtDetailSongName.Text = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.FileName;
            TxtDetailFileName.Text = item.FileName;

            // Cargar carátula bajo demanda si proviene de la caché y aún no está en memoria
            if (item.CoverImage == null && item.HasCover && File.Exists(item.FilePath))
            {
                try
                {
                    string localCache = GetLocalCoverCachePath(item.FilePath);
                    byte[]? bytes = null;
                    if (File.Exists(localCache))
                    {
                        try { bytes = File.ReadAllBytes(localCache); } catch { }
                    }
                    if (bytes == null || bytes.Length == 0)
                    {
                        using var file = TagLib.File.Create(item.FilePath);
                        if (file.Tag.Pictures != null && file.Tag.Pictures.Length > 0)
                        {
                            bytes = file.Tag.Pictures[0].Data.Data;
                            SaveLocalCoverCache(item.FilePath, bytes);
                        }
                    }
                    if (bytes != null && bytes.Length > 0)
                    {
                        item.SetCoverSilently(bytes, SongItem.CreateFrozenBitmap(bytes, 140));
                    }
                }
                catch { }
            }

            ImgDetailCover.Source = item.CoverImage;

            // Metadatos
            TxtEditTitle.Text = item.Title;
            TxtEditArtist.Text = item.Artist;
            TxtEditAlbum.Text = item.Album;
            TxtEditTrack.Text = item.Track > 0 ? item.Track.ToString() : "";
            TxtEditTrackTotal.Text = item.TrackTotal > 0 ? item.TrackTotal.ToString() : "";
            TxtEditYear.Text = item.Year > 0 ? item.Year.ToString() : "";
            TxtEditGenre.Text = item.Genre;
            TxtEditComment.Text = item.Comment;

            // Letras
            TxtEditLyrics.Text = item.Lyrics;

            // Renombrado preview
            UpdateRenamePreview();

            // Volumen
            TxtVolumeAnalysis.Text = !string.IsNullOrEmpty(item.VolumeInfo) ? item.VolumeInfo : "No analizado";

            _isUpdatingDetailUi = false;
        }

        private void ClearDetailPanel()
        {
            _isUpdatingDetailUi = true;
            TxtDetailSongName.Text = "Selecciona una canción";
            TxtDetailFileName.Text = "Para editar metadatos, letras o volumen";
            ImgDetailCover.Source = null;

            TxtEditTitle.Text = "";
            TxtEditArtist.Text = "";
            TxtEditAlbum.Text = "";
            TxtEditTrack.Text = "";
            TxtEditTrackTotal.Text = "";
            TxtEditYear.Text = "";
            TxtEditGenre.Text = "";
            TxtEditComment.Text = "";
            TxtEditLyrics.Text = "";
            TxtRenamePreview.Text = "";
            TxtVolumeAnalysis.Text = "No analizado";
            _isUpdatingDetailUi = false;
        }

        private void SyncDetailToSong(SongItem item)
        {
            if (_isUpdatingDetailUi || item == null) return;

            item.Title = TxtEditTitle.Text.Trim();
            item.Artist = TxtEditArtist.Text.Trim();
            item.Album = TxtEditAlbum.Text.Trim();

            if (uint.TryParse(TxtEditTrack.Text.Trim(), out uint tr)) item.Track = tr; else item.Track = 0;
            if (uint.TryParse(TxtEditTrackTotal.Text.Trim(), out uint tt)) item.TrackTotal = tt; else item.TrackTotal = 0;
            if (uint.TryParse(TxtEditYear.Text.Trim(), out uint yr)) item.Year = yr; else item.Year = 0;

            item.Genre = TxtEditGenre.Text.Trim();
            item.Comment = TxtEditComment.Text.Trim();
            item.Lyrics = TxtEditLyrics.Text;

            TxtDetailSongName.Text = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.FileName;
        }

        private void DetailField_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingDetailUi || _currentSong == null) return;
            SyncDetailToSong(_currentSong);
            if (_currentSong.IsDirty)
            {
                try
                {
                    if (_playingSong == _currentSong) StopPlayback();
                    _currentSong.SaveTags();
                    GridSongs.Items.Refresh();
                }
                catch { }
            }
        }

        private void BorderDetailCover_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_currentSong == null || (!_currentSong.HasCover && _currentSong.CoverBytes == null))
                return;

            try
            {
                byte[]? bytes = _currentSong.CoverBytes;

                // Si no están los bytes completos en memoria, intentar leer de caché local o del archivo original
                if ((bytes == null || bytes.Length == 0) && File.Exists(_currentSong.FilePath))
                {
                    string localCache = GetLocalCoverCachePath(_currentSong.FilePath);
                    if (File.Exists(localCache))
                    {
                        try { bytes = File.ReadAllBytes(localCache); } catch { }
                    }
                    if (bytes == null || bytes.Length == 0)
                    {
                        using var file = TagLib.File.Create(_currentSong.FilePath);
                        if (file.Tag.Pictures != null && file.Tag.Pictures.Length > 0)
                        {
                            bytes = file.Tag.Pictures[0].Data.Data;
                        }
                    }
                }

                if (bytes == null || bytes.Length == 0) return;

                // Decodificar en resolución completa original
                var fullBmp = new BitmapImage();
                fullBmp.BeginInit();
                fullBmp.StreamSource = new MemoryStream(bytes);
                fullBmp.CacheOption = BitmapCacheOption.OnLoad;
                fullBmp.EndInit();
                fullBmp.Freeze();

                string infoText = $"{_currentSong.Artist} — {_currentSong.Title}";
                if (!string.IsNullOrWhiteSpace(_currentSong.Album))
                    infoText += $"  ·  {_currentSong.Album}";
                string resText = $"{fullBmp.PixelWidth} × {fullBmp.PixelHeight} px";

                var viewer = new Window
                {
                    Title = $"Carátula — {_currentSong.Title}",
                    Icon = this.Icon,
                    Width = 650,
                    Height = 710,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    ResizeMode = ResizeMode.CanResize,
                    Background = new SolidColorBrush(Color.FromRgb(248, 250, 252))
                };

                var root = new Grid { Margin = new Thickness(20) };
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var imgBorder = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                    BorderThickness = new Thickness(1),
                    ClipToBounds = true,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var imgControl = new Image
                {
                    Source = fullBmp,
                    MaxWidth = 600,
                    MaxHeight = 600,
                    Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapScalingMode(imgControl, BitmapScalingMode.HighQuality);
                imgBorder.Child = imgControl;

                var footer = new StackPanel
                {
                    Margin = new Thickness(0, 14, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                footer.Children.Add(new TextBlock
                {
                    Text = infoText,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                footer.Children.Add(new TextBlock
                {
                    Text = $"Resolución original: {resText}  ·  (Pulsa ESC o haz clic en la imagen para cerrar)",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                });

                Grid.SetRow(imgBorder, 0);
                Grid.SetRow(footer, 1);
                root.Children.Add(imgBorder);
                root.Children.Add(footer);

                viewer.Content = root;
                viewer.PreviewKeyDown += (s, args) =>
                {
                    if (args.Key == Key.Escape) viewer.Close();
                };
                imgBorder.MouseLeftButtonUp += (s, args) => viewer.Close();

                viewer.ShowDialog();
            }
            catch { }
        }

        private void BtnChangeCover_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;

            var dlg = new OpenFileDialog
            {
                Title = "Seleccionar Imagen de Carátula",
                Filter = "Imágenes (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp|Todos los archivos (*.*)|*.*"
            };

            if (dlg.ShowDialog() == true && File.Exists(dlg.FileName))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(dlg.FileName);
                    var selectedSongs = _allSongs.Where(s => s.IsSelected).ToList();

                    if (selectedSongs.Count > 1)
                    {
                        var ask = MessageBox.Show(
                            $"Tienes {selectedSongs.Count} canciones seleccionadas en la lista.\n\n" +
                            $"¿Deseas aplicar y guardar esta carátula en TODAS las {selectedSongs.Count} canciones seleccionadas?\n\n" +
                            $"(Pulsa 'Sí' para aplicarla a todas las seleccionadas, o 'No' para aplicarla únicamente a la canción actual '{_currentSong.Title}')",
                            "Aplicar Carátula Masiva", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

                        if (ask == MessageBoxResult.Cancel) return;

                        if (ask == MessageBoxResult.Yes)
                        {
                            foreach (var s in selectedSongs)
                            {
                                if (_playingSong == s) StopPlayback();
                                s.CoverBytes = bytes;
                                s.SaveTags();
                                SaveLocalCoverCache(s.FilePath, bytes);
                            }
                            ImgDetailCover.Source = _currentSong.CoverImage;
                            MessageBox.Show($"✓ Carátula aplicada y guardada permanentemente en las {selectedSongs.Count} canciones seleccionadas.", "Carátula Aplicada", MessageBoxButton.OK, MessageBoxImage.Information);
                            return;
                        }
                    }

                    if (_playingSong == _currentSong) StopPlayback();
                    _currentSong.CoverBytes = bytes;
                    _currentSong.SaveTags();
                    SaveLocalCoverCache(_currentSong.FilePath, bytes);
                    ImgDetailCover.Source = _currentSong.CoverImage;
                    MessageBox.Show("✓ Carátula aplicada y guardada permanentemente en el archivo MP3.", "Carátula Guardada", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error al cargar o guardar la imagen:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnRemoveCover_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            _currentSong.CoverBytes = null;
            ImgDetailCover.Source = null;
            DeleteLocalCoverCache(_currentSong.FilePath);
            try
            {
                if (_playingSong == _currentSong) StopPlayback();
                _currentSong.SaveTags();
                GridSongs.Items.Refresh();
            }
            catch { }
        }

        private void BtnSaveSingleSong_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            SyncDetailToSong(_currentSong);

            try
            {
                _currentSong.SaveTags();
                MessageBox.Show($"Metadatos guardados con éxito en:\n{_currentSong.FileName}", "Guardado Exitoso", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"No se pudieron guardar los metadatos:\n{ex.Message}", "Error al Guardar", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnSaveAll_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong != null) SyncDetailToSong(_currentSong);

            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0) targets = _allSongs.Where(s => s.IsDirty).ToList();

            if (targets.Count == 0)
            {
                MessageBox.Show("No hay canciones seleccionadas ni con cambios pendientes para guardar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ProgOperations.Visibility = Visibility.Visible;
            ProgOperations.Maximum = targets.Count;
            ProgOperations.Value = 0;

            int saved = 0;
            int errors = 0;

            await Task.Run(() =>
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    var song = targets[i];
                    try
                    {
                        song.SaveTags();
                        saved++;
                    }
                    catch
                    {
                        errors++;
                    }

                    int current = i + 1;
                    Dispatcher.Invoke(() =>
                    {
                        ProgOperations.Value = current;
                        TxtGlobalStatus.Text = $"Guardando cambios ({current}/{targets.Count})...";
                    });
                }
            });

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();

            MessageBox.Show($"Proceso de guardado finalizado.\n\n✓ {saved} canciones actualizadas correctamente." + (errors > 0 ? $"\n⚠ {errors} canciones no se pudieron guardar." : ""),
                "Guardado Masivo", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnAutoTags_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0 && _currentSong != null) targets = new List<SongItem> { _currentSong };

            if (targets.Count == 0)
            {
                MessageBox.Show("Selecciona al menos una canción para autocompletar sus etiquetas.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            foreach (var song in targets)
            {
                song.GuessTagsFromFileName();
                try { song.SaveTags(); } catch { }
            }

            if (_currentSong != null) LoadSongIntoDetail(_currentSong);
            GridSongs.Items.Refresh();
            MessageBox.Show($"Se han deducido y guardado directamente en los archivos MP3 las etiquetas de {targets.Count} canciones.", "Auto-Tags Guardados", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async void BtnIdentifySingleCoverOnly_Click(object sender, RoutedEventArgs e)
        {
            await IdentifySingleAsync(coverOnly: true);
        }

        private async void BtnIdentifySingleAlbum_Click(object sender, RoutedEventArgs e)
        {
            await IdentifySingleAsync(coverOnly: false);
        }

        private async Task IdentifySingleAsync(bool coverOnly)
        {
            if (_currentSong == null)
            {
                MessageBox.Show("Selecciona una canción de la lista para identificar su álbum y carátula.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SyncDetailToSong(_currentSong);

            string title = _currentSong.Title;
            string artist = _currentSong.Artist;

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
            {
                MessageBox.Show("Introduce al menos el título o artista para identificar la canción y sus álbumes.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new SelectMatchWindow(title, artist, coverOnly: coverOnly)
            {
                Owner = this
            };

            if (dlg.ShowDialog() == true && dlg.Result != null)
            {
                var match = dlg.Result;
                if (!coverOnly)
                {
                    if (!string.IsNullOrWhiteSpace(match.Album)) _currentSong.Album = match.Album;
                    if (!string.IsNullOrWhiteSpace(match.Artist)) _currentSong.Artist = match.Artist;
                    if (match.Year > 0) _currentSong.Year = match.Year;
                    if (!string.IsNullOrWhiteSpace(match.Genre)) _currentSong.Genre = match.Genre;
                    if (match.TrackNumber > 0) _currentSong.Track = match.TrackNumber;
                    if (match.TrackCount > 0) _currentSong.TrackTotal = match.TrackCount;
                }

                if (match.CoverBytes != null && match.CoverBytes.Length > 0)
                {
                    _currentSong.CoverBytes = match.CoverBytes;
                    SaveLocalCoverCache(_currentSong.FilePath, match.CoverBytes);
                }

                if (_playingSong == _currentSong)
                {
                    StopPlayback();
                    await Task.Delay(200);
                }

                try
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try
                        {
                            _currentSong.SaveTags();
                            break;
                        }
                        catch (IOException) when (attempt < 3)
                        {
                            await Task.Delay(150);
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"No se pudo guardar en el archivo MP3:\n{ex.Message}", "Error al guardar", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                LoadSongIntoDetail(_currentSong);
                GridSongs.Items.Refresh();
                UpdateGlobalStatus();
                _ = Task.Run(SaveLibraryCache);

                string msg = coverOnly
                    ? $"¡Carátula guardada directamente en el archivo MP3!\n\nOrigen: {match.Album} ({match.Artist})"
                    : $"¡Información y carátula guardadas directamente en el archivo MP3!\n\nÁlbum: {match.Album}\nArtista: {match.Artist}\nAño: {match.Year}\nCarátula: {(match.CoverBytes != null ? "✓ Guardada en alta resolución" : "No disponible")}";
                MessageBox.Show(msg, coverOnly ? "Carátula Guardada" : "Álbum Identificado y Guardado", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async void BtnBatchIdentifyAlbum_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show("Selecciona las canciones que deseas identificar y actualizar con su álbum y carátula.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (MessageBox.Show($"¿Deseas buscar automáticamente el álbum oficial y descargar la carátula en alta resolución para {targets.Count} canciones?\n\nLa información y carátulas encontradas se aplicarán directamente a las etiquetas de los archivos MP3.",
                "Búsqueda Masiva de Álbum y Carátula", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            ProgOperations.Visibility = Visibility.Visible;
            ProgOperations.Maximum = targets.Count;
            ProgOperations.Value = 0;

            int found = 0;
            int notFound = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                var song = targets[i];
                ProgOperations.Value = i + 1;
                TxtGlobalStatus.Text = $"Identificando ({i + 1}/{targets.Count}): {song.Title}...";

                if (!string.IsNullOrWhiteSpace(song.Title))
                {
                    var match = await MusicMetadataService.LookupAlbumAndCoverAsync(song.Title, song.Artist);
                    if (match.Success)
                    {
                        if (!string.IsNullOrWhiteSpace(match.Album)) song.Album = match.Album;
                        if (!string.IsNullOrWhiteSpace(match.Artist) && string.IsNullOrWhiteSpace(song.Artist)) song.Artist = match.Artist;
                        if (match.Year > 0) song.Year = match.Year;
                        if (!string.IsNullOrWhiteSpace(match.Genre) && string.IsNullOrWhiteSpace(song.Genre)) song.Genre = match.Genre;
                        if (match.TrackNumber > 0) song.Track = match.TrackNumber;
                        if (match.TrackCount > 0) song.TrackTotal = match.TrackCount;

                        if (match.CoverBytes != null && match.CoverBytes.Length > 0)
                        {
                            song.CoverBytes = match.CoverBytes;
                            SaveLocalCoverCache(song.FilePath, match.CoverBytes);
                        }

                        if (_playingSong == song)
                        {
                            StopPlayback();
                            await Task.Delay(200);
                        }

                        try
                        {
                            song.SaveTags();
                            song.Status = "✓ Álbum/Carátula guardados";
                        }
                        catch { }

                        found++;
                    }
                    else
                    {
                        notFound++;
                    }
                }
                else
                {
                    notFound++;
                }

                // Pequeño retardo de cortesía entre peticiones
                await Task.Delay(100);
            }

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();

            if (_currentSong != null) LoadSongIntoDetail(_currentSong);

            MessageBox.Show($"Búsqueda masiva de álbumes y carátulas finalizada.\n\n✓ {found} canciones actualizadas con álbum y carátula HD." + (notFound > 0 ? $"\n— {notFound} canciones no se pudieron identificar." : ""),
                "Proceso Completado", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void MenuIdentifyAlbum_Click(object sender, RoutedEventArgs e)
        {
            BtnIdentifySingleAlbum_Click(sender, e);
        }

        #endregion

        #region Búsqueda y Gestión de Letras (Lyrics)

        private async void BtnSearchSingleLyrics_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            SyncDetailToSong(_currentSong);

            string title = _currentSong.Title;
            string artist = _currentSong.Artist;

            if (string.IsNullOrWhiteSpace(title))
            {
                MessageBox.Show("Introduce al menos el título de la canción para buscar su letra.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            TxtGlobalStatus.Text = $"Buscando letra para '{title}' en LRCLIB...";
            ProgOperations.Visibility = Visibility.Visible;

            var result = await LyricsService.FetchLyricsAsync(title, artist, _currentSong.Album, _currentSong.DurationSeconds);

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();

            if (result.Success && !string.IsNullOrWhiteSpace(result.PlainLyrics))
            {
                _currentSong.Lyrics = result.PlainLyrics;
                _currentSong.SyncedLyrics = result.SyncedLyrics;
                TxtEditLyrics.Text = result.PlainLyrics;
                try { _currentSong.SaveTags(); } catch { }
                MessageBox.Show($"¡Letra encontrada y guardada automáticamente en el MP3 ({result.Source})!", "Letra Guardada", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"No se encontró la letra en LRCLIB:\n{result.Error}", "Aviso", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnSaveSingleLyrics_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            _currentSong.Lyrics = TxtEditLyrics.Text;
            try
            {
                _currentSong.SaveTags();
                MessageBox.Show("Letra guardada permanentemente en el archivo MP3 (tag USLT).", "Letra Guardada", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al guardar letra:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnExportLrc_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            string lrcContent = !string.IsNullOrWhiteSpace(_currentSong.SyncedLyrics) ? _currentSong.SyncedLyrics : _currentSong.Lyrics;

            if (string.IsNullOrWhiteSpace(lrcContent))
            {
                MessageBox.Show("La canción no contiene letras para exportar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string lrcPath = Path.ChangeExtension(_currentSong.FilePath, ".lrc");
            try
            {
                File.WriteAllText(lrcPath, lrcContent, System.Text.Encoding.UTF8);
                MessageBox.Show($"Archivo sincronizado exportado con éxito en:\n{lrcPath}", "Exportación .LRC", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al exportar archivo .LRC:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnBatchLyrics_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show("Selecciona las canciones en las que deseas buscar e incrustar letras.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (MessageBox.Show($"¿Deseas buscar e incrustar automáticamente las letras de {targets.Count} canciones desde LRCLIB?\n\nLas letras encontradas se guardarán directamente en los archivos MP3.",
                "Búsqueda Masiva de Letras", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            ProgOperations.Visibility = Visibility.Visible;
            ProgOperations.Maximum = targets.Count;
            ProgOperations.Value = 0;

            int found = 0;
            int notFound = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                var song = targets[i];
                ProgOperations.Value = i + 1;
                TxtGlobalStatus.Text = $"Buscando letras ({i + 1}/{targets.Count}): {song.Title}...";

                if (!string.IsNullOrWhiteSpace(song.Title))
                {
                    var res = await LyricsService.FetchLyricsAsync(song.Title, song.Artist, song.Album, song.DurationSeconds);
                    if (res.Success && !string.IsNullOrWhiteSpace(res.PlainLyrics))
                    {
                        song.Lyrics = res.PlainLyrics;
                        song.SyncedLyrics = res.SyncedLyrics;
                        try { song.SaveTags(); } catch { }
                        found++;
                    }
                    else
                    {
                        notFound++;
                    }
                }
                else
                {
                    notFound++;
                }

                // Pequeño retardo de cortesía para no saturar la API
                await Task.Delay(150);
            }

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();

            if (_currentSong != null) LoadSongIntoDetail(_currentSong);

            MessageBox.Show($"Búsqueda masiva de letras finalizada.\n\n✓ {found} letras encontradas e incrustadas en los MP3." + (notFound > 0 ? $"\n— {notFound} canciones no se encontraron en la base de datos." : ""),
                "Letras Completadas", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        #endregion

        #region Renombrado de Archivos

        private void CmbRenamePattern_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateRenamePreview();
        }

        private void UpdateRenamePreview()
        {
            if (_currentSong == null || TxtRenamePreview == null) return;
            string pattern = ((ComboBoxItem)CmbRenamePattern.SelectedItem)?.Content?.ToString() ?? "{Artist} - {Title}";
            TxtRenamePreview.Text = _currentSong.ComputeFormattedName(pattern);
        }

        private void BtnApplyRenameSingle_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            string pattern = ((ComboBoxItem)CmbRenamePattern.SelectedItem)?.Content?.ToString() ?? "{Artist} - {Title}";
            string newName = _currentSong.ComputeFormattedName(pattern);

            string targetDir;
            if (ChkMoveToArtistFolder.IsChecked == true)
            {
                string safeArtist = SanitizeFolderName(_currentSong.Artist);
                targetDir = Path.Combine(_baseMusicDirectory, safeArtist);
                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
            }
            else
            {
                targetDir = Path.GetDirectoryName(_currentSong.FilePath) ?? "";
            }

            string newPath = Path.Combine(targetDir, newName);

            if (string.Equals(_currentSong.FilePath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("El archivo ya está ubicado y nombrado correctamente.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                if (_playingSong == _currentSong) StopPlayback();
                if (File.Exists(newPath))
                {
                    var overwrite = MessageBox.Show(
                        $"Ya existe otro archivo en:\n{newPath}\n\n¿Deseas sobrescribirlo?",
                        "Archivo Existente",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (overwrite != MessageBoxResult.Yes) return;
                    File.Delete(newPath);
                }
                File.Move(_currentSong.FilePath, newPath);
                _currentSong.FilePath = newPath;
                _currentSong.FileName = newName;
                LoadSongIntoDetail(_currentSong);
                MessageBox.Show($"Archivo organizado correctamente en:\n{newPath}", "Organización Exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al renombrar/mover el archivo:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnBatchRename_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show("Selecciona las canciones que deseas renombrar u organizar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string pattern = ((ComboBoxItem)CmbRenamePattern.SelectedItem)?.Content?.ToString() ?? "{Artist} - {Title}";
            bool moveToArtist = ChkMoveToArtistFolder.IsChecked == true;
            string baseFolder = _baseMusicDirectory;

            string actionMsg = moveToArtist
                ? $"¿Deseas renombrar y mover {targets.Count} canciones a sus carpetas por Artista en:\n{baseFolder}?"
                : $"¿Deseas renombrar {targets.Count} archivos según el patrón:\n'{pattern}'?";

            if (MessageBox.Show(actionMsg, "Confirmar Renombrado Masivo", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            ProgOperations.Visibility = Visibility.Visible;
            ProgOperations.Maximum = targets.Count;
            ProgOperations.Value = 0;

            int renamed = 0;
            int errors = 0;

            await Task.Run(() =>
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    var song = targets[i];
                    string newName = song.ComputeFormattedName(pattern);

                    string targetDir;
                    if (moveToArtist)
                    {
                        string safeArtist = SanitizeFolderName(song.Artist);
                        targetDir = Path.Combine(baseFolder, safeArtist);
                        if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
                    }
                    else
                    {
                        targetDir = Path.GetDirectoryName(song.FilePath) ?? "";
                    }

                    string newPath = Path.Combine(targetDir, newName);

                    if (!string.Equals(song.FilePath, newPath, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (_playingSong == song)
                                Dispatcher.Invoke(StopPlayback);

                            if (File.Exists(newPath))
                            {
                                string baseN = Path.GetFileNameWithoutExtension(newName);
                                string extN = Path.GetExtension(newName);
                                int suffix = 1;
                                do
                                {
                                    newName = $"{baseN}_{suffix++}{extN}";
                                    newPath = Path.Combine(targetDir, newName);
                                } while (File.Exists(newPath));
                            }

                            File.Move(song.FilePath, newPath);
                            Dispatcher.Invoke(() =>
                            {
                                song.FilePath = newPath;
                                song.FileName = newName;
                            });
                            renamed++;
                        }
                        catch
                        {
                            errors++;
                        }
                    }

                    int current = i + 1;
                    Dispatcher.Invoke(() =>
                    {
                        ProgOperations.Value = current;
                        TxtGlobalStatus.Text = $"Organizando ({current}/{targets.Count})...";
                    });
                }
            });

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();
            if (_currentSong != null) LoadSongIntoDetail(_currentSong);

            MessageBox.Show($"Renombrado finalizado.\n\n✓ {renamed} archivos renombrados." + (errors > 0 ? $"\n⚠ {errors} no se pudieron renombrar." : ""),
                "Renombrado Masivo", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        #endregion

        #region Análisis y Normalización de Volumen

        private async void BtnAnalyzeSingleVolume_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            TxtVolumeAnalysis.Text = "Analizando sonoridad con FFmpeg...";
            ProgOperations.Visibility = Visibility.Visible;

            var res = await VolumeService.AnalyzeVolumeAsync(_currentSong.FilePath);

            ProgOperations.Visibility = Visibility.Collapsed;
            if (res.Success)
            {
                _currentSong.MeanVolumeDb = res.MeanVolumeDb;
                _currentSong.MaxVolumeDb = res.MaxVolumeDb;
                _currentSong.VolumeInfo = res.Summary;
                TxtVolumeAnalysis.Text = res.Summary;
            }
            else
            {
                TxtVolumeAnalysis.Text = $"Error: {res.Error}";
            }
        }

        private async void BtnNormalizeSingleVolume_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;

            // Detener reproducción si coincide con la canción a normalizar para liberar el archivo
            if (_playingSong != null && _playingSong.FilePath.Equals(_currentSong.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                StopPlayback();
            }

            double targetDb = GetTargetVolumeFromCombo();
            bool useLoudnorm = ChkUseLoudnorm.IsChecked == true;

            TxtGlobalStatus.Text = $"Normalizando volumen de '{_currentSong.Title}'...";
            ProgOperations.Visibility = Visibility.Visible;

            bool ok = await VolumeService.NormalizeVolumeDirectAsync(_currentSong.FilePath, targetDb, useLoudnorm);

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();

            if (ok)
            {
                _currentSong.Status = "✓ Normalizado";
                var updatedAnalysis = await VolumeService.AnalyzeVolumeAsync(_currentSong.FilePath);
                if (updatedAnalysis.Success)
                {
                    _currentSong.VolumeInfo = updatedAnalysis.Summary;
                    TxtVolumeAnalysis.Text = updatedAnalysis.Summary;
                }
                MessageBox.Show($"Volumen normalizado correctamente al estándar objetivo ({targetDb:F1} dB).", "Normalización Exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show("No se pudo completar la normalización del archivo.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnBatchAnalyzeVolume_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show("Selecciona las canciones que deseas analizar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ProgOperations.Visibility = Visibility.Visible;
            ProgOperations.Maximum = targets.Count;
            ProgOperations.Value = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                var song = targets[i];
                ProgOperations.Value = i + 1;
                TxtGlobalStatus.Text = $"Analizando sonoridad ({i + 1}/{targets.Count}): {song.FileName}...";

                var res = await VolumeService.AnalyzeVolumeAsync(song.FilePath);
                if (res.Success)
                {
                    song.MeanVolumeDb = res.MeanVolumeDb;
                    song.MaxVolumeDb = res.MaxVolumeDb;
                    song.VolumeInfo = res.Summary;
                }
            }

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();
            if (_currentSong != null) LoadSongIntoDetail(_currentSong);
        }

        private async void BtnBatchNormalize_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show("Selecciona las canciones que deseas normalizar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            double targetDb = GetTargetVolumeFromCombo();
            bool useLoudnorm = ChkUseLoudnorm.IsChecked == true;

            if (MessageBox.Show($"¿Deseas normalizar el volumen de {targets.Count} canciones al objetivo de {targetDb:F1} dB (EBU R128 / ReplayGain)?\n\nEste proceso ajustará el nivel sonoro para que todas las canciones suenen con el mismo volumen equilibrado.",
                "Confirmar Normalización Masiva", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            // Liberar archivo en reproducción para evitar bloqueos
            StopPlayback();

            ProgOperations.Visibility = Visibility.Visible;
            ProgOperations.Maximum = targets.Count;
            ProgOperations.Value = 0;

            int done = 0;
            int errors = 0;

            for (int i = 0; i < targets.Count; i++)
            {
                var song = targets[i];
                ProgOperations.Value = i + 1;
                TxtGlobalStatus.Text = $"Normalizando ({i + 1}/{targets.Count}): {song.FileName}...";

                bool ok = await VolumeService.NormalizeVolumeDirectAsync(song.FilePath, targetDb, useLoudnorm);
                if (ok)
                {
                    song.Status = "✓ Normalizado";
                    done++;
                }
                else
                {
                    errors++;
                }
            }

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();

            MessageBox.Show($"Normalización masiva finalizada.\n\n✓ {done} canciones normalizadas con éxito." + (errors > 0 ? $"\n⚠ {errors} archivos con error." : ""),
                "Normalización Completada", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async void BtnBatchConvert192_Click(object sender, RoutedEventArgs e)
        {
            int targetBitrate = SettingsService.Current.DefaultConvertBitrate;
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show(LocalizationService.Get("Str_MsgNoSongsSelected"), LocalizationService.Get("Str_MsgNotice"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string? ffmpeg = VolumeService.FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
            {
                MessageBox.Show(LocalizationService.Get("Str_MsgNoFfmpeg"),
                    "FFmpeg", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var toConvert = targets.Where(s => s.Bitrate != targetBitrate).ToList();
            int skipped = targets.Count - toConvert.Count;

            if (toConvert.Count == 0)
            {
                MessageBox.Show($"Todas las canciones seleccionadas ya tienen un bitrate de {targetBitrate} kbps.",
                    LocalizationService.Get("Str_MsgNotice"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string skipNote = skipped > 0
                ? $"\n• Se omitirán {skipped} canciones que ya están a {targetBitrate} kbps."
                : string.Empty;

            if (MessageBox.Show(
                $"¿Deseas re-codificar {toConvert.Count} canciones a {targetBitrate} kbps?{skipNote}\n\n" +
                "• Se conservarán todas las etiquetas ID3, letras y carátulas.\n" +
                "• Los archivos originales serán reemplazados.\n" +
                "• Esta operación no se puede deshacer.",
                $"Confirmar Conversión a {targetBitrate} kbps", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            StopPlayback();

            ProgOperations.Visibility = Visibility.Visible;
            ProgOperations.Maximum = toConvert.Count;
            ProgOperations.Value = 0;

            int done = 0;
            int errors = 0;
            long bytesSaved = 0;

            for (int i = 0; i < toConvert.Count; i++)
            {
                var song = toConvert[i];
                ProgOperations.Value = i + 1;
                TxtGlobalStatus.Text = LocalizationService.Format("Str_ConvertingBitrateFmt", targetBitrate, i + 1, toConvert.Count, song.FileName);

                long sizeBefore = 0;
                try { sizeBefore = new FileInfo(song.FilePath).Length; } catch { }

                bool ok = await VolumeService.ConvertBitrateAsync(song.FilePath, targetBitrate);
                if (ok)
                {
                    long sizeAfter = 0;
                    try { sizeAfter = new FileInfo(song.FilePath).Length; } catch { }
                    bytesSaved += (sizeBefore - sizeAfter);

                    song.Bitrate = targetBitrate;
                    song.Status = $"✓ {targetBitrate}k";
                    done++;
                }
                else
                {
                    errors++;
                }
            }

            ProgOperations.Visibility = Visibility.Collapsed;
            UpdateGlobalStatus();
            _ = Task.Run(SaveLibraryCache);

            double mbDelta = bytesSaved / (1024.0 * 1024.0);
            string spaceLine = mbDelta >= 0
                ? $"💾 Espacio liberado: {mbDelta:F1} MB."
                : $"💾 Diferencia de tamaño: +{Math.Abs(mbDelta):F1} MB.";

            MessageBox.Show(
                $"Conversión a {targetBitrate} kbps finalizada.\n\n" +
                $"✓ {done} canciones convertidas con éxito.\n" +
                (skipped > 0 ? $"• {skipped} canciones omitidas (ya eran {targetBitrate}k).\n" : "") +
                spaceLine +
                (errors > 0 ? $"\n⚠ {errors} archivos con error." : ""),
                $"Conversión a {targetBitrate}k Completada", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private double GetTargetVolumeFromCombo()
        {
            int idx = CmbTargetVolume?.SelectedIndex ?? 0;
            return idx switch
            {
                1 => -11.0, // Nivel Alto (Coche / Exterior)
                2 => -18.0, // Dinámica Alta (Clásica / Acústica)
                _ => -14.0  // Estándar ReplayGain / Streaming (-14 LUFS)
            };
        }

        #endregion

        #region Mini-Reproductor de Audio

        private void GridSongs_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                // Ignorar doble clics en barras de desplazamiento, botones de scroll (subir/bajar/derecha/izquierda), cabeceras o casillas
                DependencyObject? current = dep;
                while (current != null && current != GridSongs)
                {
                    if (current is System.Windows.Controls.Primitives.ScrollBar ||
                        current is System.Windows.Controls.Primitives.RepeatButton ||
                        current is System.Windows.Controls.Primitives.Thumb ||
                        current is System.Windows.Controls.Primitives.DataGridColumnHeader ||
                        current is CheckBox)
                    {
                        return;
                    }

                    if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                    {
                        current = VisualTreeHelper.GetParent(current);
                    }
                    else if (current is FrameworkContentElement fce)
                    {
                        current = fce.Parent;
                    }
                    else
                    {
                        break;
                    }
                }

                // Solo reproducir si el doble clic ocurrió sobre una fila válida de canción
                var row = FindVisualParent<DataGridRow>(dep);
                if (row != null && row.Item is SongItem item)
                {
                    PlaySong(item);
                    e.Handled = true;
                }
            }
        }

        private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T parent)
                    return parent;

                if (child is Visual || child is System.Windows.Media.Media3D.Visual3D)
                {
                    child = VisualTreeHelper.GetParent(child);
                }
                else if (child is FrameworkContentElement fce)
                {
                    child = fce.Parent;
                }
                else
                {
                    break;
                }
            }
            return null;
        }

        private void MenuPlay_Click(object sender, RoutedEventArgs e)
        {
            if (GridSongs.SelectedItem is SongItem item)
            {
                PlaySong(item);
            }
        }

        private void PlaySong(SongItem item)
        {
            try
            {
                _playingSong = item;
                _player.Open(new Uri(item.FilePath));
                _player.Play();

                SetPlayState(true);
                TxtNowPlayingTitle.Text = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.FileName;
                TxtNowPlayingArtist.Text = !string.IsNullOrWhiteSpace(item.Artist) ? item.Artist : "Artista desconocido";

                _playerTimer.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al reproducir audio:\n{ex.Message}", "Error de Reproducción", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnPlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (_playingSong == null && GridSongs.SelectedItem is SongItem item)
            {
                PlaySong(item);
                return;
            }

            if (_isCurrentlyPlaying)
            {
                _player.Pause();
                SetPlayState(false);
            }
            else
            {
                _player.Play();
                SetPlayState(true);
            }
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            StopPlayback();
        }

        private void StopPlayback()
        {
            try { _player.Stop(); } catch { }
            try { _player.Close(); } catch { }
            _playerTimer.Stop();
            SetPlayState(false);
            SldPosition.Value = 0;
            TxtCurrentTime.Text = "00:00";
            TxtNowPlayingTitle.Text = LocalizationService.Get("Str_PlayerIdleTitle");
            TxtNowPlayingArtist.Text = LocalizationService.Get("Str_PlayerIdleSub");
            _playingSong = null;
        }

        private void PlayerTimer_Tick(object? sender, EventArgs e)
        {
            if (_player.NaturalDuration.HasTimeSpan && !_isDraggingSlider)
            {
                var cur = _player.Position;
                var tot = _player.NaturalDuration.TimeSpan;

                TxtCurrentTime.Text = $"{(int)cur.TotalMinutes:D2}:{cur.Seconds:D2}";
                TxtTotalTime.Text = $"{(int)tot.TotalMinutes:D2}:{tot.Seconds:D2}";

                if (tot.TotalSeconds > 0)
                {
                    SldPosition.Value = (cur.TotalSeconds / tot.TotalSeconds) * 100;
                }
            }
        }

        private void SldPosition_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if ((_isDraggingSlider || SldPosition.IsMouseCaptureWithin) && _player.NaturalDuration.HasTimeSpan)
            {
                double pct = SldPosition.Value / 100.0;
                var target = TimeSpan.FromSeconds(_player.NaturalDuration.TimeSpan.TotalSeconds * pct);
                _player.Position = target;
            }
        }

        private void SldPlayerVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _player.Volume = SldPlayerVolume.Value;
        }

        #endregion

        #region Menú Contextual y Utilidades

        private void MenuFindLyrics_Click(object sender, RoutedEventArgs e)
        {
            BtnSearchSingleLyrics_Click(sender, e);
        }

        private void MenuAnalyzeVolume_Click(object sender, RoutedEventArgs e)
        {
            BtnAnalyzeSingleVolume_Click(sender, e);
        }

        private void MenuNormalizeVolume_Click(object sender, RoutedEventArgs e)
        {
            BtnNormalizeSingleVolume_Click(sender, e);
        }

        private void MenuOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (GridSongs.SelectedItem is SongItem item && File.Exists(item.FilePath))
            {
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        UseShellExecute = false
                    };
                    psi.ArgumentList.Add($"/select,{item.FilePath}");
                    using var p = System.Diagnostics.Process.Start(psi);
                }
                catch { }
            }
        }

        private async void MenuReplaceAudio_Click(object sender, RoutedEventArgs e)
        {
            if (GridSongs.SelectedItem is not SongItem song) return;
            if (!File.Exists(song.FilePath))
            {
                MessageBox.Show("No se encuentra el archivo en disco.", "Archivo no encontrado", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string? ytdlp = Services.DownloadService.FindYtDlp();
            if (string.IsNullOrEmpty(ytdlp) || !File.Exists(ytdlp))
            {
                MessageBox.Show("No se encontró yt-dlp en el sistema.\n\nEste motor de descarga es necesario para buscar y descargar el audio de YouTube.",
                    "yt-dlp no encontrado", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Detener reproducción si es el archivo activo
            if (_playingSong == song) StopPlayback();

            var dlgReplace = new ReplaceAudioWindow(song.FilePath, song.Title, song.Artist)
            {
                Owner = this
            };

            bool? result = dlgReplace.ShowDialog();

            if (result == true)
            {
                // Recargar metadatos del archivo actualizado en la UI
                await song.ReloadFromDiskAsync();
                if (_currentSong == song) LoadSongIntoDetail(song);
                UpdateGlobalStatus();
                _ = Task.Run(SaveLibraryCache);
            }
        }

        private void MenuRemoveSong_Click(object sender, RoutedEventArgs e)
        {
            if (GridSongs.SelectedItem is SongItem item)
            {
                if (_playingSong == item) StopPlayback();
                _allSongs.Remove(item);
                _displaySongs.Remove(item);
                if (_currentSong == item) ClearDetailPanel();
                UpdateGlobalStatus();
            }
        }

        #region Eliminación de Canciones y Limpieza de Carpetas

        private void BtnDeleteSelected_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0 && _currentSong != null)
            {
                targets = new List<SongItem> { _currentSong };
            }

            if (targets.Count == 0)
            {
                MessageBox.Show("Selecciona una o más canciones de la lista para eliminarlas.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ExecuteDeleteSongs(targets);
        }

        private void BtnDeleteCurrentSong_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSong == null) return;
            ExecuteDeleteSongs(new List<SongItem> { _currentSong });
        }

        private void MenuDeleteSongFiles_Click(object sender, RoutedEventArgs e)
        {
            var targets = _allSongs.Where(s => s.IsSelected).ToList();
            if (targets.Count == 0 && GridSongs.SelectedItem is SongItem item)
            {
                targets = new List<SongItem> { item };
            }

            if (targets.Count == 0) return;
            ExecuteDeleteSongs(targets);
        }

        private void GridSongs_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? cur = dep;
                while (cur != null && cur is not System.Windows.Controls.DataGridCell)
                    cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);

                if (cur is System.Windows.Controls.DataGridCell cell &&
                    cell.Column != null && !cell.Column.IsReadOnly &&
                    cell.Column.DisplayIndex >= 2 && cell.Column.DisplayIndex <= 6 &&
                    !cell.IsEditing)
                {
                    GridSongs.BeginEdit(e);
                }
            }
        }

        private void GridSongs_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Controls.TextBox) return;

            if (e.Key == Key.Delete)
            {
                var targets = _allSongs.Where(s => s.IsSelected).ToList();
                if (targets.Count == 0 && GridSongs.SelectedItem is SongItem item)
                {
                    targets = new List<SongItem> { item };
                }

                if (targets.Count > 0)
                {
                    e.Handled = true;
                    ExecuteDeleteSongs(targets);
                }
            }
        }

        private void ExecuteDeleteSongs(List<SongItem> songsToDelete)
        {
            if (songsToDelete == null || songsToDelete.Count == 0) return;

            string confirmMsg = songsToDelete.Count == 1
                ? $"¿Estás seguro de que deseas eliminar permanentemente del disco el archivo:\n\n'{songsToDelete[0].FileName}'?\n\nSi la carpeta del artista o álbum queda vacía tras borrar la canción, también se eliminará automáticamente del disco."
                : $"¿Estás seguro de que deseas eliminar permanentemente del disco las {songsToDelete.Count} canciones seleccionadas?\n\nSi alguna carpeta de artista o álbum queda vacía, también se eliminará automáticamente del disco.";

            var res = MessageBox.Show(confirmMsg, "Confirmar Eliminación de Archivos", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) return;

            int deletedFiles = 0;
            int deletedFolders = 0;
            var foldersToCheck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var song in songsToDelete)
            {
                if (_playingSong == song)
                {
                    StopPlayback();
                }

                try
                {
                    if (File.Exists(song.FilePath))
                    {
                        string? dir = Path.GetDirectoryName(song.FilePath);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            foldersToCheck.Add(dir);
                        }
                        File.Delete(song.FilePath);
                        deletedFiles++;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"No se pudo eliminar el archivo '{song.FileName}':\n{ex.Message}", "Error al Eliminar", MessageBoxButton.OK, MessageBoxImage.Error);
                }

                _allSongs.Remove(song);
                _displaySongs.Remove(song);
            }

            if (_currentSong != null && songsToDelete.Contains(_currentSong))
            {
                _currentSong = null;
                ClearDetailPanel();
            }

            // Limpieza recursiva de carpetas que hayan quedado vacías hacia la raíz base
            string? baseFolder = !string.IsNullOrWhiteSpace(_baseMusicDirectory)
                ? Path.GetFullPath(_baseMusicDirectory).TrimEnd('\\', '/')
                : null;

            // Ordenar por profundidad descendente para borrar primero subcarpetas (álbum) y luego carpetas padre (artista)
            var sortedFolders = foldersToCheck.OrderByDescending(f => f.Length).ToList();

            foreach (var initialDir in sortedFolders)
            {
                string? current = initialDir;
                while (!string.IsNullOrEmpty(current) && Directory.Exists(current))
                {
                    string fullCurrent = Path.GetFullPath(current).TrimEnd('\\', '/');

                    // Nunca borrar la carpeta base de música ni la raíz de una unidad (C:\, etc.)
                    if (baseFolder != null && string.Equals(fullCurrent, baseFolder, StringComparison.OrdinalIgnoreCase))
                        break;
                    if (Path.GetPathRoot(fullCurrent)?.TrimEnd('\\', '/').Equals(fullCurrent, StringComparison.OrdinalIgnoreCase) == true)
                        break;

                    try
                    {
                        // Limpiar basura del SO si existe (thumbs.db, desktop.ini, .ds_store)
                        var entries = Directory.GetFileSystemEntries(current);
                        bool isEmpty = true;
                        foreach (var entry in entries)
                        {
                            string name = Path.GetFileName(entry).ToLowerInvariant();
                            if (name == "thumbs.db" || name == "desktop.ini" || name == ".ds_store")
                            {
                                try { File.Delete(entry); } catch { }
                            }
                            else
                            {
                                isEmpty = false;
                                break;
                            }
                        }

                        // Recomprobar tras limpiar archivos temporales
                        if (isEmpty && Directory.GetFileSystemEntries(current).Length == 0)
                        {
                            Directory.Delete(current, false);
                            deletedFolders++;
                            current = Path.GetDirectoryName(current);
                        }
                        else
                        {
                            break;
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            }

            GridSongs.Items.Refresh();
            UpdateGlobalStatus();
            _ = Task.Run(SaveLibraryCache);

            string resultMsg = $"✓ Se eliminaron permanentemente {deletedFiles} archivo(s) de música.";
            if (deletedFolders > 0)
            {
                resultMsg += $"\n✓ Se eliminaron {deletedFolders} carpeta(s) que quedaron vacías (álbum / artista).";
            }
            MessageBox.Show(resultMsg, "Eliminación Completada", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        #endregion

        #region Modo Asistido

        private async void MenuAssistedWizard_Click(object sender, RoutedEventArgs e)
        {
            if (GridSongs.SelectedItem is SongItem song)
            {
                TxtGlobalStatus.Text = $"Analizando metadatos para '{song.Title}'...";
                ProgOperations.Visibility = Visibility.Visible;

                if (string.IsNullOrWhiteSpace(song.Album) || !song.HasCover)
                {
                    var itunes = await MusicMetadataService.LookupAlbumAndCoverAsync(song.Title, song.Artist);
                    if (itunes.Success)
                    {
                        if (string.IsNullOrWhiteSpace(song.Album) && !string.IsNullOrWhiteSpace(itunes.Album)) song.Album = itunes.Album;
                        if (string.IsNullOrWhiteSpace(song.Artist) && !string.IsNullOrWhiteSpace(itunes.Artist)) song.Artist = itunes.Artist;
                        if (song.Year == 0 && itunes.Year > 0) song.Year = itunes.Year;
                        if (string.IsNullOrWhiteSpace(song.Genre) && !string.IsNullOrWhiteSpace(itunes.Genre)) song.Genre = itunes.Genre;
                        if (song.Track == 0 && itunes.TrackNumber > 0) song.Track = itunes.TrackNumber;
                        if (song.CoverBytes == null && itunes.CoverBytes != null) song.CoverBytes = itunes.CoverBytes;
                    }
                }

                if (!song.HasLyrics)
                {
                    var lyrics = await LyricsService.FetchLyricsAsync(song.Title, song.Artist, song.Album, song.DurationSeconds);
                    if (lyrics.Success)
                    {
                        song.Lyrics = lyrics.PlainLyrics;
                        song.SyncedLyrics = lyrics.SyncedLyrics;
                    }
                }

                if (string.IsNullOrEmpty(song.VolumeInfo) || song.VolumeInfo == "No analizado")
                {
                    var vol = await VolumeService.AnalyzeVolumeAsync(song.FilePath);
                    if (vol.Success)
                    {
                        song.VolumeInfo = vol.Summary;
                        song.MeanVolumeDb = vol.MeanVolumeDb;
                        song.MaxVolumeDb = vol.MaxVolumeDb;
                    }
                }

                ProgOperations.Visibility = Visibility.Collapsed;
                UpdateGlobalStatus();

                var wizard = new AssistedPreviewWindow(song, _baseMusicDirectory);
                if (wizard.ShowDialog() == true)
                {
                    LoadSongIntoDetail(song);
                }
            }
        }

        private static string SanitizeFolderName(string raw)
        {
            string clean = raw?.Trim() ?? "";
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                clean = clean.Replace(c, '_');
            }
            return string.IsNullOrWhiteSpace(clean) ? "Artista Desconocido" : clean;
        }

        private static (string Artist, string Title) ExtractArtistAndTitle(string rawTitle, string rawAuthor)
        {
            string clean = rawTitle.Trim();
            clean = Regex.Replace(clean, @"\s*[\(\[](?:Official\s+(?:Audio|Video|Music\s+Video)|Video\s+Oficial|Audio\s+Oficial|Lyric\s+Video|Lyrics|Remastered|HD|4K|Audio)[\)\]]", "", RegexOptions.IgnoreCase);
            clean = Regex.Replace(clean, @"\s+", " ").Trim();

            var m = Regex.Match(clean, @"^([^-]+)\s*-\s*(.+)$");
            if (m.Success)
            {
                return (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim());
            }

            if (!string.IsNullOrWhiteSpace(rawAuthor))
            {
                return (rawAuthor.Trim(), clean);
            }

            return ("", clean);
        }

        private SongItem? FindExistingSongDuplicate(string artist, string title, string rawVideoTitle)
        {
            // 1. Buscar en las canciones cargadas en la lista (_allSongs)
            if (!string.IsNullOrWhiteSpace(title))
            {
                string normTitle = NormalizeForComparison(title);
                string normArtist = NormalizeForComparison(artist);

                foreach (var s in _allSongs)
                {
                    string sNormTitle = NormalizeForComparison(s.Title);
                    string sNormArtist = NormalizeForComparison(s.Artist);
                    string sNormFile = NormalizeForComparison(Path.GetFileNameWithoutExtension(s.FileName));

                    // Coincidencia de título y artista
                    if (!string.IsNullOrEmpty(normArtist) && !string.IsNullOrEmpty(normTitle))
                    {
                        if ((sNormTitle.Contains(normTitle) || normTitle.Contains(sNormTitle)) &&
                            (sNormArtist.Contains(normArtist) || normArtist.Contains(sNormArtist)))
                        {
                            return s;
                        }
                    }

                    // Coincidencia exacta de título
                    if (!string.IsNullOrEmpty(normTitle) && normTitle.Length > 3 && sNormTitle.Equals(normTitle, StringComparison.OrdinalIgnoreCase))
                    {
                        return s;
                    }

                    // Coincidencia con nombre de archivo
                    if (!string.IsNullOrEmpty(normTitle) && normTitle.Length > 4 && sNormFile.Contains(normTitle))
                    {
                        return s;
                    }
                }
            }

            // 2. Buscar en el disco dentro de la carpeta base de música (_baseMusicDirectory)
            if (!string.IsNullOrWhiteSpace(_baseMusicDirectory) && Directory.Exists(_baseMusicDirectory))
            {
                try
                {
                    string normTitle = NormalizeForComparison(title);
                    string normArtist = NormalizeForComparison(artist);

                    // Si conocemos el artista, buscar específicamente en su carpeta primero
                    if (!string.IsNullOrWhiteSpace(artist))
                    {
                        string artistFolder = Path.Combine(_baseMusicDirectory, SanitizeFolderName(artist));
                        if (Directory.Exists(artistFolder))
                        {
                            foreach (var f in Directory.EnumerateFiles(artistFolder, "*.*", SearchOption.AllDirectories))
                            {
                                string ext = Path.GetExtension(f).ToLowerInvariant();
                                if (ext is ".mp3" or ".m4a" or ".flac" or ".wav")
                                {
                                    string fn = NormalizeForComparison(Path.GetFileNameWithoutExtension(f));
                                    if (!string.IsNullOrEmpty(normTitle) && (fn.Contains(normTitle) || normTitle.Contains(fn)))
                                    {
                                        return SongItem.FromFile(f);
                                    }
                                }
                            }
                        }
                    }

                    // Búsqueda general en la carpeta base si el título es representativo
                    if (!string.IsNullOrEmpty(normTitle) && normTitle.Length >= 4)
                    {
                        foreach (var f in Directory.EnumerateFiles(_baseMusicDirectory, "*.mp3", SearchOption.AllDirectories))
                        {
                            string fn = NormalizeForComparison(Path.GetFileNameWithoutExtension(f));
                            if (fn.Contains(normTitle) && (!string.IsNullOrEmpty(normArtist) ? fn.Contains(normArtist) : true))
                            {
                                return SongItem.FromFile(f);
                            }
                        }
                    }
                }
                catch { }
            }

            return null;
        }

        private static string NormalizeForComparison(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string clean = text.ToLowerInvariant();
            clean = Regex.Replace(clean, @"[^\w\d]", "");
            return clean;
        }

        #endregion

        private void BtnHelp_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(
                "GUÍA DE USO — MP3 STUDIO PRO\n\n" +
                "1. EDICIÓN DE METADATOS Y CARÁTULAS:\n" +
                "   • Arrastra archivos o carpetas completas a la ventana.\n" +
                "   • Modifica Título, Artista, Álbum, Pista, Año y Género.\n" +
                "   • Pulsa 'Auto-Tags desde Nombre' para deducir automáticamente el artista y título si los nombres tienen formato '01. Artista - Título'.\n" +
                "   • Añade o cambia la carátula embebida en un clic para verla en cualquier reproductor.\n\n" +
                "2. BÚSQUEDA AUTOMÁTICA DE LETRAS (LRCLIB):\n" +
                "   • Conexión directa a la mayor base de datos abierta de letras sincronizadas y en texto plano.\n" +
                "   • Pulsa 'Buscar Letras (Lote)' para consultar e incrustar las letras de 50 temas en segundos sin escribir nada.\n" +
                "   • Las letras se guardan dentro del propio MP3 (tag USLT) o se pueden exportar como archivo karaoke (.LRC).\n\n" +
                "3. NORMALIZACIÓN DE VOLUMEN (EBU R128 / LOUDNORM):\n" +
                "   • Evita los saltos bruscos de volumen entre canciones en el coche o auriculares.\n" +
                "   • Elige entre el estándar de streaming/ReplayGain (-14 LUFS / 89 dB) o nivel alto para exteriores (-11 LUFS).\n" +
                "   • Mantiene el 100% de la calidad de audio preservando todos los metadatos y carátulas.\n\n" +
                "4. RENOMBRADO INTELIGENTE:\n" +
                "   • Renombra archivos masivamente con patrones limpios como '{Track} - {Artist} - {Title}'.\n\n" +
                "5. REPRODUCTOR INTEGRADO:\n" +
                "   • Haz doble clic sobre cualquier canción para escucharla, probar su volumen y comprobar el resultado en vivo.",
                "Guía de Uso — MP3 Studio Pro",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        #endregion
    }
}
