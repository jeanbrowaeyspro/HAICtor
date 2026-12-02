using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HAICtor.Chat;

/// <summary>
/// Texte Markdown affiché en lecture seule (<see cref="MarkdownRenderer"/>), sélectionnable et copiable, sans cadre
/// ni barre de défilement : la molette fait défiler la conversation qui le contient.
/// </summary>
public sealed class MarkdownViewer : RichTextBox
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownViewer), new PropertyMetadata("", (d, _) => ((MarkdownViewer)d).Render()));

    /// <summary>Gabarit réduit à la zone de texte : ni bordure, ni fond, ni soulignement de focus du thème.</summary>
    private static readonly ControlTemplate BareTemplate = CreateTemplate();

    public MarkdownViewer()
    {
        Template = BareTemplate;
        IsReadOnly = true;
        IsDocumentEnabled = true;
        IsReadOnlyCaretVisible = false;
        IsUndoEnabled = false;
        FocusVisualStyle = null;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        MinHeight = 0;
        Render();
    }

    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    private void Render() => Document = MarkdownRenderer.Render(Markdown ?? "", FontSize);

    /// <summary>Titres et code sont dimensionnés d'après le texte courant : nouvelle taille, nouveau rendu.</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontSizeProperty)
            Render();
    }

    /// <summary>La molette fait défiler la conversation et non la zone de texte, qui n'a pas de barre.</summary>
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (e.Handled || VisualTreeHelper.GetParent(this) is not UIElement parent)
            return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
    }

    private static ControlTemplate CreateTemplate()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        host.SetValue(FocusVisualStyleProperty, null);
        var template = new ControlTemplate(typeof(RichTextBox)) { VisualTree = host };
        template.Seal();
        return template;
    }
}
