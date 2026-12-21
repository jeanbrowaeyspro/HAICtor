using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HAICtor.Sidebar;

/// <summary>
/// Défilement de l'arborescence pendant un glisser-déposer : la souris dans les 24 pixels du bord haut ou bas lance
/// un pas toutes les 50 ms. Le défilement s'arrête au centre, à la sortie de l'arbre et à la fin du glisser.
/// </summary>
internal sealed class DragScroller
{
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(50);
    private const double Margin = 24;
    private const double Step = 12;

    private readonly TreeView _tree;
    private readonly DispatcherTimer _timer;
    private Point _point;

    public DragScroller(TreeView tree)
    {
        _tree = tree;
        _timer = new DispatcherTimer(Period, DispatcherPriority.Input, OnTick, tree.Dispatcher) { IsEnabled = false };
    }

    /// <summary>Vrai tant que la souris est dans une zone de bord pendant le glisser.</summary>
    public bool IsEnabled => _timer.IsEnabled;

    /// <summary>Position de la souris pendant le glisser, dans les coordonnées de l'arbre.</summary>
    public void Track(Point point)
    {
        _point = point;
        _timer.IsEnabled = Direction(point.Y, _tree.ActualHeight) != 0;
    }

    /// <summary>Arrête le défilement, au centre de l'arbre, à sa sortie et à la fin du glisser.</summary>
    public void Stop() => _timer.Stop();

    /// <summary>Un pas de défilement, vrai si la souris est dans une zone de bord et que la barre existe.</summary>
    internal bool ScrollOnce()
    {
        var direction = Direction(_point.Y, _tree.ActualHeight);
        if (direction == 0 || Scroller is not { } scroller)
            return false;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + direction * Step);
        _tree.UpdateLayout();
        return true;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!ScrollOnce())
            Stop();
    }

    internal ScrollViewer? Scroller => global::HAICtor.Chat.ThreadLayout.Descendants(_tree).OfType<ScrollViewer>().FirstOrDefault();

    private static int Direction(double y, double height) =>
        height <= 0 ? 0 : y < Margin ? -1 : y > height - Margin ? 1 : 0;
}
