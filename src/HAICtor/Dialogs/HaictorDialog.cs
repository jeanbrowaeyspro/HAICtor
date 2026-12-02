using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using HAICtor.Core.Localization;

namespace HAICtor.Dialogs;

/// <summary>
/// Bouton d'un dialogue : texte (clé de traduction), rôle par défaut / annulation, et propriété booléenne du modèle
/// du contenu (son DataContext) qui l'active, null s'il est toujours actif.
/// </summary>
public sealed record DialogButton(string TextKey, bool IsDefault = false, bool IsCancel = false, string? EnabledWhen = null)
{
    public static DialogButton Ok => new("OK", IsDefault: true, IsCancel: true);
    public static DialogButton Cancel => new("Cancel", IsCancel: true);
}

/// <summary>
/// Seul type de dialogue de HAICtor (messages, questions, saisies, À propos) : suit le thème de
/// l'application, contrairement aux boîtes de message du système. Contenu et boutons paramétrables.
/// </summary>
public sealed class HaictorDialog : Window
{
    private int _result = -1;

    public HaictorDialog(string title, UIElement content, IReadOnlyList<DialogButton> buttons)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = 360;
        MaxWidth = 720;
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        var owner = Application.Current?.MainWindow;
        if (owner is not null && owner != this && owner.IsVisible)
        {
            Owner = owner;
            Icon = owner.Icon;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        var buttonBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0),
        };
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var definition = buttons[i];
            var button = new Button
            {
                Content = Localizer.Instance[definition.TextKey],
                MinWidth = 96,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = definition.IsDefault,
                IsCancel = definition.IsCancel,
            };
            if (definition.IsDefault)
                button.SetResourceReference(StyleProperty, "AccentButtonStyle");
            if (definition.EnabledWhen is { } path)
                button.SetBinding(IsEnabledProperty, new Binding(path) { Source = (content as FrameworkElement)?.DataContext });
            button.Click += (_, _) => Close(index);
            buttonBar.Children.Add(button);
        }

        var layout = new DockPanel { Margin = new Thickness(24, 20, 24, 20), LastChildFill = true };
        DockPanel.SetDock(buttonBar, Dock.Bottom);
        layout.Children.Add(buttonBar);
        layout.Children.Add(content);
        Content = layout;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close(-1);
        };
    }

    /// <summary>
    /// Fenêtre à onglets : taille fixe, celle de l'onglet le plus grand (bornée à l'écran), qui ne change plus au
    /// changement d'onglet. Redimensionnable au-delà, avec la taille mémorisée <paramref name="saved"/> reprise si elle
    /// est plus grande. Le contenu de chaque onglet suit ensuite la taille de la fenêtre (largeur et hauteur fixées
    /// dans un contenu : sa taille souhaitée pour le calcul seulement). Recentrée ensuite sur sa propriétaire, bornée à
    /// l'écran où elle se trouve.
    /// </summary>
    /// <param name="remember">Reçoit la taille de la fenêtre à sa fermeture.</param>
    public void KeepSizeAcrossTabs(TabControl tabs, Size? saved, Action<Size> remember)
    {
        MaxWidth = double.PositiveInfinity;
        Loaded += (_, _) =>
        {
            var area = ScreenWorkArea();
            var selected = tabs.SelectedIndex;
            double width = 0, height = 0;
            for (var i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                UpdateLayout();
                width = Math.Max(width, ActualWidth);
                height = Math.Max(height, ActualHeight);
            }
            tabs.SelectedIndex = selected;
            foreach (var content in tabs.Items.OfType<TabItem>().Select(tab => tab.Content).OfType<FrameworkElement>())
            {
                content.ClearValue(WidthProperty);
                content.ClearValue(HeightProperty);
            }
            SizeToContent = SizeToContent.Manual;
            ResizeMode = ResizeMode.CanResize;
            MinWidth = Math.Min(width, area.Width * 0.9);
            MinHeight = Math.Min(height, area.Height * 0.9);
            Width = Math.Min(Math.Max(MinWidth, saved?.Width ?? 0), area.Width);
            Height = Math.Min(Math.Max(MinHeight, saved?.Height ?? 0), area.Height);
            var center = OwnerBounds() is { } owner
                ? new Point(owner.Left + owner.Width / 2, owner.Top + owner.Height / 2)
                : new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            Left = Math.Clamp(center.X - Width / 2, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Clamp(center.Y - Height / 2, area.Top, Math.Max(area.Top, area.Bottom - Height));
        };
        Closing += (_, _) => remember(new Size(ActualWidth, ActualHeight));
    }

    /// <summary>Rectangle réel de la fenêtre propriétaire (agrandie ou non), null sans propriétaire.</summary>
    private Rect? OwnerBounds() =>
        Owner is { } owner && NativeMethods.WindowRect(new WindowInteropHelper(owner).Handle) is { } rect ? ToDips(rect) : null;

    /// <summary>Zone de travail de l'écran où se trouve le dialogue (celui de sa propriétaire).</summary>
    private Rect ScreenWorkArea() =>
        NativeMethods.WorkAreaOf(new WindowInteropHelper(this).Handle) is { } rect ? ToDips(rect) : SystemParameters.WorkArea;

    /// <summary>Rectangle en pixels de l'écran converti en unités WPF, à l'échelle du dialogue.</summary>
    private Rect ToDips(NativeMethods.Rect rect)
    {
        var pixels = new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
            pixels.Transform(target.TransformFromDevice);
        return pixels;
    }

    /// <summary>Index du bouton choisi, -1 si le dialogue est fermé autrement.</summary>
    public int Result => _result;

    private void Close(int index)
    {
        _result = index;
        Close();
    }

    public int ShowModal()
    {
        ShowDialog();
        return _result;
    }

    /// <summary>Texte de message sur plusieurs lignes, avec retour à la ligne automatique.</summary>
    public static TextBlock MessageText(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 640,
    };

    /// <summary>Libellé de champ de saisie.</summary>
    public static TextBlock FieldLabel(string text) => new()
    {
        Text = text,
        Margin = new Thickness(0, 0, 0, 6),
    };
}
