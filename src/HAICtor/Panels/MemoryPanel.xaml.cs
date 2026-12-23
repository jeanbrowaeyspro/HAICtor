using System.Windows;
using HAICtor.Core.Localization;
using HAICtor.Core.Memory;
using HAICtor.Core.Providers.Common;
using HAICtor.Core.Transcripts;
using HAICtor.Dialogs;

namespace HAICtor.Panels;

/// <summary>
/// Onglet "Mémoire" : CLAUDE.md et mémoire du projet de la session affichée, en arbre de titres ; sert aussi à la
/// fenêtre du CLAUDE.md global. La logique est dans <see cref="MemoryViewModel"/>.
/// </summary>
public partial class MemoryPanel : SessionPanel
{
    public MemoryPanel() => InitializeComponent();

    protected override FrameworkElement NoSessionView => NoSessionText;

    protected override FrameworkElement SessionView => MemoryView;

    /// <summary>Fichiers affichés ; aucune session en cours : null.</summary>
    public MemoryViewModel? Model
    {
        get => (MemoryViewModel?)SessionModel;
        set => SessionModel = value;
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (Model is not null)
            Model.Selected = e.NewValue as MemoryNode;
    }

    /// <summary>Fenêtre du CLAUDE.md global de l'utilisateur, redimensionnable ; la vue est libérée à sa fermeture.</summary>
    internal static HaictorDialog CreateGlobalDialog(MemoryViewModel model)
    {
        var panel = new MemoryPanel { Model = model };
        var dialog = new HaictorDialog($"HAICtor - {Localizer.Instance["Global CLAUDE.md"]}", panel, [new DialogButton("Close", IsDefault: true, IsCancel: true)])
        {
            SizeToContent = SizeToContent.Manual,
            ResizeMode = ResizeMode.CanResize,
            MaxWidth = double.PositiveInfinity,
            Width = 640,
            Height = 600,
        };
        dialog.Closed += (_, _) =>
        {
            panel.Model = null;
            model.Dispose();
        };
        return dialog;
    }

    /// <summary>Ouvre, sans bloquer la fenêtre principale, la vue des consignes globales : source commune et CLAUDE.md du dossier de config de Claude Code.</summary>
    public static void ShowGlobal(CommonSource source) =>
        CreateGlobalDialog(new MemoryViewModel(MemoryScope.ForUser(TranscriptLocator.ConfigDirectory(), source), ShellLauncher.Open)).Show();
}
