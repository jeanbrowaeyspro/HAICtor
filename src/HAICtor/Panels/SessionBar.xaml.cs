using System.Windows.Controls;

namespace HAICtor.Panels;

/// <summary>
/// Barre sous le terminal de la session affichée : mode de permission, modèle, effort, jauge de contexte et
/// bouton Compacter. Contexte de données : <see cref="HAICtor.Core.Sessions.SessionBarViewModel"/>.
/// </summary>
public partial class SessionBar : UserControl
{
    public SessionBar() => InitializeComponent();
}
