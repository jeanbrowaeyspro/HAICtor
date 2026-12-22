using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using HAICtor.Core.Localization;

namespace HAICtor.Chat;

/// <summary>Menu du clic droit d'une image affichée (fil, pièces jointes, visionneuse, onglet Fichiers) : Copier.</summary>
public static class ImageMenu
{
    /// <summary>Fichier de l'image affichée : lui donne le menu, qui copie le fichier en taille réelle.</summary>
    public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(ImageMenu), new PropertyMetadata(null, OnPathChanged));

    public static string? GetPath(DependencyObject element) => (string?)element.GetValue(PathProperty);

    public static void SetPath(DependencyObject element, string? value) => element.SetValue(PathProperty, value);

    /// <summary>Donne le menu à une image ; <paramref name="copy"/> est appelé par "Copier".</summary>
    internal static void Attach(Image picture, Action copy)
    {
        var item = new MenuItem();
        item.Click += (_, _) => copy();
        var menu = new ContextMenu { PlacementTarget = picture, Items = { item } };
        SetHeader(item);
        picture.ContextMenu = menu;
        // Ouvert ici, sans laisser remonter la demande : dans une réponse, le menu de sélection du texte prendrait sa place.
        picture.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            SetHeader(item);
            menu.IsOpen = true;
        };
    }

    /// <summary>Met l'image dans le presse-papiers ; rien si elle est illisible ou si une autre application le tient.</summary>
    internal static void Copy(BitmapSource? bitmap)
    {
        if (bitmap is null)
            return;
        try
        {
            Clipboard.SetImage(bitmap);
        }
        catch (ExternalException)
        {
            // Presse-papiers tenu par une autre application : un nouvel essai suffit.
        }
    }

    /// <summary>Libellé dans la langue du moment.</summary>
    private static void SetHeader(MenuItem item) => item.Header = Localizer.Instance["Copy"];

    private static void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Fichier disparu depuis l'affichage : l'image affichée est copiée.
        if (d is Image { ContextMenu: null } picture)
            Attach(picture, () => Copy((GetPath(picture) is { } path ? MarkdownRenderer.ReadBitmap(path) : null) ?? picture.Source as BitmapSource));
    }
}
