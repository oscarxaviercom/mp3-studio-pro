using System;
using System.IO;
using System.Text.Json;

namespace MP3StudioPro.Services
{
    public class AppSettings
    {
        public string Language { get; set; } = "es";
        public string MusicLibraryPath { get; set; } = GetDefaultMusicPath();
        public bool AutoLoadLibraryOnStart { get; set; } = true;
        public string AppleMusicRegion { get; set; } = "both"; // "both", "es", "us"
        public string DefaultConvertFormat { get; set; } = "mp3"; // "mp3", "opus", "m4a", "aac", "flac"
        public int DefaultConvertBitrate { get; set; } = 192;
        public int DefaultVolumeTargetIndex { get; set; } = 0;  // 0 = -14 dB, 1 = -11 dB, 2 = -18 dB
        public bool UseLoudnormByDefault { get; set; } = true;
        public bool AutoCheckUpdates { get; set; } = true;
        public bool EnableFileWatcher { get; set; } = true;
        public string? CustomFfmpegPath { get; set; }
        public string? CustomYtDlpPath { get; set; }

        public static string GetDefaultMusicPath()
        {
            string myMusic = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (!string.IsNullOrWhiteSpace(myMusic) && Directory.Exists(myMusic))
                return myMusic;

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        }
    }

    public static class SettingsService
    {
        private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

        public static string AppDataDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MP3StudioPro");

        public static string ToolsBinDirectory =>
            Path.Combine(AppDataDirectory, "bin");

        public static string SettingsFilePath =>
            Path.Combine(AppDataDirectory, "settings.json");

        public static string LibraryCacheFilePath =>
            Path.Combine(AppDataDirectory, "library_cache.json");

        public static AppSettings Current { get; private set; } = new();

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string json = File.ReadAllText(SettingsFilePath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions);
                    if (loaded != null)
                    {
                        if (string.IsNullOrWhiteSpace(loaded.MusicLibraryPath))
                            loaded.MusicLibraryPath = AppSettings.GetDefaultMusicPath();
                        Current = loaded;
                        return Current;
                    }
                }
            }
            catch { }

            Current = new AppSettings();
            return Current;
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(AppDataDirectory);
                string json = JsonSerializer.Serialize(Current, _jsonOptions);
                File.WriteAllText(SettingsFilePath, json);
            }
            catch { }
        }

        public static bool ClearLibraryCache()
        {
            try
            {
                if (File.Exists(LibraryCacheFilePath))
                {
                    File.Delete(LibraryCacheFilePath);
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}
