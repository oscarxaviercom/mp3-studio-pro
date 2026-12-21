using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace MP3StudioPro.Services
{
    public class MusicCandidate
    {
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public uint Year { get; set; } = 0;
        public uint TrackNumber { get; set; } = 0;
        public uint TrackCount { get; set; } = 0;
        public string Genre { get; set; } = string.Empty;
        public string ThumbnailUrl { get; set; } = string.Empty;
        public string HighResCoverUrl { get; set; } = string.Empty;
        public long DurationMs { get; set; } = 0;

        public string DisplayYear => Year > 0 ? Year.ToString() : "—";
        public string DisplayTrack => TrackNumber > 0 ? (TrackCount > 0 ? $"Pista {TrackNumber}/{TrackCount}" : $"Pista {TrackNumber}") : "";
        public string DisplayDuration
        {
            get
            {
                if (DurationMs <= 0) return "";
                var ts = TimeSpan.FromMilliseconds(DurationMs);
                return $"⏱ {(int)ts.TotalMinutes}:{ts.Seconds:D2}";
            }
        }
    }

    public class MusicMatchResult
    {
        public bool Success { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public uint Year { get; set; } = 0;
        public uint TrackNumber { get; set; } = 0;
        public uint TrackCount { get; set; } = 0;
        public string Genre { get; set; } = string.Empty;
        public string CoverUrl { get; set; } = string.Empty;
        public byte[]? CoverBytes { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    public static class MusicMetadataService
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, MusicMatchResult> _sessionLookupCache =
            new(StringComparer.OrdinalIgnoreCase);

        static MusicMetadataService()
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        }

        public static async Task<List<MusicCandidate>> SearchCandidatesAsync(string title, string? artist = null, int limit = 20)
        {
            var list = new List<MusicCandidate>();
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
            {
                return list;
            }

            string cleanTitle = CleanQuery(title ?? "");
            string cleanArtist = !string.IsNullOrWhiteSpace(artist) ? CleanQuery(artist) : "";

            // Extraer artista principal en caso de múltiples artistas / colaboraciones
            string primaryArtist = cleanArtist;
            int separatorIdx = cleanArtist.IndexOfAny(new[] { ',', ';', '/', '&' });
            if (separatorIdx > 0)
            {
                primaryArtist = cleanArtist.Substring(0, separatorIdx).Trim();
            }

            string term = !string.IsNullOrWhiteSpace(cleanArtist) ? $"{cleanArtist} {cleanTitle}".Trim() : cleanTitle;
            if (string.IsNullOrWhiteSpace(term)) return list;

            try
            {
                // 1. Tienda de Apple Music / iTunes de España y Europa (country=ES)
                await ExecuteItunesSearchAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&entity=song&country=ES&limit={limit}", list);

                // 2. Si es una colaboración y hay pocos resultados, buscar con el artista principal
                if (list.Count < 2 && primaryArtist != cleanArtist && !string.IsNullOrWhiteSpace(primaryArtist))
                {
                    string primaryTerm = $"{primaryArtist} {cleanTitle}".Trim();
                    await ExecuteItunesSearchAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(primaryTerm)}&entity=song&country=ES&limit={limit}", list);
                }

                // 3. Tienda global de Estados Unidos (country=US) como respaldo para catálogo internacional
                if (list.Count < 2)
                {
                    await ExecuteItunesSearchAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&entity=song&country=US&limit={limit}", list);
                }

                // 4. Catálogo europeo de Deezer como respaldo adicional
                if (list.Count == 0)
                {
                    await ExecuteDeezerSearchAsync($"https://api.deezer.com/search?q={Uri.EscapeDataString(term)}&limit={limit}", list);
                }

                // 5. Fallback buscando sólo por título si teníamos artista pero no hubo coincidencias compuestas
                if (list.Count == 0 && !string.IsNullOrWhiteSpace(cleanArtist) && !string.IsNullOrWhiteSpace(cleanTitle))
                {
                    await ExecuteItunesSearchAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(cleanTitle)}&entity=song&country=ES&limit={limit}", list);
                    if (list.Count == 0)
                    {
                        await ExecuteItunesSearchAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(cleanTitle)}&entity=song&country=US&limit={limit}", list);
                    }
                    if (list.Count == 0)
                    {
                        await ExecuteDeezerSearchAsync($"https://api.deezer.com/search?q={Uri.EscapeDataString(cleanTitle)}&limit={limit}", list);
                    }
                }
            }
            catch { }

            return list;
        }

        private static async Task ExecuteItunesSearchAsync(string url, List<MusicCandidate> list)
        {
            try
            {
                using var resp = await _httpClient.GetAsync(url);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("results", out var results))
                    {
                        ParseResultsIntoList(results, list);
                    }
                }
            }
            catch { }
        }

        private static async Task ExecuteDeezerSearchAsync(string url, List<MusicCandidate> list)
        {
            try
            {
                using var resp = await _httpClient.GetAsync(url);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("data", out var data))
                    {
                        ParseDeezerResultsIntoList(data, list);
                    }
                }
            }
            catch { }
        }

        private static void ParseDeezerResultsIntoList(JsonElement data, List<MusicCandidate> list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
            {
                seen.Add($"{item.Artist}|{item.Album}|{item.Title}");
            }

            foreach (var r in data.EnumerateArray())
            {
                string trackName = r.TryGetProperty("title", out var trk) ? trk.GetString() ?? "" : "";
                string artistName = "";
                if (r.TryGetProperty("artist", out var artObj) && artObj.TryGetProperty("name", out var art))
                {
                    artistName = art.GetString() ?? "";
                }

                string albumName = "";
                string coverUrl = "";
                string thumbUrl = "";
                if (r.TryGetProperty("album", out var albObj))
                {
                    if (albObj.TryGetProperty("title", out var alb)) albumName = alb.GetString() ?? "";
                    if (albObj.TryGetProperty("cover_xl", out var cvXl)) coverUrl = cvXl.GetString() ?? "";
                    if (string.IsNullOrEmpty(coverUrl) && albObj.TryGetProperty("cover_big", out var cvBig)) coverUrl = cvBig.GetString() ?? "";
                    if (albObj.TryGetProperty("cover_medium", out var cvMed)) thumbUrl = cvMed.GetString() ?? "";
                }

                string key = $"{artistName}|{albumName}|{trackName}";
                if (seen.Contains(key)) continue;
                seen.Add(key);

                long duration = 0;
                if (r.TryGetProperty("duration", out var dur) && dur.TryGetInt64(out long sec))
                {
                    duration = sec * 1000;
                }

                list.Add(new MusicCandidate
                {
                    Title = trackName,
                    Artist = artistName,
                    Album = albumName,
                    Year = 0,
                    Genre = "Music",
                    TrackNumber = 0,
                    TrackCount = 0,
                    DurationMs = duration,
                    ThumbnailUrl = thumbUrl,
                    HighResCoverUrl = coverUrl
                });
            }
        }

        private static void ParseResultsIntoList(JsonElement results, List<MusicCandidate> list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
            {
                seen.Add($"{item.Artist}|{item.Album}|{item.Title}");
            }

            foreach (var r in results.EnumerateArray())
            {
                string album = r.TryGetProperty("collectionName", out var alb) ? alb.GetString() ?? "" : "";
                string trackName = r.TryGetProperty("trackName", out var trk) ? trk.GetString() ?? "" : "";
                string artistName = r.TryGetProperty("artistName", out var art) ? art.GetString() ?? "" : "";
                string genre = r.TryGetProperty("primaryGenreName", out var gen) ? gen.GetString() ?? "" : "";

                string key = $"{artistName}|{album}|{trackName}";
                if (seen.Contains(key)) continue;
                seen.Add(key);

                uint year = 0;
                if (r.TryGetProperty("releaseDate", out var rel))
                {
                    string relStr = rel.GetString() ?? "";
                    if (relStr.Length >= 4 && uint.TryParse(relStr.Substring(0, 4), out uint yr))
                    {
                        year = yr;
                    }
                }

                uint trackNum = 0;
                if (r.TryGetProperty("trackNumber", out var tn) && tn.TryGetUInt32(out uint trkNumVal))
                {
                    trackNum = trkNumVal;
                }

                uint trackTotal = 0;
                if (r.TryGetProperty("trackCount", out var tc) && tc.TryGetUInt32(out uint trkTotVal))
                {
                    trackTotal = trkTotVal;
                }

                long duration = 0;
                if (r.TryGetProperty("trackTimeMillis", out var tm) && tm.TryGetInt64(out long dVal))
                {
                    duration = dVal;
                }

                string thumb = "";
                string highRes = "";
                if (r.TryGetProperty("artworkUrl100", out var art100))
                {
                    thumb = art100.GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(thumb))
                    {
                        highRes = thumb.Replace("100x100bb", "600x600bb");
                    }
                }

                list.Add(new MusicCandidate
                {
                    Title = trackName,
                    Artist = artistName,
                    Album = album,
                    Year = year,
                    Genre = genre,
                    TrackNumber = trackNum,
                    TrackCount = trackTotal,
                    DurationMs = duration,
                    ThumbnailUrl = thumb,
                    HighResCoverUrl = highRes
                });
            }
        }

        public static async Task<MusicMatchResult> CandidateToMatchResultAsync(MusicCandidate candidate)
        {
            byte[]? coverBytes = null;
            if (!string.IsNullOrWhiteSpace(candidate.HighResCoverUrl))
            {
                coverBytes = await DownloadCoverBytesAsync(candidate.HighResCoverUrl);
            }

            return new MusicMatchResult
            {
                Success = true,
                Title = candidate.Title,
                Artist = candidate.Artist,
                Album = candidate.Album,
                Year = candidate.Year,
                Genre = candidate.Genre,
                TrackNumber = candidate.TrackNumber,
                TrackCount = candidate.TrackCount,
                CoverUrl = candidate.HighResCoverUrl,
                CoverBytes = coverBytes
            };
        }

        public static async Task<byte[]?> DownloadCoverBytesAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            try
            {
                using var resp = await _httpClient.GetAsync(url);
                if (resp.IsSuccessStatusCode)
                {
                    return await resp.Content.ReadAsByteArrayAsync();
                }
            }
            catch { }
            return null;
        }

        public static async Task<MusicMatchResult> LookupAlbumAndCoverAsync(
            string title,
            string? artist = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return new MusicMatchResult { Success = false, Error = "El título está vacío." };
            }

            string cacheKey = $"{CleanQuery(artist ?? "").ToLowerInvariant()}|{CleanQuery(title).ToLowerInvariant()}";
            if (_sessionLookupCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var candidates = await SearchCandidatesAsync(title, artist, limit: 10);
            cancellationToken.ThrowIfCancellationRequested();

            if (candidates.Count > 0)
            {
                var found = await CandidateToMatchResultAsync(candidates[0]);
                _sessionLookupCache[cacheKey] = found;
                return found;
            }

            var notFound = new MusicMatchResult { Success = false, Error = "No se encontraron álbumes ni carátulas coincidentes." };
            _sessionLookupCache[cacheKey] = notFound;
            return notFound;
        }

        private static string CleanQuery(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string clean = raw.Trim();

            // Reemplazar caracteres especiales y unicode comunes en rips de YouTube / webs
            clean = clean.Replace('⧸', '/')
                         .Replace('？', '?')
                         .Replace('！', '!')
                         .Replace('（', '(')
                         .Replace('）', ')')
                         .Replace('“', '"')
                         .Replace('”', '"');

            // Quitar colaboraciones comunes feat / ft / with / prod
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s*[\(\[](?:feat|ft|with|prod\.)[^\)\]]+[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            // Quitar sufijos de videos o remasterizaciones: Official Video, Audio Oficial, Remastered, año de 4 dígitos (1985), etc.
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s*[\(\[](?:Official\s+(?:Audio|Video|Music\s+Video)|Video\s+Oficial|Audio\s+Oficial|Lyric\s+Video|Lyrics|Remastered|Remaster|En\s+Vivo|Live|HD|4K|\d{4})[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            // Si tiene barras compuestas como "Título / Subtítulo", tomar la primera parte representativa
            if (clean.Contains('/'))
            {
                var parts = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0]))
                {
                    clean = parts[0];
                }
            }

            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s+", " ").Trim();
            return clean;
        }
    }
}
