using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HAICtor.Chat;

/// <summary>
/// Parcours du fil virtualisé, commun à la recherche (<see cref="ChatSearchHighlighter"/>) et à la sélection
/// (<see cref="ThreadSelection"/>) : conteneurs réalisés dans l'ordre, textes marqués qu'ils affichent.
/// </summary>
internal static class ThreadLayout
{
    /// <summary>Panneau virtualisé qui porte les conteneurs du fil, null avant la mise en page.</summary>
    public static VirtualizingStackPanel? Panel(ItemsControl thread) =>
        Descendants(thread).OfType<VirtualizingStackPanel>().FirstOrDefault();

    /// <summary>Conteneurs réalisés et visibles du fil, dans l'ordre.</summary>
    public static IEnumerable<FrameworkElement> Containers(ItemsControl thread)
    {
        if (Panel(thread) is not { } panel)
            yield break;
        foreach (UIElement child in panel.Children)
            if (child is FrameworkElement { Visibility: Visibility.Visible } container)
                yield return container;
    }

    /// <summary>Partie visible du contenu de la barre de défilement, null avant la mise en page.</summary>
    public static FrameworkElement? Viewport(ScrollViewer? scroller) =>
        scroller?.Template?.FindName("PART_ScrollContentPresenter", scroller) is FrameworkElement { ActualHeight: > 0 } presenter
            ? presenter
            : null;

    /// <summary>Éléments marqués sous <paramref name="root"/> : les parties masquées (repliées) sont sautées.</summary>
    public static IEnumerable<FrameworkElement> Marked(DependencyObject root, Func<FrameworkElement, bool> isMarked)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(root, i) is not UIElement { Visibility: Visibility.Visible } child)
                continue;
            if (child is FrameworkElement element && isMarked(element))
            {
                yield return element;
                continue;
            }
            foreach (var descendant in Marked(child, isMarked))
                yield return descendant;
        }
    }

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }
}
