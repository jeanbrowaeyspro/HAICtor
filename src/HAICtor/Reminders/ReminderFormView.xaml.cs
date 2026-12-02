using System.Windows.Controls;
using HAICtor.Core.Localization;
using HAICtor.Core.Reminders;
using HAICtor.Dialogs;

namespace HAICtor.Reminders;

/// <summary>Formulaire d'un rappel : texte, répétition, bornes, son, aperçu des prochaines échéances.</summary>
public partial class ReminderFormView : UserControl
{
    public ReminderFormView(ReminderFormViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        Loaded += (_, _) => TextBox.Focus();
    }

    /// <summary>Dialogue du formulaire, Enregistrer actif seulement si la saisie est correcte.</summary>
    public static HaictorDialog CreateDialog(ReminderFormViewModel model, bool isNew) =>
        new(Localizer.Instance[isNew ? "New reminder" : "Edit the reminder"], new ReminderFormView(model),
            [new DialogButton("Save", IsDefault: true, EnabledWhen: nameof(ReminderFormViewModel.IsValid)), DialogButton.Cancel]);

    /// <summary>Affiche le formulaire, vrai si l'utilisateur enregistre.</summary>
    public static bool Edit(ReminderFormViewModel model) => CreateDialog(model, model.IsNew).ShowModal() == 0;
}
