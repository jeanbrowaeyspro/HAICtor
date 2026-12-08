using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using HAICtor.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Preview;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HAICtor.Panels;

/// <summary>Demande d'aperçu d'un fichier dans l'onglet "Fichiers", levée par l'élément d'où vient le clic.</summary>
public sealed class FilePreviewRequestEventArgs(string path) : RoutedEventArgs(FilesPanel.RequestEvent)
{
    public string Path { get; } = path;
}

/// <summary>
/// Onglet "Fichiers" : fichiers du projet de la session affichée et aperçu du fichier choisi. Image, CSV et texte
/// sont affichés par WPF ; Markdown (avec Mermaid), PDF et HTML par un navigateur Edge WebView2 créé au premier
/// besoin. La logique est dans <see cref="FilesViewModel"/>.
/// </summary>
public partial class FilesPanel : SessionPanel
{
    public static readonly RoutedEvent RequestEvent = EventManager.RegisterRoutedEvent(
        "Request", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(FilesPanel));

    /// <summary>Hôte web du dossier de la session, pour ses pages, images et liens relatifs.</summary>
    internal const string ProjectHost = "project.haictor.example";

    /// <summary>Hôte web du dossier d'un fichier hors de la session.</summary>
    internal const string FileHost = "file.haictor.example";

    /// <summary>Hôte web des scripts livrés avec HAICtor (mermaid.js).</summary>
    internal const string AssetsHost = "assets.haictor.example";

    /// <summary>Page Markdown la plus longue que le navigateur accepte d'une chaîne (NavigateToString : 2 Mo).</summary>
    private const int MaxPageLength = 1_500_000;

    private WebView2? _browser;
    private Task<bool>? _browserReady;
    private string? _browserKey;
    private string? _mappedProject;
    private string? _mappedFolder;
    private bool _browserSuspended;
    private FilesViewModel? _observed;

