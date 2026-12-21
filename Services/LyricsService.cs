using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace MP3StudioPro.Services
{
    public class LyricsResult
    {
        public bool Success { get; set; }
        public string PlainLyrics { get; set; } = string.Empty;
        public string SyncedLyrics { get; set; } = string.Empty;
        public string TrackName { get; set; } = string.Empty;
        public string ArtistName { get; set; } = string.Empty;
        public string Source { get; set; } = "LRCLIB";
        public string Error { get; set; } = string.Empty;
    }

    public static class LyricsService
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LyricsResult> _sessionCache =
            new(StringComparer.OrdinalIgnoreCase);

        static LyricsService()
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MP3StudioPro/1.0 (https://github.com/antigravity/mp3studiopro)");
        }

        public static async Task<LyricsResult> FetchLyricsAsync(
            string title,
            string artist,
            string? album = null,
            int durationSeconds = 0,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return new LyricsResult { Success = false, Error = "Título vacío." };
            }

            string cleanTitle = CleanQuery(title);
            string cleanArtist = CleanQuery(artist);
            string cacheKey = $"{cleanArtist.ToLowerInvariant()}|{cleanTitle.ToLowerInvariant()}";
            if (_sessionCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            // 1. Intento exacto: /api/get con title y artist
            try
            {
                string url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(cleanTitle)}&artist_name={Uri.EscapeDataString(cleanArtist)}";
                if (!string.IsNullOrWhiteSpace(album))
                {
                    url += $"&album_name={Uri.EscapeDataString(CleanQuery(album))}";
                }
                if (durationSeconds > 0)
                {
                    url += $"&duration={durationSeconds}";
                }

                using var resp = await _httpClient.GetAsync(url, cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(cancellationToken);
                    var res = ParseLyricsJson(json);
                    if (res != null && res.Success)
                    {
                        _sessionCache[cacheKey] = res;
                        return res;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { }

            // 2. Intento relajado: /api/get solo con track_name y artist_name sin duración ni álbum
            if (durationSeconds > 0 || !string.IsNullOrWhiteSpace(album))
            {
                try
                {
                    string url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(cleanTitle)}&artist_name={Uri.EscapeDataString(cleanArtist)}";
                    using var resp = await _httpClient.GetAsync(url, cancellationToken);
                    if (resp.IsSuccessStatusCode)
                    {
                        string json = await resp.Content.ReadAsStringAsync(cancellationToken);
                        var res = ParseLyricsJson(json);
                        if (res != null && res.Success)
                        {
                            _sessionCache[cacheKey] = res;
                            return res;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch { }
            }

            // 3. Fallback de búsqueda difusa: /api/search?q=...
            try
            {
                string query = string.IsNullOrWhiteSpace(cleanArtist) ? cleanTitle : $"{cleanArtist} {cleanTitle}";
                string searchUrl = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(query)}";

                using var resp = await _httpClient.GetAsync(searchUrl, cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(cancellationToken);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                    {
                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            string plain = item.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                            string synced = item.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                            string trName = item.TryGetProperty("trackName", out var tn) ? tn.GetString() ?? "" : "";
                            string arName = item.TryGetProperty("artistName", out var an) ? an.GetString() ?? "" : "";

                            if (!string.IsNullOrWhiteSpace(plain) || !string.IsNullOrWhiteSpace(synced))
                            {
                                var found = new LyricsResult
                                {
                                    Success = true,
                                    PlainLyrics = !string.IsNullOrWhiteSpace(plain) ? plain : StripLrcTimecodes(synced),
                                    SyncedLyrics = synced,
                                    TrackName = trName,
                                    ArtistName = arName,
                                    Source = "LRCLIB (Búsqueda)"
                                };
                                _sessionCache[cacheKey] = found;
                                return found;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                return new LyricsResult { Success = false, Error = ex.Message };
            }

            var notFound = new LyricsResult { Success = false, Error = "No se encontraron letras disponibles." };
            _sessionCache[cacheKey] = notFound;
            return notFound;
        }

        private static LyricsResult? ParseLyricsJson(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string plain = root.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                string synced = root.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                string trName = root.TryGetProperty("trackName", out var tn) ? tn.GetString() ?? "" : "";
                string arName = root.TryGetProperty("artistName", out var an) ? an.GetString() ?? "" : "";

                if (!string.IsNullOrWhiteSpace(plain) || !string.IsNullOrWhiteSpace(synced))
                {
                    return new LyricsResult
                    {
                        Success = true,
                        PlainLyrics = !string.IsNullOrWhiteSpace(plain) ? plain : StripLrcTimecodes(synced),
                        SyncedLyrics = synced,
                        TrackName = trName,
                        ArtistName = arName,
                        Source = "LRCLIB (Exacto)"
                    };
                }
            }
            catch { }

            return null;
        }

        private static string CleanQuery(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            return System.Text.RegularExpressions.Regex.Replace(raw, @"\s*[\(\[](?:feat|ft|with|prod\.)[^\)\]]+[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }

        private static string StripLrcTimecodes(string lrc)
        {
            if (string.IsNullOrWhiteSpace(lrc)) return string.Empty;
            return System.Text.RegularExpressions.Regex.Replace(lrc, @"\[\d{2}:\d{2}\.\d{2,3}\]", "").Trim();
        }
    }
}
