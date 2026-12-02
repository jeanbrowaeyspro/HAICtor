using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using HAICtor.Core.Chat;

namespace HAICtor.Chat;

/// <summary>
/// Fichiers et images collés (Ctrl+V) ou déposés sur la saisie du chat, joints au message en cours. Un texte reste
/// collé comme du texte : une image n'est jointe que si le contenu n'a pas de texte.
/// </summary>
internal static class AttachmentInput
{
    /// <summary>Le contenu donnerait des pièces jointes.</summary>
    public static bool Accepts(ChatViewModel chat, IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop)
        || (chat.PastedImages is not null && !data.GetDataPresent(DataFormats.UnicodeText) && data.GetDataPresent(DataFormats.Bitmap));

    /// <summary>Joint les fichiers, ou l'image enregistrée en PNG dans le dossier des images collées ; faux sinon.</summary>
    public static bool Attach(ChatViewModel chat, IDataObject data)
    {
        if (!Accepts(chat, data))
            return false;
        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            chat.AddFiles(files);
            return true;
        }
        if (data.GetData(DataFormats.Bitmap) is not BitmapSource image)
            return false;
        var path = chat.PastedImages!.NewFile(DateTime.Now);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(path))
            encoder.Save(stream);
        chat.AddFiles([path]);
        return true;
    }
}

/// <summary>
/// Image d'un fichier envoyé par Claude, comme une image d'une réponse (<see cref="MarkdownRenderer.Picture"/>) :
/// pleine taille réduite à la largeur du fil, ouverte au clic ; null si elle est illisible.
/// </summary>
public sealed class PictureConverter : IValueConverter
{
    public static PictureConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string path && File.Exists(path) ? MarkdownRenderer.Picture(path) : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Vignette d'une image jointe, lue à taille réduite et sans garder le fichier ouvert ; null si elle est illisible.
/// </summary>
public sealed class ThumbnailConverter : IValueConverter
{
    /// <summary>Hauteur de décodage : nette jusqu'à la plus grande vignette du chat, à 150 %.</summary>
    private const int DecodeHeight = 240;

    public static ThumbnailConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || !File.Exists(path))
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.DecodePixelHeight = DecodeHeight;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
