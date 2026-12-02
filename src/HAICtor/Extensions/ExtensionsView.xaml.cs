using System.Diagnostics;
using System.Windows.Controls;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Extensions;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Transcripts;
using HAICtor.Dialogs;

namespace HAICtor.Extensions;

/// <summary>Onglet Extensions des Paramètres : plugins, skills et connecteurs de Claude Code.</summary>
public partial class ExtensionsView : UserControl
{
    private readonly ExtensionsViewModel _model;

    public ExtensionsView(ExtensionsViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
    }

    /// <summary>Onglet affiché : lit les listes la première fois.</summary>
    public void Activate() => _model.ActivateAsync().Forget();

    /// <summary>Modèle relié au Claude Code installé, aux dialogues de HAICtor et au programme associé de Windows.</summary>
    public static ExtensionsViewModel CreateModel()
    {
        var tools = ExternalTools.Shared;
        return new ExtensionsViewModel(new ClaudeExtensions(tools.Runner, tools.Claude, tools.PathVariable),
            new WpfDialogs(), ConnectorFormView.Ask, ShellLauncher.Open, TranscriptLocator.ConfigDirectory());
    }
}
