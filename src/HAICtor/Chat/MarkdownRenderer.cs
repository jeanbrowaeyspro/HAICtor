using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HAICtor.Core.Localization;
using HAICtor.Core.Markdown;
using HAICtor.Theming;

namespace HAICtor.Chat;

/// <summary>
/// Document WPF d'un texte Markdown (<see cref="MarkdownParser"/>) : titres, paragraphes, code en police à chasse fixe,
/// listes, citations, traits, tableaux et images des fichiers du poste. Les couleurs viennent des brosses du thème
/// (références de ressources), les liens ne s'ouvrent que vers http(s) et mailto.
/// </summary>
internal static class MarkdownRenderer
{
    internal const string CopyIcon = "";

    internal const string CopiedIcon = "";

    private const string RunIcon = "";

    /// <summary>
    /// Exécution d'une commande (<see cref="ShellCode.Command"/>) dans l'onglet Terminal, posée sur la vue de la session
    /// qui tourne et héritée jusqu'aux boutons Exécuter des blocs de code. Absente (historique, autre fenêtre) : pas
    /// de bouton.
    /// </summary>
    public static readonly DependencyProperty RunInShellProperty = DependencyProperty.RegisterAttached(
        "RunInShell", typeof(Func<string, Task>), typeof(MarkdownRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, (d, e) =>
        {
            if (d is Button { Tag: RunButtonTag } button)
                button.Visibility = e.NewValue is null ? Visibility.Collapsed : Visibility.Visible;
        }));

    public static Func<string, Task>? GetRunInShell(DependencyObject element) => (Func<string, Task>?)element.GetValue(RunInShellProperty);

    public static void SetRunInShell(DependencyObject element, Func<string, Task>? value) => element.SetValue(RunInShellProperty, value);

    private const string RunButtonTag = "Run";

    /// <summary>Bouton Copier sans habillage, fond léger au survol.</summary>
    private static readonly ControlTemplate CopyButtonTemplate = CreateCopyButtonTemplate();

