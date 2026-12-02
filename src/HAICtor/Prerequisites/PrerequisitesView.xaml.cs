using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Dialogs;

namespace HAICtor.Prerequisites;

/// <summary>Contenu de l'écran des prérequis : une ligne par outil, installation et sortie de winget.</summary>
public partial class PrerequisitesView : UserControl
{
    private readonly PrerequisitesViewModel _model;
    private readonly AppSettings _settings;
    private readonly AppPaths _paths;

    public PrerequisitesView(PrerequisitesViewModel model, AppSettings settings, AppPaths paths)
    {
        _model = model;
        _settings = settings;
        _paths = paths;
        InitializeComponent();
        DataContext = model;
        CheckAtStartupBox.IsChecked = settings.CheckPrerequisiteUpdatesAtStartup;
    }

    private async void OnInstallClick(object sender, RoutedEventArgs e) => await _model.InstallSelectedAsync();

    private async void OnCheckClick(object sender, RoutedEventArgs e) => await _model.DetectAsync();

    private void OnCheckAtStartupClick(object sender, RoutedEventArgs e)
    {
        _settings.CheckPrerequisiteUpdatesAtStartup = CheckAtStartupBox.IsChecked == true;
        _settings.Save(_paths);
    }

    private void OnOutputChanged(object sender, TextChangedEventArgs e) => OutputBox.ScrollToEnd();
}

/// <summary>Fenêtre des prérequis, non modale : HAICtor reste utilisable pendant une installation.</summary>
public static class PrerequisitesDialog
{
    /// <summary>
    /// Construit la fenêtre sur le modèle donné ; <paramref name="detectOnOpen"/> lance la détection à l'ouverture
    /// (un modèle déjà détecté au démarrage, ou dont l'installation est en cours, est affiché tel quel). Le titre
    /// suit l'avancement de l'installation. La fermer n'interrompt pas une installation en cours.
    /// </summary>
    public static HaictorDialog Create(AppSettings settings, AppPaths paths, PrerequisitesViewModel model, bool detectOnOpen = false, Window? owner = null)
    {
        var view = new PrerequisitesView(model, settings, paths);
        var dialog = new HaictorDialog(model.WindowTitle, view, [new DialogButton("Close", IsCancel: true)])
        {
            // Réductible, avec son bouton dans la barre des tâches : une fenêtre possédée réduite sans bouton se
            // range en petite barre de titre au bas de l'écran, difficile à retrouver.
            ResizeMode = ResizeMode.CanMinimize,
            ShowInTaskbar = true,
        };
        dialog.SetBinding(Window.TitleProperty, new Binding(nameof(PrerequisitesViewModel.WindowTitle)) { Source = model, Mode = BindingMode.OneWay });
        if (owner is { IsVisible: true } && owner != dialog)
        {
            dialog.Owner = owner;
            dialog.Icon = owner.Icon;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        if (detectOnOpen)
            dialog.Loaded += async (_, _) => await model.DetectAsync();
        return dialog;
    }
}
