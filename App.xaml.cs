using System.Configuration;
using System.Data;
using System.Windows;

namespace MP3StudioPro;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = MP3StudioPro.Services.SettingsService.Load();
        MP3StudioPro.Services.LocalizationService.ApplyLanguage(settings.Language);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"Se produjo un error inesperado en MP3 Studio Pro:\n\n{args.Exception.Message}",
                "MP3 Studio Pro",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
        };

        // Forzar estándar universal ID3v2.3 para compatibilidad absoluta con el Explorador de Windows,
        // Groove Music, reproductores multimedia y equipos de coche.
        TagLib.Id3v2.Tag.DefaultVersion = 3;
        TagLib.Id3v2.Tag.ForceDefaultVersion = true;
    }
}

