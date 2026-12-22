using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.Transcripts;

namespace HAICtor.Chat;

/// <summary>
/// Tableau (colonnes tirées du résultat) ou arbre d'un résultat JSON d'outil MCP, et vignettes des images du résultat,
/// ouvertes dans la visionneuse au clic. Construit au premier dépliage de l'appel seulement.
/// </summary>
public partial class ToolResultPresenter : UserControl
{
    /// <summary>Hauteur des vignettes ; l'image est décodée à cette taille.</summary>
    private const int ThumbnailHeight = 160;

    /// <summary>Images du résultat écrites pour la visionneuse.</summary>
    private static readonly string ImageFolder = Path.Combine(Path.GetTempPath(), "HAICtor", "tool-images");

    private ChatToolItem? _tool;
    private bool _built;

    public ToolResultPresenter()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ChatToolItem);
    }

    private void Attach(ChatToolItem? tool)
    {
        if (_tool is not null)
            _tool.PropertyChanged -= OnToolChanged;
        _tool = tool;
        if (_tool is not null)
            _tool.PropertyChanged += OnToolChanged;
        _built = false;
        Build();
    }

    private void OnToolChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatToolItem.ResultView) or nameof(ChatToolItem.Images) or nameof(ChatToolItem.IsRawShown))
            _built = false;
        else if (e.PropertyName != nameof(ChatToolItem.IsExpanded))
            return;
        Build();
    }

    private void Build()
    {
        if (_built || _tool is not { IsExpanded: true })
            return;
        _built = true;
        var view = _tool.IsRawShown ? null : _tool.ResultView;
        Table.ItemsSource = null;
        Tree.ItemsSource = null;
        SetColumns(Table, view is { IsTable: true } ? view.Columns : []);
        if (view is { IsTable: true })
            Table.ItemsSource = view.Rows;
        else if (view is not null)
            Tree.ItemsSource = view.Tree;
        Table.Visibility = view is { IsTable: true } ? Visibility.Visible : Visibility.Collapsed;
        Tree.Visibility = view is { IsTable: false } ? Visibility.Visible : Visibility.Collapsed;
        TableCut.Visibility = view?.Rows.Count >= JsonResultView.MaxRows ? Visibility.Visible : Visibility.Collapsed;
        TableCut.Text = Localizer.Instance.Format("First {0} rows", JsonResultView.MaxRows);

        Pictures.Children.Clear();
        foreach (var image in _tool.Images)
            if (Thumbnail(image) is { } picture)
                Pictures.Children.Add(picture);
        Pictures.Visibility = Pictures.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Colonnes de texte d'un tableau dont chaque ligne est une liste de cellules (aussi l'aperçu CSV de l'onglet
    /// Fichiers) : "_" doublé dans l'en-tête, sinon pris pour une touche d'accès.
    /// </summary>
    internal static void SetColumns(DataGrid table, IReadOnlyList<string> headers)
    {
        table.Columns.Clear();
        for (var i = 0; i < headers.Count; i++)
            table.Columns.Add(new DataGridTextColumn
            {
                Header = headers[i].Replace("_", "__", StringComparison.Ordinal),
                Binding = new Binding($"[{i.ToString(CultureInfo.InvariantCulture)}]"),
                MaxWidth = 400,
            });
    }

    /// <summary>Vignette cliquable ; null si les données ne se lisent pas comme une image.</summary>
    private static Image? Thumbnail(ToolImage image)
    {
        try
        {
            var bytes = image.Bytes();
            var height = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None)
                .Frames[0].PixelHeight;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = new MemoryStream(bytes);
            // Petite image gardée à sa taille, grande image décodée à la hauteur de la vignette.
            if (height > ThumbnailHeight)
                bitmap.DecodePixelHeight = ThumbnailHeight;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            var picture = new Image
            {
                Source = bitmap,
                Height = Math.Min(height, ThumbnailHeight),
                Margin = new Thickness(0, 4, 6, 0),
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            picture.MouseLeftButtonUp += (_, _) => Open(picture, image);
            // Copie en taille réelle, pas la vignette réduite.
            ImageMenu.Attach(picture, () => ImageMenu.Copy(
                BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad)));
            return picture;
        }
        catch (Exception exception) when (exception is FormatException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private static void Open(Image picture, ToolImage image)
    {
        try
        {
            ImageViewer.Request(picture, image.SaveIn(ImageFolder));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Dossier temporaire inaccessible : la vignette reste seule.
        }
    }
}
