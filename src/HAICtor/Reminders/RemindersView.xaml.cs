using System.Windows.Controls;
using HAICtor.Core.Reminders;

namespace HAICtor.Reminders;

/// <summary>Onglet Rappels des Paramètres : liste des rappels et boutons Ajouter, Modifier, Dupliquer, Supprimer.</summary>
public partial class RemindersView : UserControl
{
    public RemindersView(RemindersViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }
}
