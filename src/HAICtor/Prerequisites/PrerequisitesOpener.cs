using System.Windows;
using System.Windows.Interop;
using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Dialogs;

namespace HAICtor.Prerequisites;

/// <summary>
/// Fenêtre des prérequis de la fenêtre principale : une seule à la fois, non modale, vérification au démarrage, et
/// mises à jour trouvées signalées par l'entrée de menu <paramref name="updatesItem"/>.
/// </summary>
/// <param name="freeAgent">Libère un agent avant son installation ou sa mise à jour.</param>
/// <param name="notify">Notification Windows (titre, message) de la fin d'une installation dont la fenêtre est fermée.</param>
internal sealed class PrerequisitesOpener(AppSettings settings, AppPaths paths, Window owner, UIElement updatesItem,
    Func<Core.Model.SessionProvider, Task<UpdateClearance>> freeAgent, Action<string, string> notify)
{
    /// <summary>Fenêtre des prérequis ouverte, une seule à la fois.</summary>
    private HaictorDialog? _window;

    /// <summary>Modèle de la fenêtre ouverte, gardé après sa fermeture tant que son installation n'est pas finie.</summary>
    private PrerequisitesViewModel? _model;

    /// <summary>Prérequis détectés au démarrage avec des mises à jour, montrés par l'entrée de menu.</summary>
    private PrerequisitesViewModel? _startupModel;

    /// <summary>
    /// Ouvre la fenêtre des prérequis (non modale), ou ramène au premier plan celle déjà ouverte. Rouverte pendant une
    /// installation lancée avant sa fermeture, elle en montre l'avancement.
    /// </summary>
    public HaictorDialog Show(PrerequisitesViewModel? model = null)
    {
        updatesItem.Visibility = Visibility.Collapsed;
        _startupModel = null;
        if (_window is { } open)
        {
            Reopen(open);
            return open;
        }

        var detectOnOpen = false;
        if (_model is { IsInstalling: true } running)
            model = running;
        else if (model is null)
        {
            model = PrerequisitesViewModel.CreateDefault(freeAgent);
            detectOnOpen = true;
        }
        if (model != _model)
        {
            _model = model;
            model.InstallFinished += OnInstallFinished;
        }

        var window = PrerequisitesDialog.Create(settings, paths, model, detectOnOpen, owner);
        window.Closed += (_, _) =>
        {
            _window = null;
            if (!model.IsInstalling)
                Forget(model);
        };
        _window = window;
        window.Show();
        return window;
    }

    /// <summary>Mises à jour trouvées au démarrage (entrée de menu "Mises à jour disponibles").</summary>
    public void ShowStartupUpdates() => Show(_startupModel);

    /// <summary>
    /// Fenêtre réactivée si un dialogue modal (Paramètres) l'a désactivée, puis ramenée au premier plan.
    /// </summary>
    private static void Reopen(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero && !NativeMethods.IsWindowEnabled(handle))
            NativeMethods.EnableWindow(handle, true);
        window.BringToFront();
    }

    /// <summary>Fin d'une installation dont la fenêtre a été fermée : notification de réussite ou d'échec.</summary>
    private void OnInstallFinished(object? sender, EventArgs e)
    {
        if (_window is not null || sender is not PrerequisitesViewModel model)
            return;
        notify(Localizer.Instance["Prerequisites"], model.InstallSummary);
        Forget(model);
    }

    private void Forget(PrerequisitesViewModel model)
    {
        model.InstallFinished -= OnInstallFinished;
        if (_model == model)
            _model = null;
    }

    /// <summary>
    /// Au démarrage, en arrière-plan : au premier lancement l'écran s'ouvre si un prérequis manque ;
    /// ensuite, une mise à jour disponible est seulement signalée dans le menu, jamais installée sans accord.
    /// </summary>
    public async Task CheckAtStartupAsync(PrerequisitesViewModel? model = null)
    {
        var firstLaunch = !settings.PrerequisitesOffered;
        if (!firstLaunch && !settings.CheckPrerequisiteUpdatesAtStartup)
            return;
        model ??= PrerequisitesViewModel.CreateDefault(freeAgent);
        await model.DetectAsync(settings.CheckPrerequisiteUpdatesAtStartup);
        if (firstLaunch)
        {
            settings.PrerequisitesOffered = true;
            settings.Save(paths);
            if (model.HasMissing && owner.IsVisible)
            {
                Show(model);
                return;
            }
        }
        if (model.UpdateCount > 0)
        {
            _startupModel = model;
            updatesItem.Visibility = Visibility.Visible;
        }
    }
}
