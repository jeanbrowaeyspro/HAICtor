using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.ViewModels;

namespace HAICtor.Panels;

/// <summary>
/// Onglet de la session affichée : un texte "aucune session" ou la vue de la session. Les onglets dont le modèle ne
/// travaille que tant qu'il est affiché (<see cref="IShownModel"/>) passent par <see cref="SessionModel"/>.
/// </summary>
public abstract class SessionPanel : UserControl
{
    private IShownModel? _model;

    /// <summary>Texte affiché quand aucune session n'est en cours.</summary>
    protected abstract FrameworkElement NoSessionView { get; }

    /// <summary>Vue de la session affichée.</summary>
    protected abstract FrameworkElement SessionView { get; }

    /// <summary>Modèle de la session affichée ; l'ancien n'est plus affiché, le nouveau l'est. Aucune session : null.</summary>
    protected IShownModel? SessionModel
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value))
                return;
            if (_model is not null)
                _model.IsShown = false;
            _model = value;
            DataContext = value;
            ShowSession(value is not null);
            if (value is not null)
                value.IsShown = true;
        }
    }

    /// <summary>Montre la vue de la session, ou le texte "aucune session".</summary>
    protected void ShowSession(bool hasSession)
    {
        NoSessionView.Visibility = hasSession ? Visibility.Collapsed : Visibility.Visible;
        SessionView.Visibility = hasSession ? Visibility.Visible : Visibility.Collapsed;
    }
}
