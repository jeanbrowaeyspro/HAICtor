using System.Windows.Controls;
using HAICtor.Core.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Dialogs;

namespace HAICtor.Extensions;

/// <summary>Formulaire d'ajout d'un connecteur : nom, type, adresse ou ligne de commande.</summary>
public partial class ConnectorFormView : UserControl
{
    public ConnectorFormView(ConnectorFormViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        Loaded += (_, _) => NameBox.Focus();
    }

    /// <summary>Affiche le formulaire, null si l'utilisateur annule.</summary>
    public static ConnectorForm? Ask()
    {
        var model = new ConnectorFormViewModel();
        var dialog = new HaictorDialog(Localizer.Instance["Add a connector"], new ConnectorFormView(model),
            [new DialogButton("Add", IsDefault: true, EnabledWhen: nameof(ConnectorFormViewModel.IsValid)), DialogButton.Cancel]);
        return dialog.ShowModal() == 0 ? model.ToForm() : null;
    }
}
