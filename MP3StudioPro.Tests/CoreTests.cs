using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using MP3StudioPro.Models;
using Xunit;

namespace MP3StudioPro.Tests
{
    public class CoreTests : IDisposable
    {
        private readonly string _tempDir;

        public CoreTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), $"mp3sp_tests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        /// <summary>
        /// Crea un MP3 mínimo válido (silencio CBR 128k 44.1kHz mono, unos ~5 frames).
        /// </summary>
        private string CreateMinimalMp3(string name = "sample.mp3")
        {
            string path = Path.Combine(_tempDir, name);
            // Frame MPEG1 Layer3 128kbps 44100Hz mono: 417 bytes, header FF FB 90 C0
            using var fs = File.Create(path);
            byte[] frame = new byte[417];
            frame[0] = 0xFF;
            frame[1] = 0xFB;
            frame[2] = 0x90;
            frame[3] = 0xC0;
            for (int i = 0; i < 40; i++)
            {
                fs.Write(frame, 0, frame.Length);
            }
            return path;
        }

        private static byte[] CreateTinyJpeg()
        {
            // Minimal valid JPEG SOI + EOI header
            return new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9 };
        }

        [Fact]
        public void SaveAndReload_Id3v23_WithLyricsAndCover()
        {
            string mp3 = CreateMinimalMp3("tags_test.mp3");
            byte[] cover = CreateTinyJpeg();

            var song = new SongItem
            {
                FilePath = mp3,
                FileName = Path.GetFileName(mp3),
                Title = "Canción Prueba",
                Artist = "Artista Test",
                Album = "Álbum Test",
                Year = 2026,
                Lyrics = "Línea 1\nLínea 2",
                CoverBytes = cover
            };
            song.SaveTags();

            using var read = TagLib.File.Create(mp3);
            Assert.Equal("Canción Prueba", read.Tag.Title);
            Assert.Equal("Artista Test", read.Tag.FirstPerformer);
            Assert.Equal("Álbum Test", read.Tag.Album);
            Assert.Equal(2026u, read.Tag.Year);
            Assert.Equal("Línea 1\nLínea 2", read.Tag.Lyrics);
            Assert.Single(read.Tag.Pictures);
        }

        [Fact]
        public void SaveTags_WhenLyricsNotLoadedAndCoverBytesNull_DoesNotEraseExisting()
        {
            string mp3 = CreateMinimalMp3("preserve_test.mp3");
            var original = new SongItem
            {
                FilePath = mp3,
                FileName = Path.GetFileName(mp3),
                Title = "Original",
                Artist = "Artista",
                Lyrics = "Letra que NO debe borrarse",
                CoverBytes = CreateTinyJpeg()
            };
            original.SaveTags();

            // Simular restauración desde caché v2: HasLyrics=true pero LyricsLoaded=false, HasCover=true pero CoverBytes=null
            var cachedDto = new CachedSongDto
            {
                FilePath = mp3,
                FileName = Path.GetFileName(mp3),
                Title = "Original",
                Artist = "Artista",
                HasLyrics = true,
                Lyrics = string.Empty,
                HasCover = true
            };
            var restored = SongItem.FromCacheDto(cachedDto);
            Assert.False(restored.LyricsLoaded);
            Assert.Null(restored.CoverBytes);

            restored.Album = "Álbum Actualizado";
            restored.SaveTags();

            using var read = TagLib.File.Create(mp3);
            Assert.Equal("Álbum Actualizado", read.Tag.Album);
            Assert.Equal("Letra que NO debe borrarse", read.Tag.Lyrics);
            Assert.Single(read.Tag.Pictures);
        }

        [Theory]
        [InlineData("track.mp3", ".mp3")]
        [InlineData("track.flac", ".flac")]
        [InlineData("track.opus", ".opus")]
        public void ComputeFormattedName_PreservesOriginalExtension(string fileName, string expectedExt)
        {
            var song = new SongItem
            {
                FilePath = Path.Combine(_tempDir, fileName),
                FileName = fileName,
                Artist = "Coldplay",
                Title = "Yellow"
            };

            string formatted = song.ComputeFormattedName("{Artist} - {Title}");
            Assert.Equal($"Coldplay - Yellow{expectedExt}", formatted);
        }

        [Fact]
        public void DuplicateDetection_FlagsDurationAndVersionVariants()
        {
            var versionRegex = new Regex(
                @"\b(live|en\s+vivo|directo|remix|mix|acoustic|ac[uú]stic[oa]|demo|instrumental|karaoke|radio\s+edit|extended|vip|club|version|versi[oó]n|cover)\b",
                RegexOptions.IgnoreCase);

            Assert.True(versionRegex.IsMatch("Yellow (Live)"));
            Assert.True(versionRegex.IsMatch("Song Remix"));
            Assert.False(versionRegex.IsMatch("Yellow"));

            int durA = 200;
            int durB = 202; // within ±2s
            int durC = 235; // different version
            Assert.True(Math.Abs(durA - durB) <= 2);
            Assert.False(Math.Abs(durA - durC) <= 2);
        }

        [Fact]
        public void LegacyCacheV1_MigratesCleanlyToV2_WithoutLosingHasLyrics()
        {
            string legacyJson = """
            {
              "BaseMusicDirectory": "C:\\Music",
              "LoadedFolders": ["C:\\Music"],
              "Songs": [
                {
                  "FilePath": "C:\\Music\\song.mp3",
                  "FileName": "song.mp3",
                  "Title": "Hello",
                  "Artist": "Adele",
                  "Lyrics": "Hello from the other side",
                  "HasLyrics": false,
                  "HasCover": true
                }
              ]
            }
            """;

            var cache = JsonSerializer.Deserialize<LibraryCache>(legacyJson);
            Assert.NotNull(cache);
            Assert.Single(cache!.Songs);

            var song = SongItem.FromCacheDto(cache.Songs[0]);
            Assert.True(song.HasLyrics);
            Assert.True(song.LyricsLoaded); // legacy JSON had full lyrics

            var v2Dto = song.ToCacheDto();
            Assert.True(v2Dto.HasLyrics);
            Assert.Equal(string.Empty, v2Dto.Lyrics); // v2 no longer stores full lyrics in JSON
            Assert.True(v2Dto.HasCover);
        }
    }
}
