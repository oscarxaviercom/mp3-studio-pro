using System;
using System.Linq;
using System.Windows;

namespace MP3StudioPro.Services
{
    public static class LocalizationService
    {
        private static ResourceDictionary? _currentLanguageDict;
        public static string CurrentLanguage { get; private set; } = "es";

        public static void ApplyLanguage(string langCode)
        {
            string normalized = (langCode ?? "es").ToLowerInvariant() switch
            {
                "en" => "en",
                "fr" => "fr",
                "pt" => "pt",
                _ => "es"
            };
            CurrentLanguage = normalized;

            var uri = new Uri($"Resources/Strings.{normalized}.xaml", UriKind.Relative);
            var newDict = new ResourceDictionary { Source = uri };

            var merged = Application.Current?.Resources?.MergedDictionaries;
            if (merged == null) return;

            if (_currentLanguageDict != null && merged.Contains(_currentLanguageDict))
            {
                merged.Remove(_currentLanguageDict);
            }
            else
            {
                var existing = merged.FirstOrDefault(d =>
                    d.Source != null && d.Source.OriginalString.Contains("Resources/Strings.", StringComparison.OrdinalIgnoreCase));
                if (existing != null) merged.Remove(existing);
            }

            merged.Add(newDict);
            _currentLanguageDict = newDict;
        }

        public static string Get(string key, string? fallback = null)
        {
            if (Application.Current?.TryFindResource(key) is string str)
                return str;
            return fallback ?? key;
        }

        public static string Format(string key, params object[] args)
        {
            string fmt = Get(key);
            try { return string.Format(fmt, args); }
            catch { return fmt; }
        }
    }
}
