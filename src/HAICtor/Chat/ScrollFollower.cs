using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace HAICtor.Chat;

/// <summary>
/// Défilement d'une liste qui s'allonge (fil du chat, onglet Commandes) : elle suit la fin tant que l'utilisateur
/// n'est pas remonté, et la molette la fait toujours défiler, même au-dessus d'un texte sélectionnable. Le bouton
/// "Aller en bas" est visible tant que le suivi est arrêté.
/// </summary>
internal sealed class ScrollFollower
{
    /// <summary>Défilement d'un cran de molette, en pixels (trois lignes).</summary>
    private const double WheelStep = 48;

    private readonly ItemsControl _list;
    private readonly string _scrollerName;
    private readonly Button _bottomButton;
    private bool _atBottom = true;

    /// <param name="scrollerName">Nom du ScrollViewer dans le gabarit de <paramref name="list"/>.</param>
    /// <param name="bottomButton">Bouton "Aller en bas" posé sur la liste.</param>
    public ScrollFollower(ItemsControl list, string scrollerName, Button bottomButton)
    {
        _list = list;
        _scrollerName = scrollerName;
        _bottomButton = bottomButton;
        bottomButton.Click += (_, _) => ResetToBottom();
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
        list.PreviewMouseWheel += OnMouseWheel;
    }

    /// <summary>La liste est en bas : elle y reste quand du contenu arrive. Sinon le bouton "Aller en bas" est visible.</summary>
    private bool AtBottom
    {
        get => _atBottom;
        set
        {
            _atBottom = value;
            _bottomButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>Barre de défilement de la liste, créée avec son gabarit.</summary>
    public ScrollViewer? Scroller => _list.Template?.FindName(_scrollerName, _list) as ScrollViewer;

    /// <summary>Retour en bas, suivi de la fin rétabli (autre contenu affiché).</summary>
    public void ResetToBottom()
    {
        AtBottom = true;
        Scroller?.ScrollToEnd();
    }

    /// <summary>Distance entre le bas de la partie visible et la fin de la liste, en pixels.</summary>
    public double DistanceFromBottom => Scroller is { } scroller ? scroller.ScrollableHeight - scroller.VerticalOffset : 0;

    /// <summary>
    /// Position de lecture d'une autre vue reprise (même contenu en tête de liste) : la liste se place à la même
    /// distance de la fin, une fois sa mise en page faite, au lieu de suivre la fin.
    /// </summary>
    public void KeepDistanceFromBottom(double distance)
    {
        AtBottom = false;
        _list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (Scroller is { } scroller)
                scroller.ScrollToVerticalOffset(Math.Max(0, scroller.ScrollableHeight - distance));
        });
    }

    /// <summary>Contenu ajouté : retour en bas si la liste y était ; défilement de l'utilisateur : position retenue.</summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer scroller || scroller.TemplatedParent != _list)
            return;
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
            AtBottom = scroller.VerticalOffset >= scroller.ScrollableHeight - 1;
        else if (AtBottom)
            scroller.ScrollToEnd();
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Scroller is not { } scroller)
            return;
        e.Handled = true;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta / 120.0 * WheelStep);
    }
}
