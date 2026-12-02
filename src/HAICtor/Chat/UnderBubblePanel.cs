using System.Windows;
using System.Windows.Controls;

namespace HAICtor.Chat;

/// <summary>
/// Ligne sous une bulle alignée à droite : le premier enfant (l'heure) part du bord gauche de la bulle, le second
/// (les actions) est calé à droite. L'heure se décale à gauche si les actions visibles la recouvriraient, et à
/// droite si elle dépasse la bulle. Trop étroite pour les deux côte à côte, la ligne met les actions sous l'heure.
/// </summary>
public sealed class UnderBubblePanel : Panel
{
    public static readonly DependencyProperty BubbleWidthProperty = DependencyProperty.Register(
        nameof(BubbleWidth), typeof(double), typeof(UnderBubblePanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>Largeur de la bulle au-dessus.</summary>
    public double BubbleWidth
    {
        get => (double)GetValue(BubbleWidthProperty);
        set => SetValue(BubbleWidthProperty, value);
    }

    public static readonly DependencyProperty ActionsVisibilityProperty = DependencyProperty.Register(
        nameof(ActionsVisibility), typeof(Visibility), typeof(UnderBubblePanel),
        new FrameworkPropertyMetadata(Visibility.Visible, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Visibilité des actions, liée pour replacer l'heure quand elles apparaissent ou disparaissent.</summary>
    public Visibility ActionsVisibility
    {
        get => (Visibility)GetValue(ActionsVisibilityProperty);
        set => SetValue(ActionsVisibilityProperty, value);
    }

    private const double Gap = 10;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren)
            child.Measure(availableSize);
        var (time, actions) = Parts();
        var timeSize = time?.DesiredSize ?? default;
        var actionsSize = actions?.DesiredSize ?? default;
        var width = actions != null && ActionsVisibility == Visibility.Visible ? timeSize.Width + Gap + actionsSize.Width : timeSize.Width;
        return Stacked(availableSize.Width, timeSize, actionsSize)
            ? new Size(Math.Max(timeSize.Width, actionsSize.Width), timeSize.Height + actionsSize.Height)
            : new Size(width, Math.Max(timeSize.Height, actionsSize.Height));
    }

    private (UIElement? Time, UIElement? Actions) Parts() =>
        (InternalChildren.Count > 0 ? InternalChildren[0] : null, InternalChildren.Count > 1 ? InternalChildren[1] : null);

    private static bool Stacked(double width, Size time, Size actions) =>
        time.Width > 0 && actions.Width > 0 && time.Width + Gap + actions.Width > width;

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (time, actions) = Parts();
        var timeSize = time?.DesiredSize ?? default;
        var actionsSize = actions?.DesiredSize ?? default;
        var stacked = Stacked(finalSize.Width, timeSize, actionsSize);
        var actionsLeft = finalSize.Width - actionsSize.Width;
        actions?.Arrange(new Rect(actionsLeft, stacked ? timeSize.Height : 0, actionsSize.Width,
            stacked ? actionsSize.Height : finalSize.Height));
        var x = Math.Min(finalSize.Width - BubbleWidth, finalSize.Width - timeSize.Width);
        if (!stacked && actions != null && ActionsVisibility == Visibility.Visible)
            x = Math.Min(x, actionsLeft - Gap - timeSize.Width);
        time?.Arrange(new Rect(Math.Max(0, x), 0, timeSize.Width, stacked ? timeSize.Height : finalSize.Height));
        return finalSize;
    }
}