    private static ControlTemplate CreateCopyButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("HaictorBorderBrush"), "Bd"));
        template.Triggers.Add(hover);
        template.Seal();
        return template;
    }

    private static readonly double[] HeadingScales = [1.45, 1.25, 1.1, 1, 1, 1];

    private static readonly string[] LinkSchemes = [Uri.UriSchemeHttp, Uri.UriSchemeHttps, Uri.UriSchemeMailto];

    /// <param name="fontSize">Taille du texte courant, base de celle des titres, du code et des interlignes.</param>
    public static FlowDocument Render(string markdown, double fontSize)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontSize = fontSize,
            LineHeight = fontSize * ChatText.LineSpacing,
        };
        document.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        AddBlocks(document.Blocks, MarkdownParser.Parse(markdown), fontSize);
        if (document.Blocks.FirstBlock is { } first)
            first.Margin = first.Margin with { Top = 0 };
        if (document.Blocks.LastBlock is { } last)
            last.Margin = last.Margin with { Bottom = 0 };
        return document;
    }

    private static void AddBlocks(BlockCollection target, IEnumerable<MarkdownBlock> blocks, double fontSize)
    {
        foreach (var block in blocks)
            target.Add(Block(block, fontSize));
    }

    private static Block Block(MarkdownBlock block, double fontSize) => block switch
    {
        MarkdownHeading heading => Paragraph(heading.Inlines, new Thickness(0, 10, 0, 4), paragraph =>
        {
            paragraph.FontSize = fontSize * HeadingScales[Math.Clamp(heading.Level, 1, 6) - 1];
            paragraph.LineHeight = paragraph.FontSize * ChatText.LineSpacing;
            paragraph.FontWeight = FontWeights.SemiBold;
        }),
        MarkdownParagraph paragraph => Paragraph(paragraph.Inlines, new Thickness(0, 0, 0, 8)),
        MarkdownCodeBlock code => CodeBlock(code, fontSize),
        MarkdownList list => List(list, fontSize),
        MarkdownQuote quote => Quote(quote, fontSize),
        MarkdownTable table => Table(table),
        _ => Rule(),
    };

    private static Paragraph Paragraph(IEnumerable<MarkdownInline> inlines, Thickness margin, Action<Paragraph>? style = null)
    {
        var paragraph = new Paragraph { Margin = margin };
        AddInlines(paragraph.Inlines, inlines);
        style?.Invoke(paragraph);
        return paragraph;
    }

    /// <summary>Bloc de code : barre du langage et du bouton Copier, puis le code, sélectionnable comme le reste.</summary>
    private static Section CodeBlock(MarkdownCodeBlock code, double fontSize)
    {
        var section = new Section { Margin = new Thickness(0, 0, 0, 8) };
        section.SetResourceReference(TextElement.BackgroundProperty, "HaictorCodeBackgroundBrush");
        section.Blocks.Add(new BlockUIContainer(CodeHeader(code, fontSize)) { Margin = new Thickness(0) });
        section.Blocks.Add(CodeParagraph(code, fontSize));
        return section;
    }

    private static DockPanel CodeHeader(MarkdownCodeBlock code, double fontSize)
    {
        var smallSize = fontSize * 0.8;
        var (copy, icon, label) = HeaderButton(CopyIcon, "Copy", "Copy", smallSize);
        copy.Click += (_, _) => CopyCode(code.Code, icon, label);

        var language = new TextBlock { FontSize = smallSize, Text = code.Language, VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel { Margin = new Thickness(10, 4, 6, 0), Children = { copy } };
        if (ShellCode.IsRunnable(code.Language, code.Code))
        {
            var (run, _, _) = HeaderButton(RunIcon, "Run", "Run in the Terminal tab", smallSize);
            run.Tag = RunButtonTag;
            run.Visibility = Visibility.Collapsed;
            var command = ShellCode.Command(code.Code);
            run.Click += (_, _) => GetRunInShell(run)?.Invoke(command);
            header.Children.Add(run);
        }
        header.Children.Add(language);
        TextElement.SetFontFamily(header, SystemFonts.MessageFontFamily);
        header.SetResourceReference(TextElement.ForegroundProperty, "HaictorMutedTextBrush");
        return header;
    }

    /// <summary>Bouton sans habillage de la barre d'un bloc de code, à droite : icône et libellé.</summary>
    private static (Button Button, TextBlock Icon, TextBlock Label) HeaderButton(string glyph, string text, string tooltip, double fontSize)
    {
        var icon = new TextBlock { FontFamily = UiFonts.Icon, FontSize = fontSize, Text = glyph, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        var label = new TextBlock { FontSize = fontSize, Text = Localizer.Instance[text], VerticalAlignment = VerticalAlignment.Center };
        foreach (var block in new[] { icon, label })
        {
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            block.LineHeight = fontSize;
        }
        // Hauteur de ligne serrée : le bouton suit la taille du texte et non la grande hauteur de ligne de la police
        // d'icônes ; les majuscules du libellé restent un peu hautes, décalées d'un pixel vers le bas.
        label.RenderTransform = new TranslateTransform(0, 1);
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } },
            Cursor = Cursors.Hand,
            Focusable = false,
            Padding = new Thickness(4, 2, 4, 2),
            ToolTip = Localizer.Instance[tooltip],
            Template = CopyButtonTemplate,
        };
        DockPanel.SetDock(button, Dock.Right);
        return (button, icon, label);
    }

    /// <summary>Copie le code avec les fins de ligne de Windows ; "Copié" s'affiche quelques secondes.</summary>
    private static void CopyCode(string code, TextBlock icon, TextBlock label) =>
        Copy(() => Clipboard.SetDataObject(code.Replace("\n", Environment.NewLine), true), icon, label);

    /// <summary>
    /// Met un contenu dans le presse-papiers ; l'icône du bouton (et son libellé) montrent "Copié" quelques secondes.
    /// </summary>
    internal static void Copy(Action put, TextBlock icon, TextBlock? label = null)
    {
        try
        {
            put();
        }
        catch (ExternalException)
        {
            // Presse-papiers tenu par une autre application : le bouton reste sur "Copier", un nouveau clic réessaie.
            return;
        }
        icon.Text = CopiedIcon;
        label?.Text = Localizer.Instance["Copied"];
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            icon.Text = CopyIcon;
            label?.Text = Localizer.Instance["Copy"];
        };
        timer.Start();
    }

    /// <summary>Code en police à chasse fixe, coloré selon son langage (<see cref="CodeHighlighter"/>) s'il est connu.</summary>
    private static Paragraph CodeParagraph(MarkdownCodeBlock code, double fontSize)
    {
        var paragraph = new Paragraph
        {
            FontFamily = UiFonts.Monospace,
            FontSize = fontSize * ChatText.CodeScale,
            LineHeight = fontSize * ChatText.CodeScale * ChatText.CodeLineSpacing,
            Padding = new Thickness(10, 2, 10, 6),
            Margin = new Thickness(0),
        };
        var lines = CodeHighlighter.Highlight(code.Language, code.Code)
            ?? code.Code.Split('\n').Select(line => new List<CodeToken> { new(line, null) }).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
                paragraph.Inlines.Add(new LineBreak());
            foreach (var token in lines[i])
            {
                var run = new Run(token.Text);
                if (token.BrushKey is { } key)
                    run.SetResourceReference(TextElement.ForegroundProperty, key);
                paragraph.Inlines.Add(run);
            }
        }
        return paragraph;
    }

    private static List List(MarkdownList list, double fontSize)
    {
        var result = new List
        {
            MarkerStyle = list.Ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            StartIndex = Math.Max(1, list.Start),
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(fontSize * 1.6, 0, 0, 0),
        };
        foreach (var item in list.Items)
        {
            var listItem = new ListItem();
            AddBlocks(listItem.Blocks, item.Blocks, fontSize);
            foreach (var child in listItem.Blocks)
                child.Margin = new Thickness(0, 0, 0, 2);
            result.ListItems.Add(listItem);
        }
        return result;
    }

    private static Section Quote(MarkdownQuote quote, double fontSize)
    {
        var section = new Section { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0), Margin = new Thickness(0, 0, 0, 8) };
        section.SetResourceReference(TextElement.ForegroundProperty, "HaictorMutedTextBrush");
        section.SetResourceReference(System.Windows.Documents.Block.BorderBrushProperty, "HaictorBorderBrush");
        AddBlocks(section.Blocks, quote.Blocks, fontSize);
        if (section.Blocks.LastBlock is { } last)
            last.Margin = last.Margin with { Bottom = 0 };
        return section;
    }

    private static Table Table(MarkdownTable table)
    {
        var result = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1, 1, 0, 0) };
        result.SetResourceReference(System.Windows.Documents.Block.BorderBrushProperty, "HaictorBorderBrush");
        foreach (var _ in table.Alignments)
            result.Columns.Add(new TableColumn { Width = GridLength.Auto });
        var group = new TableRowGroup();
        group.Rows.Add(Row(table.Header, table.Alignments, header: true));
        foreach (var row in table.Rows)
            group.Rows.Add(Row(row, table.Alignments, header: false));
        result.RowGroups.Add(group);
        return result;
    }

    private static TableRow Row(IReadOnlyList<IReadOnlyList<MarkdownInline>> cells, IReadOnlyList<MarkdownAlignment> alignments, bool header)
    {
        var row = new TableRow();
        for (var i = 0; i < cells.Count; i++)
        {
            var paragraph = Paragraph(cells[i], new Thickness(0), p => p.TextAlignment = alignments[i] switch
            {
                MarkdownAlignment.Center => TextAlignment.Center,
                MarkdownAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left,
            });
            if (header)
                paragraph.FontWeight = FontWeights.SemiBold;
            var cell = new TableCell(paragraph) { BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(6, 3, 6, 3) };
            cell.SetResourceReference(TableCell.BorderBrushProperty, "HaictorBorderBrush");
            if (header)
                cell.SetResourceReference(TableCell.BackgroundProperty, "HaictorPanelBrush");
            row.Cells.Add(cell);
        }
        return row;
    }

    private static Paragraph Rule()
    {
        var rule = new Paragraph { FontSize = 1, Margin = new Thickness(0, 6, 0, 12), BorderThickness = new Thickness(0, 0, 0, 1) };
        rule.SetResourceReference(System.Windows.Documents.Block.BorderBrushProperty, "HaictorBorderBrush");
        return rule;
    }

    private static void AddInlines(InlineCollection target, IEnumerable<MarkdownInline> inlines)
    {
        foreach (var inline in inlines)
            target.Add(Inline(inline));
    }

    private static Inline Inline(MarkdownInline inline)
    {
        switch (inline)
        {
            case MarkdownText text:
                return new Run(text.Text);
            case MarkdownCode code:
                var run = new Run(code.Code) { FontFamily = UiFonts.Monospace };
                run.SetResourceReference(TextElement.BackgroundProperty, "HaictorCodeBackgroundBrush");
                run.SetResourceReference(TextElement.ForegroundProperty, "HaictorCodeTextBrush");
                return run;
            case MarkdownStyled styled:
                Span span = styled.Style switch
                {
                    MarkdownStyle.Bold => new Bold(),
                    MarkdownStyle.Italic => new Italic(),
                    _ => new Span { TextDecorations = TextDecorations.Strikethrough },
                };
                AddInlines(span.Inlines, styled.Children);
                return span;
            case MarkdownLink link when SafeUri(link.Url) is { } uri:
                var hyperlink = new Hyperlink { NavigateUri = uri, ToolTip = link.Url };
                hyperlink.SetResourceReference(TextElement.ForegroundProperty, "HaictorLinkBrush");
                hyperlink.RequestNavigate += (_, e) => ShellLauncher.Open(e.Uri.AbsoluteUri);
                AddInlines(hyperlink.Inlines, link.Children);
                return hyperlink;
            case MarkdownImage image when LocalImage.Path(image.Url) is { } path && Picture(path) is { } picture:
                return new InlineUIContainer(picture) { BaselineAlignment = BaselineAlignment.Bottom };
            case MarkdownLink or MarkdownImage:
                var plain = new Span();
                AddInlines(plain.Inlines, inline is MarkdownLink other ? other.Children : ((MarkdownImage)inline).Children);
                return plain;
            default:
                return new LineBreak();
        }
    }

    /// <summary>Largeur au plus d'une image dans le fil.</summary>
    internal const double PictureMaxWidth = 480;

    /// <summary>
    /// Image d'un fichier du poste, réduite à <see cref="PictureMaxWidth"/> au plus ; un clic l'ouvre en grand dans la
    /// visionneuse de HAICtor (<see cref="ImageViewer"/>). Null si le fichier ne se lit pas comme une image : le texte de
    /// remplacement est montré à sa place.
    /// </summary>
    internal static Image? Picture(string path)
    {
        if (ReadBitmap(path) is not { } source)
            return null;
        var picture = new Image
        {
            Source = source,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            MaxWidth = PictureMaxWidth,
            Cursor = Cursors.Hand,
            ToolTip = path,
            Margin = new Thickness(0, 2, 0, 2),
        };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        picture.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ImageViewer.Request(picture, path);
        };
        ImageMenu.SetPath(picture, path);
        return picture;
    }

    /// <summary>Image d'un fichier, lue en entier sans garder le fichier ouvert ; null si elle est illisible.</summary>
    internal static BitmapImage? ReadBitmap(string path)
    {
        try
        {
            var source = new BitmapImage();
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.UriSource = new Uri(path);
            source.EndInit();
            source.Freeze();
            return source;
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Adresse d'un lien, seulement vers le web ou la messagerie ; null sinon (fichier, script...).</summary>
    internal static Uri? SafeUri(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && LinkSchemes.Contains(uri.Scheme) ? uri : null;
}