    public FilesPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Observe(DataContext as FilesViewModel);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                ShowPreview();
        };
    }

    /// <summary>Dossier des données du navigateur intégré (cache, réglages) ; réglé au démarrage de l'application.</summary>
    public static string? BrowserDataFolder { get; set; }

    /// <summary>
    /// Demande l'aperçu de <paramref name="path"/> dans l'onglet "Fichiers" de la fenêtre de
    /// <paramref name="origin"/> ; sans onglet pour le recevoir, le fichier s'ouvre dans son logiciel.
    /// </summary>
    public static void Request(UIElement origin, string path)
    {
        var request = new FilePreviewRequestEventArgs(path);
        origin.RaiseEvent(request);
        if (!request.Handled)
            ShellLauncher.Open(path);
    }

    protected override FrameworkElement NoSessionView => NoSessionText;

    protected override FrameworkElement SessionView => FilesView;

    /// <summary>Fichiers de la session affichée ; aucune session en cours : null.</summary>
    public FilesViewModel? Model
    {
        get => (FilesViewModel?)SessionModel;
        set => SessionModel = value;
    }

    /// <summary>
    /// Navigateur masqué tant qu'un calque WPF le recouvre (visionneuse d'images) : une fenêtre Win32 passe toujours
    /// par-dessus le rendu WPF.
    /// </summary>
    public bool BrowserSuspended
    {
        get => _browserSuspended;
        set
        {
            _browserSuspended = value;
            if (_browser is not null && BrowserHost.Visibility == Visibility.Visible)
                _browser.Visibility = value ? Visibility.Hidden : Visibility.Visible;
        }
    }

    private void Observe(FilesViewModel? model)
    {
        if (_observed is not null)
            _observed.PropertyChanged -= OnModelPropertyChanged;
        _observed = model;
        if (model is not null)
            model.PropertyChanged += OnModelPropertyChanged;
        _browserKey = null;
        ShowPreview();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FilesViewModel.Preview) or nameof(FilesViewModel.ShowChanges))
            ShowPreview();
    }

    /// <summary>Montre l'aperçu du modèle dans la vue qui convient à sa sorte.</summary>
    private void ShowPreview()
    {
        var preview = _observed?.Preview;
        FrameworkElement? view = null;
        if (preview is null)
            view = null;
        else if (preview.Message.Length > 0)
            view = ShowMessage(Localizer.Instance[preview.Message]);
        else if (preview.Kind == PreviewKind.Image)
            view = ShowImage(preview);
        else if (preview.Kind == PreviewKind.Csv && preview.Table is { } table)
            view = ShowTable(table);
        else if (preview.Kind is PreviewKind.Markdown or PreviewKind.Pdf or PreviewKind.Html)
            view = ShowInBrowser(preview);
        else
            view = ShowText(preview.Text, preview.IsTruncated);
        foreach (var element in new FrameworkElement[] { MessageText, ImageView, TableView, TextView, BrowserHost })
            element.Visibility = ReferenceEquals(element, view) ? Visibility.Visible : Visibility.Collapsed;
        if (_browser is not null)
            _browser.Visibility = BrowserSuspended ? Visibility.Hidden : Visibility.Visible;
    }

    private TextBlock ShowMessage(string message)
    {
        MessageText.Text = message;
        return MessageText;
    }

    private FrameworkElement ShowImage(FilePreview preview)
    {
        var bitmap = MarkdownRenderer.ReadBitmap(preview.Path);
        if (bitmap is null)
            return ShowMessage(Localizer.Instance["The image could not be read."]);
        Picture.Source = bitmap;
        Picture.Tag = preview.Path;
        return ImageView;
    }

    private FrameworkElement ShowTable(CsvTable table)
    {
        Table.ItemsSource = null;
        Table.Columns.Clear();
        for (var i = 0; i < table.Header.Count; i++)
        {
            Table.Columns.Add(new DataGridTextColumn
            {
                Header = table.Header[i].Replace("_", "__", StringComparison.Ordinal),
                Binding = new Binding($"[{i.ToString(CultureInfo.InvariantCulture)}]"),
                MaxWidth = 400,
            });
        }
        Table.ItemsSource = table.Rows;
        TableNote.Text = table.HiddenRows > 0
            ? string.Format(CultureInfo.CurrentCulture, Localizer.Instance["{0} rows, the first {1} shown"], table.TotalRows, table.Rows.Count)
            : string.Format(CultureInfo.CurrentCulture, Localizer.Instance["{0} rows"], table.TotalRows);
        return TableView;
    }

    private FrameworkElement ShowText(string text, bool truncated)
    {
        TextView.Text = truncated ? text + "\n\n" + Localizer.Instance["(file cut: too long to be shown whole)"] : text;
        TextView.ScrollToHome();
        return TextView;
    }

    /// <summary>Markdown, PDF ou HTML dans le navigateur ; texte ou message s'il manque ou si la page est trop longue.</summary>
    private FrameworkElement ShowInBrowser(FilePreview preview)
    {
        if (!IsVisible)
            return BrowserHost;
        var theme = Theme();
        var key = $"{preview.Path}|{preview.Stamp.Ticks}|{_observed?.ShowChanges}|{theme.Background}|{preview.Changes?.AddedCount}|{preview.Changes?.RemovedCount}";
        if (preview.Kind == PreviewKind.Markdown && preview.Text.Length > MaxPageLength)
            return ShowText(preview.Text, preview.IsTruncated);
        if (key != _browserKey)
        {
            _browserKey = key;
            NavigateAsync(preview, theme).Forget();
        }
        return BrowserHost;
    }

    private async Task NavigateAsync(FilePreview preview, PreviewTheme theme)
    {
        if (!await EnsureBrowserAsync() || _browser?.CoreWebView2 is not { } core || _observed is not { } model)
            return;
        var url = MapFolder(core, model.WorkingDirectory, preview.Path);
        if (preview.Kind != PreviewKind.Markdown)
        {
            core.Navigate(url);
            return;
        }
        var folder = url[..(url.LastIndexOf('/') + 1)];
        var changes = model.ShowChanges ? preview.Changes : null;
        core.NavigateToString(MarkdownHtml.Page(preview.Text, theme, changes, folder, $"https://{AssetsHost}/mermaid.min.js"));
    }

    /// <summary>
    /// Adresse web de <paramref name="path"/> : par l'hôte du dossier de la session s'il y est, sinon par celui de son
    /// propre dossier. Les hôtes sont réassociés quand le dossier change.
    /// </summary>
    private string MapFolder(CoreWebView2 core, string workingDirectory, string path)
    {
        var relative = Path.GetRelativePath(workingDirectory, path);
        if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
        {
            if (!string.Equals(_mappedProject, workingDirectory, StringComparison.OrdinalIgnoreCase))
            {
                core.SetVirtualHostNameToFolderMapping(ProjectHost, workingDirectory, CoreWebView2HostResourceAccessKind.Allow);
                _mappedProject = workingDirectory;
            }
            return $"https://{ProjectHost}/{Escape(relative)}";
        }
        var folder = Path.GetDirectoryName(path)!;
        if (!string.Equals(_mappedFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            core.SetVirtualHostNameToFolderMapping(FileHost, folder, CoreWebView2HostResourceAccessKind.Allow);
            _mappedFolder = folder;
        }
        return $"https://{FileHost}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    }

    private static string Escape(string relative) =>
        string.Join('/', relative.Split(['\\', '/']).Select(Uri.EscapeDataString));

    /// <summary>Crée le navigateur au premier besoin ; faux si le runtime Edge WebView2 manque.</summary>
    private Task<bool> EnsureBrowserAsync() => _browserReady ??= CreateBrowserAsync();

    private async Task<bool> CreateBrowserAsync()
    {
        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            BrowserHost.Child = BrowserMissing();
            return false;
        }
        var browser = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = BrowserDataFolder },
            DefaultBackgroundColor = System.Drawing.Color.Transparent,
        };
        BrowserHost.Child = browser;
        try
        {
            await browser.EnsureCoreWebView2Async();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or ArgumentException)
        {
            Log.Warning("Aperçu : navigateur WebView2 non créé", ex);
            BrowserHost.Child = BrowserMissing();
            return false;
        }
        var core = browser.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        var assets = Path.Combine(AppContext.BaseDirectory, "Ressources", "Preview");
        core.SetVirtualHostNameToFolderMapping(AssetsHost, assets, CoreWebView2HostResourceAccessKind.Allow);
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenLink(e.Uri);
        };
        _browser = browser;
        browser.Visibility = BrowserSuspended ? Visibility.Hidden : Visibility.Visible;
        return true;
    }

    /// <summary>Lien suivi par l'utilisateur : fichier du projet dans l'aperçu, page web dans le navigateur de Windows.</summary>
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!e.IsUserInitiated || e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Host.Equals(ProjectHost, StringComparison.OrdinalIgnoreCase)
            && _observed?.Preview?.Kind == PreviewKind.Html && PreviewKinds.Of(uri.AbsolutePath) == PreviewKind.Html)
            return;
        e.Cancel = true;
        OpenLink(e.Uri);
    }

    private void OpenLink(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri))
            return;
        if (uri.Host.Equals(ProjectHost, StringComparison.OrdinalIgnoreCase) && _mappedProject is { } project)
            OpenLocal(Path.Combine(project, Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'))));
        else if (uri.Host.Equals(FileHost, StringComparison.OrdinalIgnoreCase) && _mappedFolder is { } folder)
            OpenLocal(Path.Combine(folder, Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'))));
        else if (uri.Scheme is "http" or "https" or "mailto")
            ShellLauncher.Open(uri.AbsoluteUri);
    }

    /// <summary>Fichier local visé par un lien : dans l'aperçu s'il existe, son dossier sinon (lien vers un dossier).</summary>
    private void OpenLocal(string path)
    {
        var full = Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full))
            _observed?.Open(full);
        else if (Directory.Exists(full))
            ShellLauncher.Open(full);
    }

    /// <summary>Message et lien de téléchargement quand le runtime Edge WebView2 manque.</summary>
    private FrameworkElement BrowserMissing()
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = Localizer.Instance["The Microsoft Edge WebView2 runtime is needed to preview this file."],
            Style = (Style)FindResource("MessageText"),
        });
        var open = new Button { Content = Localizer.Instance["Open"], HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        open.SetBinding(Button.CommandProperty, new Binding(nameof(FilesViewModel.OpenExternalCommand)));
        panel.Children.Add(open);
        return panel;
    }

    /// <summary>Couleurs de la page prises dans le thème de l'application.</summary>
    private PreviewTheme Theme()
    {
        var background = ColorOf("ApplicationBackgroundBrush", Colors.White);
        var dark = (0.299 * background.R) + (0.587 * background.G) + (0.114 * background.B) < 128;
        return new PreviewTheme(dark, Css(background), Css(ColorOf("TextFillColorPrimaryBrush", Colors.Black)),
            Css(ColorOf("HaictorMutedTextBrush", Colors.Gray)), Css(ColorOf("HaictorBorderBrush", Colors.LightGray)),
            Css(ColorOf("HaictorCodeBackgroundBrush", Colors.WhiteSmoke)), Css(ColorOf("HaictorLinkBrush", Colors.RoyalBlue)),
            Css(ColorOf("HaictorDiffAddedTextBrush", Colors.Green)), Css(ColorOf("HaictorDiffRemovedTextBrush", Colors.Red)),
            FontFamily.Source, FontSize);
    }

    private Color ColorOf(string key, Color fallback) =>
        TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;

    private static string Css(Color color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    /// <summary>Clic sur l'image : affichée en grand dans la visionneuse de la fenêtre.</summary>
    private void OnPictureClick(object sender, MouseButtonEventArgs e)
    {
        if (Picture.Tag is string path)
            ImageViewer.Request(this, path);
    }
}
