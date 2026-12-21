using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace MP3StudioPro.Models
{
    public class SongItem : INotifyPropertyChanged
    {
        static SongItem()
        {
            TagLib.Id3v2.Tag.DefaultVersion = 3;
            TagLib.Id3v2.Tag.ForceDefaultVersion = true;
        }

        private bool _isSelected = true;
        private string _filePath = string.Empty;
        private string _fileName = string.Empty;
        private string _newFileName = string.Empty;
        private string _title = string.Empty;
        private string _artist = string.Empty;
        private string _album = string.Empty;
        private uint _year = 0;
        private uint _track = 0;
        private uint _trackTotal = 0;
        private string _genre = string.Empty;
        private string _comment = string.Empty;
        private string _duration = "00:00";
        private int _durationSeconds = 0;
        private int _bitrate = 0;
        private string _lyrics = string.Empty;
        private string _syncedLyrics = string.Empty;
        private bool _hasLyrics = false;
        private bool _lyricsLoaded = true;
        private long _fileSize = 0;
        private DateTime _lastWriteTimeUtc = DateTime.MinValue;
        private BitmapImage? _coverImage;
        private byte[]? _coverBytes;
        private bool _hasCover = false;
        private string _volumeInfo = "No analizado";
        private double _meanVolumeDb = double.NaN;
        private double _maxVolumeDb = double.NaN;
        private string _status = "Listo";
        private string? _searchText;
        private bool _isPlaying = false;
        private bool _isDirty = false;

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        }

        public bool IsSelected
        {
            get => _isSelected;
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
        }

        public string FilePath
        {
            get => _filePath;
            set { if (_filePath != value) { _filePath = value; OnPropertyChanged(); } }
        }

        public string SearchText
        {
            get
            {
                if (_searchText == null)
                {
                    _searchText = $"{_title}\0{_artist}\0{_album}\0{_fileName}".ToLowerInvariant();
                }
                return _searchText;
            }
        }

        private void InvalidateSearchText() => _searchText = null;

        public string FileName
        {
            get => _fileName;
            set { if (_fileName != value) { _fileName = value; InvalidateSearchText(); OnPropertyChanged(); } }
        }

        public string NewFileName
        {
            get => _newFileName;
            set { if (_newFileName != value) { _newFileName = value; OnPropertyChanged(); } }
        }

        public string Title
        {
            get => _title;
            set { if (_title != value) { _title = value; _isDirty = true; InvalidateSearchText(); OnPropertyChanged(); } }
        }

        public string Artist
        {
            get => _artist;
            set { if (_artist != value) { _artist = value; _isDirty = true; InvalidateSearchText(); OnPropertyChanged(); } }
        }

        public string Album
        {
            get => _album;
            set { if (_album != value) { _album = value; _isDirty = true; InvalidateSearchText(); OnPropertyChanged(); } }
        }

        public uint Year
        {
            get => _year;
            set { if (_year != value) { _year = value; _isDirty = true; OnPropertyChanged(); } }
        }

        public uint Track
        {
            get => _track;
            set { if (_track != value) { _track = value; _isDirty = true; OnPropertyChanged(); } }
        }

        public uint TrackTotal
        {
            get => _trackTotal;
            set { if (_trackTotal != value) { _trackTotal = value; _isDirty = true; OnPropertyChanged(); } }
        }

        public string Genre
        {
            get => _genre;
            set { if (_genre != value) { _genre = value; _isDirty = true; OnPropertyChanged(); } }
        }

        public string Comment
        {
            get => _comment;
            set { if (_comment != value) { _comment = value; _isDirty = true; OnPropertyChanged(); } }
        }

        public string Duration
        {
            get => _duration;
            set { if (_duration != value) { _duration = value; OnPropertyChanged(); } }
        }

        public int DurationSeconds
        {
            get => _durationSeconds;
            set { if (_durationSeconds != value) { _durationSeconds = value; OnPropertyChanged(); } }
        }

        public int Bitrate
        {
            get => _bitrate;
            set { if (_bitrate != value) { _bitrate = value; OnPropertyChanged(); } }
        }

        public string Lyrics
        {
            get => _lyrics;
            set
            {
                if (_lyrics != value || !_lyricsLoaded)
                {
                    _lyrics = value ?? string.Empty;
                    _lyricsLoaded = true;
                    HasLyrics = !string.IsNullOrWhiteSpace(_lyrics);
                    _isDirty = true;
                    OnPropertyChanged();
                }
            }
        }

        public bool LyricsLoaded
        {
            get => _lyricsLoaded;
            set { if (_lyricsLoaded != value) { _lyricsLoaded = value; OnPropertyChanged(); } }
        }

        public long FileSize
        {
            get => _fileSize;
            set { if (_fileSize != value) { _fileSize = value; OnPropertyChanged(); } }
        }

        public DateTime LastWriteTimeUtc
        {
            get => _lastWriteTimeUtc;
            set { if (_lastWriteTimeUtc != value) { _lastWriteTimeUtc = value; OnPropertyChanged(); } }
        }

        public string SyncedLyrics
        {
            get => _syncedLyrics;
            set { if (_syncedLyrics != value) { _syncedLyrics = value; OnPropertyChanged(); } }
        }

        public bool HasLyrics
        {
            get => _hasLyrics;
            set { if (_hasLyrics != value) { _hasLyrics = value; OnPropertyChanged(); OnPropertyChanged(nameof(LyricsBadge)); } }
        }

        public string LyricsBadge => HasLyrics ? "✓ Con Letra" : "—";

        public BitmapImage? CoverImage
        {
            get => _coverImage;
            set { if (_coverImage != value) { _coverImage = value; OnPropertyChanged(); } }
        }

        public byte[]? CoverBytes
        {
            get => _coverBytes;
            set
            {
                _coverBytes = value;
                HasCover = _coverBytes != null && _coverBytes.Length > 0;
                if (HasCover)
                {
                    try
                    {
                        using var ms = new MemoryStream(_coverBytes!);
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.StreamSource = ms;
                        bmp.DecodePixelWidth = 140;
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.Freeze();
                        CoverImage = bmp;
                    }
                    catch
                    {
                        CoverImage = null;
                    }
                }
                else
                {
                    CoverImage = null;
                }
                _isDirty = true;
                OnPropertyChanged();
            }
        }

        public bool HasCover
        {
            get => _hasCover;
            set { if (_hasCover != value) { _hasCover = value; OnPropertyChanged(); } }
        }

        public void SetCoverSilently(byte[]? bytes, BitmapImage? image)
        {
            _coverBytes = bytes;
            if (bytes != null && bytes.Length > 0)
            {
                _hasCover = true;
            }

            if (image != null)
            {
                _coverImage = image;
            }
            else if (_coverBytes != null && _coverBytes.Length > 0)
            {
                _coverImage = CreateFrozenBitmap(_coverBytes, 140);
            }
            else
            {
                _coverImage = null;
            }

            OnPropertyChanged(nameof(HasCover));
            OnPropertyChanged(nameof(CoverImage));
        }

        public static BitmapImage? CreateFrozenBitmap(byte[] bytes, int decodeWidth = 100)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = ms;
                bmp.DecodePixelWidth = decodeWidth;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public string VolumeInfo
        {
            get => _volumeInfo;
            set { if (_volumeInfo != value) { _volumeInfo = value; OnPropertyChanged(); } }
        }

        public double MeanVolumeDb
        {
            get => _meanVolumeDb;
            set { if (_meanVolumeDb != value) { _meanVolumeDb = value; OnPropertyChanged(); } }
        }

        public double MaxVolumeDb
        {
            get => _maxVolumeDb;
            set { if (_maxVolumeDb != value) { _maxVolumeDb = value; OnPropertyChanged(); } }
        }

        public string Status
        {
            get => _status;
            set { if (_status != value) { _status = value; OnPropertyChanged(); } }
        }

        public bool IsPlaying
        {
            get => _isPlaying;
            set { if (_isPlaying != value) { _isPlaying = value; OnPropertyChanged(); } }
        }

        public bool IsDirty
        {
            get => _isDirty;
            set { if (_isDirty != value) { _isDirty = value; OnPropertyChanged(); } }
        }

        public static byte[]? CreateThumbnailJpegBytes(byte[] rawBytes, int targetSize = 96)
        {
            if (rawBytes == null || rawBytes.Length == 0) return null;
            try
            {
                var bmp = CreateFrozenBitmap(rawBytes, targetSize);
                if (bmp == null) return null;
                var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var outMs = new MemoryStream();
                encoder.Save(outMs);
                return outMs.ToArray();
            }
            catch
            {
                return null;
            }
        }

        public void EnsureLyricsLoaded()
        {
            if (_lyricsLoaded || !_hasLyrics || string.IsNullOrWhiteSpace(FilePath) || !File.Exists(FilePath))
            {
                _lyricsLoaded = true;
                return;
            }
            try
            {
                using var file = TagLib.File.Create(FilePath);
                _lyrics = file.Tag?.Lyrics ?? string.Empty;
                _hasLyrics = !string.IsNullOrWhiteSpace(_lyrics);
                _lyricsLoaded = true;
            }
            catch { }
        }

        public void RefreshFileStamp()
        {
            try
            {
                var fi = new FileInfo(FilePath);
                if (fi.Exists)
                {
                    _fileSize = fi.Length;
                    _lastWriteTimeUtc = fi.LastWriteTimeUtc;
                }
            }
            catch { }
        }

        public static SongItem FromFile(string path)
        {
            var item = new SongItem
            {
                FilePath = path,
                FileName = Path.GetFileName(path)
            };
            item.RefreshFileStamp();

            try
            {
                using var file = TagLib.File.Create(path);
                var tag = file.Tag;

                item._title = tag.Title ?? string.Empty;
                item._artist = tag.FirstPerformer ?? tag.FirstAlbumArtist ?? string.Empty;
                item._album = tag.Album ?? string.Empty;
                item._year = tag.Year;
                item._track = tag.Track;
                item._trackTotal = tag.TrackCount;
                item._genre = tag.FirstGenre ?? string.Empty;
                item._comment = tag.Comment ?? string.Empty;
                item._lyrics = tag.Lyrics ?? string.Empty;
                item._hasLyrics = !string.IsNullOrWhiteSpace(item._lyrics);
                item._lyricsLoaded = true;

                if (file.Properties != null)
                {
                    item._durationSeconds = (int)file.Properties.Duration.TotalSeconds;
                    item._duration = $"{(int)file.Properties.Duration.TotalMinutes:D2}:{file.Properties.Duration.Seconds:D2}";
                    item._bitrate = file.Properties.AudioBitrate;
                }

                // Carátula embebida: guardar solo miniatura en memoria (evita retener CoverBytes completos para toda la biblioteca)
                if (tag.Pictures != null && tag.Pictures.Length > 0)
                {
                    var raw = tag.Pictures[0].Data.Data;
                    if (raw != null && raw.Length > 0)
                    {
                        item._hasCover = true;
                        item._coverImage = CreateFrozenBitmap(raw, 96);
                    }
                }

                // Si título está vacío, sugerir a partir del nombre de archivo
                if (string.IsNullOrWhiteSpace(item._title))
                {
                    item.GuessTagsFromFileName();
                }
            }
            catch (Exception ex)
            {
                item.Status = $"Error al leer: {ex.Message}";
            }

            item.IsDirty = false;
            return item;
        }

        public void SaveTags()
        {
            try
            {
                using var file = TagLib.File.Create(FilePath);
                var tag = file.Tag;

                tag.Title = Title?.Trim();
                tag.Performers = !string.IsNullOrWhiteSpace(Artist)
                    ? new[] { Artist.Trim() }
                    : Array.Empty<string>();
                tag.Album = Album?.Trim();
                tag.Year = Year;
                tag.Track = Track;
                tag.TrackCount = TrackTotal;
                tag.Genres = !string.IsNullOrWhiteSpace(Genre)
                    ? new[] { Genre.Trim() }
                    : Array.Empty<string>();
                tag.Comment = Comment?.Trim();
                // Solo sobrescribir la letra si realmente fue cargada/editada, para no borrar letras aún no leídas desde disco
                if (_lyricsLoaded)
                {
                    tag.Lyrics = Lyrics?.Trim();
                }

                if (CoverBytes != null && CoverBytes.Length > 0)
                {
                    string mime = "image/jpeg";
                    if (CoverBytes.Length > 8 && CoverBytes[0] == 0x89 && CoverBytes[1] == 0x50 && CoverBytes[2] == 0x4E && CoverBytes[3] == 0x47)
                    {
                        mime = "image/png";
                    }
                    else if (CoverBytes.Length > 12 && CoverBytes[0] == 0x52 && CoverBytes[1] == 0x49 && CoverBytes[2] == 0x46 && CoverBytes[3] == 0x46
                          && CoverBytes[8] == 0x57 && CoverBytes[9] == 0x45 && CoverBytes[10] == 0x42 && CoverBytes[11] == 0x50)
                    {
                        mime = "image/webp";
                    }

                    var pic = new TagLib.ByteVector(CoverBytes);
                    tag.Pictures = new TagLib.IPicture[]
                    {
                        new TagLib.Picture(pic)
                        {
                            Type = TagLib.PictureType.FrontCover,
                            Description = "Cover",
                            MimeType = mime
                        }
                    };
                }
                else if (!HasCover)
                {
                    tag.Pictures = Array.Empty<TagLib.IPicture>();
                }

                file.Save();
                RefreshFileStamp();
                IsDirty = false;
                Status = "✓ Guardado";
            }
            catch (Exception ex)
            {
                MP3StudioPro.Services.LogService.LogError("SongItem.SaveTags", ex, FilePath);
                Status = $"Error al guardar: {ex.Message}";
                throw;
            }
        }

        // Recarga todos los metadatos desde el archivo en disco (usado tras sustituir el archivo)
        public Task ReloadFromDiskAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    using var file = TagLib.File.Create(FilePath);
                    var tag = file.Tag;

                    Title   = tag.Title           ?? string.Empty;
                    Artist  = tag.FirstPerformer  ?? tag.FirstAlbumArtist ?? string.Empty;
                    Album   = tag.Album            ?? string.Empty;
                    Year    = tag.Year;
                    Track   = tag.Track;
                    Genre   = tag.FirstGenre       ?? string.Empty;
                    Comment = tag.Comment          ?? string.Empty;
                    Lyrics  = tag.Lyrics           ?? string.Empty;

                    if (file.Properties != null)
                    {
                        _durationSeconds = (int)file.Properties.Duration.TotalSeconds;
                        _duration = $"{(int)file.Properties.Duration.TotalMinutes:D2}:{file.Properties.Duration.Seconds:D2}";
                        Bitrate  = file.Properties.AudioBitrate;
                        OnPropertyChanged(nameof(Duration));
                        OnPropertyChanged(nameof(DurationSeconds));
                    }

                    if (tag.Pictures != null && tag.Pictures.Length > 0)
                        CoverBytes = tag.Pictures[0].Data.Data;

                    IsDirty = false;
                    Status  = "✓ Sustituido";
                }
                catch (Exception ex)
                {
                    Status = $"Error al recargar: {ex.Message}";
                }
            });
        }

        public void GuessTagsFromFileName()
        {
            string baseName = Path.GetFileNameWithoutExtension(FileName).Trim();

            // Patrón común: "01. Artista - Título" o "01 - Artista - Título"
            var matchTrackArtistTitle = Regex.Match(baseName, @"^(\d{1,3})[\.\s_-]+([^-]+)\s*-\s*(.+)$");
            if (matchTrackArtistTitle.Success)
            {
                if (uint.TryParse(matchTrackArtistTitle.Groups[1].Value, out uint tr)) Track = tr;
                Artist = matchTrackArtistTitle.Groups[2].Value.Trim();
                Title = CleanTitleNoise(matchTrackArtistTitle.Groups[3].Value);
                return;
            }

            // Patrón: "Artista - Título"
            var matchArtistTitle = Regex.Match(baseName, @"^([^-]+)\s*-\s*(.+)$");
            if (matchArtistTitle.Success)
            {
                Artist = matchArtistTitle.Groups[1].Value.Trim();
                Title = CleanTitleNoise(matchArtistTitle.Groups[2].Value);
                return;
            }

            // Patrón: "01. Título" o "01 - Título"
            var matchTrackTitle = Regex.Match(baseName, @"^(\d{1,3})[\.\s_-]+(.+)$");
            if (matchTrackTitle.Success)
            {
                if (uint.TryParse(matchTrackTitle.Groups[1].Value, out uint tr)) Track = tr;
                Title = CleanTitleNoise(matchTrackTitle.Groups[2].Value);
                return;
            }

            // Título simple
            Title = CleanTitleNoise(baseName);
        }

        private static string CleanTitleNoise(string raw)
        {
            string clean = raw.Trim();
            // Quitar sufijos de YouTube como (Official Audio), [Lyrics], (Video Oficial), etc.
            clean = Regex.Replace(clean, @"\s*[\(\[](?:Official\s+(?:Audio|Video|Music\s+Video)|Video\s+Oficial|Audio\s+Oficial|Lyric\s+Video|Lyrics|Remastered|HD|4K|Audio)[\)\]]", "", RegexOptions.IgnoreCase);
            clean = Regex.Replace(clean, @"\s+", " ").Trim();
            return clean;
        }

        public string ComputeArtistTitleWithFeat()
        {
            string cleanArtist = !string.IsNullOrWhiteSpace(Artist) ? Artist.Trim() : "Artista";
            string cleanTitle = !string.IsNullOrWhiteSpace(Title) ? Title.Trim() : Path.GetFileNameWithoutExtension(FileName);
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

            cleanArtist = cleanArtist.Trim('-', ' ', ',');
            cleanTitle = cleanTitle.Trim('-', ' ', ',');
            collab = collab.Trim('-', ' ', ',');

            string ext = Path.GetExtension(FilePath);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".mp3";

            string finalName = !string.IsNullOrWhiteSpace(collab)
                ? $"{cleanArtist} - {cleanTitle} (feat. {collab}){ext}"
                : $"{cleanArtist} - {cleanTitle}{ext}";

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                finalName = finalName.Replace(c, '_');
            }

            return Regex.Replace(finalName, @"\s+", " ").Trim();
        }

        public string ComputeFormattedName(string pattern)
        {
            if (pattern.Contains("(ft.)") || pattern.Contains("(feat.)"))
            {
                return ComputeArtistTitleWithFeat();
            }

            string trackStr = Track > 0 ? Track.ToString("D2") : "01";
            string titleStr = !string.IsNullOrWhiteSpace(Title) ? Title : Path.GetFileNameWithoutExtension(FileName);
            string artistStr = !string.IsNullOrWhiteSpace(Artist) ? Artist : "Artista Desconocido";
            string albumStr = !string.IsNullOrWhiteSpace(Album) ? Album : "Álbum Desconocido";
            string yearStr = Year > 0 ? Year.ToString() : "";

            string result = pattern
                .Replace("{Track}", trackStr)
                .Replace("{Title}", titleStr)
                .Replace("{Artist}", artistStr)
                .Replace("{Album}", albumStr)
                .Replace("{Year}", yearStr);

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                result = result.Replace(c, '_');
            }

            string ext = Path.GetExtension(FilePath);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".mp3";

            result = Regex.Replace(result, @"\s+", " ").Trim();
            if (!result.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                result += ext;
            }

            return result;
        }

        public CachedSongDto ToCacheDto()
        {
            return new CachedSongDto
            {
                FilePath = FilePath,
                FileName = FileName,
                FileSize = FileSize,
                LastWriteTimeUtc = LastWriteTimeUtc == DateTime.MinValue ? null : LastWriteTimeUtc,
                Title = Title,
                Artist = Artist,
                Album = Album,
                Year = Year,
                Track = Track,
                TrackTotal = TrackTotal,
                Genre = Genre,
                Comment = Comment,
                Duration = Duration,
                DurationSeconds = _durationSeconds,
                Bitrate = Bitrate,
                Lyrics = string.Empty, // No almacenar letras completas en library_cache.json
                HasLyrics = HasLyrics,
                HasCover = HasCover,
                VolumeInfo = VolumeInfo,
                MeanVolumeDb = double.IsNaN(MeanVolumeDb) ? null : MeanVolumeDb,
                MaxVolumeDb = double.IsNaN(MaxVolumeDb) ? null : MaxVolumeDb
            };
        }

        public static SongItem FromCacheDto(CachedSongDto dto)
        {
            bool hasLegacyLyrics = !string.IsNullOrWhiteSpace(dto.Lyrics);
            bool hasLyrics = dto.HasLyrics || hasLegacyLyrics;
            return new SongItem
            {
                FilePath = dto.FilePath,
                FileName = !string.IsNullOrEmpty(dto.FileName) ? dto.FileName : Path.GetFileName(dto.FilePath),
                _fileSize = dto.FileSize,
                _lastWriteTimeUtc = dto.LastWriteTimeUtc ?? DateTime.MinValue,
                _title = dto.Title ?? string.Empty,
                _artist = dto.Artist ?? string.Empty,
                _album = dto.Album ?? string.Empty,
                _year = dto.Year,
                _track = dto.Track,
                _trackTotal = dto.TrackTotal,
                _genre = dto.Genre ?? string.Empty,
                _comment = dto.Comment ?? string.Empty,
                _duration = !string.IsNullOrEmpty(dto.Duration) ? dto.Duration : "00:00",
                _durationSeconds = dto.DurationSeconds,
                _bitrate = dto.Bitrate,
                _lyrics = hasLegacyLyrics ? dto.Lyrics : string.Empty,
                _hasLyrics = hasLyrics,
                _lyricsLoaded = hasLegacyLyrics || !hasLyrics,
                _hasCover = dto.HasCover,
                _volumeInfo = !string.IsNullOrEmpty(dto.VolumeInfo) ? dto.VolumeInfo : "No analizado",
                _meanVolumeDb = dto.MeanVolumeDb ?? double.NaN,
                _maxVolumeDb = dto.MaxVolumeDb ?? double.NaN,
                _status = "Listo",
                _isDirty = false
            };
        }
    }

    public class CachedSongDto
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public DateTime? LastWriteTimeUtc { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public uint Year { get; set; }
        public uint Track { get; set; }
        public uint TrackTotal { get; set; }
        public string Genre { get; set; } = string.Empty;
        public string Comment { get; set; } = string.Empty;
        public string Duration { get; set; } = "00:00";
        public int DurationSeconds { get; set; }
        public int Bitrate { get; set; }
        public string Lyrics { get; set; } = string.Empty;
        public bool HasLyrics { get; set; }
        public bool HasCover { get; set; }
        public string VolumeInfo { get; set; } = "No analizado";
        public double? MeanVolumeDb { get; set; }
        public double? MaxVolumeDb { get; set; }
    }

    public class LibraryCache
    {
        public int SchemaVersion { get; set; } = 2;
        public string BaseMusicDirectory { get; set; } = string.Empty;
        public System.Collections.Generic.List<string> LoadedFolders { get; set; } = new();
        public System.Collections.Generic.List<CachedSongDto> Songs { get; set; } = new();
    }
}
