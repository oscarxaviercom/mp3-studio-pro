using System;
using System.Windows;
using System.Windows.Controls;
using MP3StudioPro.Services;

namespace MP3StudioPro
{
    public partial class ConvertAudioWindow : Window
    {
        public string SelectedFormat { get; private set; } = "mp3";
        public int SelectedBitrateKbps { get; private set; } = 192;
        public bool NormalizeDuringConvert { get; private set; }
        public bool ReplaceOriginal { get; private set; } = true;

        private readonly int _defaultBitrate;

        public ConvertAudioWindow(int selectedCount, int defaultBitrateKbps, double targetLufs = -14.0)
        {
            InitializeComponent();
            _defaultBitrate = defaultBitrateKbps > 0 ? defaultBitrateKbps : 192;

            TxtSubtitle.Text = LocalizationService.Format("Str_ConvSubtitleFmt", selectedCount);
            ChkNormalize.Content = $"{LocalizationService.Get("Str_ConvNormalizeChk")} ({targetLufs:F1} LUFS)";

            string defaultFmt = (SettingsService.Current.DefaultConvertFormat ?? "mp3").Trim().TrimStart('.').ToLowerInvariant();
            int fmtIdx = 0;
            for (int i = 0; i < CmbFormat.Items.Count; i++)
            {
                if (CmbFormat.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), defaultFmt, StringComparison.OrdinalIgnoreCase))
                {
                    fmtIdx = i;
                    break;
                }
            }
            CmbFormat.SelectedIndex = fmtIdx;
            UpdateBitrateOptions();
        }

        private void CmbFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbBitrate == null) return;
            UpdateBitrateOptions();
        }

        private void UpdateBitrateOptions()
        {
            string fmt = (CmbFormat.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "mp3";
            SelectedFormat = fmt;
            CmbBitrate.Items.Clear();

            switch (fmt)
            {
                case "flac":
                    CmbBitrate.Items.Add(new ComboBoxItem { Content = "Lossless (16-bit PCM)", Tag = 0 });
                    CmbBitrate.SelectedIndex = 0;
                    CmbBitrate.IsEnabled = false;
                    TxtFormatHint.Text = LocalizationService.Get("Str_ConvHintFlac");
                    break;

                case "opus":
                    CmbBitrate.IsEnabled = true;
                    foreach (int br in new[] { 96, 128, 160, 192, 256 })
                    {
                        CmbBitrate.Items.Add(new ComboBoxItem { Content = $"{br} kbps", Tag = br });
                    }
                    SelectClosestBitrate(160);
                    TxtFormatHint.Text = LocalizationService.Get("Str_ConvHintOpus");
                    break;

                case "m4a":
                case "aac":
                    CmbBitrate.IsEnabled = true;
                    foreach (int br in new[] { 128, 160, 192, 256, 320 })
                    {
                        CmbBitrate.Items.Add(new ComboBoxItem { Content = $"{br} kbps", Tag = br });
                    }
                    SelectClosestBitrate(_defaultBitrate);
                    TxtFormatHint.Text = fmt == "aac"
                        ? LocalizationService.Get("Str_ConvHintAacRaw")
                        : LocalizationService.Get("Str_ConvHintM4a");
                    break;

                default:
                    CmbBitrate.IsEnabled = true;
                    foreach (int br in new[] { 128, 160, 192, 256, 320 })
                    {
                        CmbBitrate.Items.Add(new ComboBoxItem { Content = $"{br} kbps", Tag = br });
                    }
                    SelectClosestBitrate(_defaultBitrate);
                    TxtFormatHint.Text = LocalizationService.Get("Str_ConvHintMp3");
                    break;
            }
        }

        private void SelectClosestBitrate(int preferred)
        {
            int bestIdx = 0;
            for (int i = 0; i < CmbBitrate.Items.Count; i++)
            {
                if (CmbBitrate.Items[i] is ComboBoxItem item && item.Tag is int br && br == preferred)
                {
                    bestIdx = i;
                    break;
                }
            }
            if (CmbBitrate.Items.Count > 0)
            {
                CmbBitrate.SelectedIndex = bestIdx;
            }
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            SelectedFormat = (CmbFormat.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "mp3";
            SelectedBitrateKbps = (CmbBitrate.SelectedItem as ComboBoxItem)?.Tag is int br ? br : 192;
            NormalizeDuringConvert = ChkNormalize.IsChecked == true;
            ReplaceOriginal = ChkReplaceOriginal.IsChecked == true;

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
