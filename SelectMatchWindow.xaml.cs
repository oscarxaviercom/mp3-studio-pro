using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MP3StudioPro.Services;

namespace MP3StudioPro
{
    public partial class SelectMatchWindow : Window
    {
        public MusicCandidate? SelectedCandidate { get; private set; }
        public MusicMatchResult? Result { get; private set; }

        public SelectMatchWindow(string initialTitle, string? initialArtist = null, List<MusicCandidate>? preloadedCandidates = null, bool coverOnly = false)
        {
            InitializeComponent();

            if (coverOnly)
            {
                Title = "Buscar Carátula — Seleccionar Portada HD";
                TxtHeaderIcon.Text = "🖼️";
                TxtHeaderTitle.Text = "Elegir Nueva Carátula en Alta Resolución";
                TxtHeaderSub.Text = "Solo se actualizará la carátula del MP3; tus metadatos actuales no se modificarán.";
                BtnConfirm.Content = "✓ Aplicar Solo Carátula";
            }

            string query = !string.IsNullOrWhiteSpace(initialArtist)
                ? $"{initialArtist} {initialTitle}".Trim()
                : (initialTitle ?? "").Trim();

            TxtSearchQuery.Text = query;

            if (preloadedCandidates != null && preloadedCandidates.Count > 0)
            {
                DisplayCandidates(preloadedCandidates);
            }
            else if (!string.IsNullOrWhiteSpace(query))
            {
                Loaded += async (s, e) => await ExecuteSearchAsync(query);
            }
        }

        private void DisplayCandidates(List<MusicCandidate> candidates)
        {
            LstCandidates.ItemsSource = candidates;
            bool hasItems = candidates.Count > 0;
            PanelEmpty.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            TxtResultCount.Text = hasItems 
                ? $"Se encontraron {candidates.Count} opciones. Elige una para aplicar." 
                : "No se encontraron opciones coincidentes.";

            if (hasItems)
            {
                LstCandidates.SelectedIndex = 0;
            }
        }

        private async Task ExecuteSearchAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return;

            ProgLoading.Visibility = Visibility.Visible;
            BtnSearch.IsEnabled = false;
            TxtResultCount.Text = "Buscando álbumes y versiones en línea...";
            PanelEmpty.Visibility = Visibility.Collapsed;

            try
            {
                var candidates = await MusicMetadataService.SearchCandidatesAsync(query, null, limit: 25);
                DisplayCandidates(candidates);
            }
            catch (Exception ex)
            {
                TxtResultCount.Text = $"Error al buscar: {ex.Message}";
                PanelEmpty.Visibility = Visibility.Visible;
            }
            finally
            {
                ProgLoading.Visibility = Visibility.Collapsed;
                BtnSearch.IsEnabled = true;
            }
        }

        private async void BtnSearch_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteSearchAsync(TxtSearchQuery.Text.Trim());
        }

        private async void TxtSearchQuery_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await ExecuteSearchAsync(TxtSearchQuery.Text.Trim());
            }
        }

        private void LstCandidates_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            BtnConfirm.IsEnabled = LstCandidates.SelectedItem is MusicCandidate;
        }

        private async void LstCandidates_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (LstCandidates.SelectedItem is MusicCandidate)
            {
                await ConfirmSelectionAsync();
            }
        }

        private async void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            await ConfirmSelectionAsync();
        }

        private async Task ConfirmSelectionAsync()
        {
            if (LstCandidates.SelectedItem is not MusicCandidate candidate) return;

            SelectedCandidate = candidate;
            ProgLoading.Visibility = Visibility.Visible;
            BtnConfirm.IsEnabled = false;
            TxtResultCount.Text = "Descargando carátula en alta resolución...";

            try
            {
                Result = await MusicMetadataService.CandidateToMatchResultAsync(candidate);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al obtener la carátula de la opción seleccionada:\n{ex.Message}", "Aviso", MessageBoxButton.OK, MessageBoxImage.Warning);
                DialogResult = true;
                Close();
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
