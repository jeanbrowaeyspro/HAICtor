using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HAICtor.Chat;

/// <summary>Demande d'affichage d'une image du fil ; la vue du chat y ajoute les autres images de la conversation.</summary>
public sealed class ImageViewRequestEventArgs(string path) : RoutedEventArgs(ImageViewer.RequestEvent)
{
    public string Path { get; } = path;

    /// <summary>Images entre lesquelles naviguer ; null : l'image seule.</summary>
    public IReadOnlyList<string>? Gallery { get; set; }
}

/// <summary>
/// Visionneuse d'image posée sur toute la fenêtre, comme dans l'application Claude : image ajustée à la fenêtre,
/// zoom à la molette autour du curseur, image zoomée déplacée en la faisant glisser, double-clic pour zoomer ou
/// revenir à l'ajustement, images précédente / suivante du fil, copie, ouverture dans la visionneuse de Windows.
/// Échap, la croix ou un clic à côté de l'image la ferment.
/// </summary>
public partial class ImageViewer : UserControl
{
    /// <summary>Clic sur une image du fil : remonte jusqu'à la fenêtre qui porte la visionneuse.</summary>
    public static readonly RoutedEvent RequestEvent = EventManager.RegisterRoutedEvent(
        "Request", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(ImageViewer));

    /// <summary>Agrandissement maximal, par rapport à l'image ajustée à la fenêtre.</summary>
    internal const double MaxZoom = 32;

    /// <summary>Déplacement de la souris, en pixels, au-delà duquel un clic devient un glissement.</summary>
    private const double DragThreshold = 4;

    private IReadOnlyList<string> _paths = [];
    private int _index;
    private IInputElement? _previousFocus;
    private Point? _pressed;
    private Point _last;
    private bool _dragged;
    private bool _onPicture;

    public ImageViewer()
    {
        InitializeComponent();
        ImageMenu.Attach(Picture, Copy);
    }

    /// <summary>
    /// Affiche l'image dans la visionneuse de la fenêtre de <paramref name="origin"/>, entre les images du fil ; sans
    /// visionneuse (fenêtre sans elle), l'image s'ouvre dans le logiciel de Windows.
    /// </summary>
    public static void Request(UIElement origin, string path)
    {
        var request = new ImageViewRequestEventArgs(path);
        origin.RaiseEvent(request);
        if (!request.Handled)
            ShellLauncher.Open(path);
    }

    /// <summary>Chemin de l'image affichée ; null si la visionneuse est fermée.</summary>
    public string? Current => IsOpen ? _paths[_index] : null;

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>Agrandissement par rapport à l'image ajustée (1 : ajustée).</summary>
    internal double Scale => Zoom.Matrix.M11;

    /// <summary>Ouvre la visionneuse sur <paramref name="path"/>, qui s'ajoute seule si elle manque à la galerie.</summary>
    public void Show(string path, IReadOnlyList<string>? gallery = null)
    {
        var paths = gallery ?? [];
        _index = IndexOf(paths, path);
        _paths = _index >= 0 ? paths : [path];
        _index = Math.Max(_index, 0);
        if (!IsOpen)
        {
            _previousFocus = Keyboard.FocusedElement;
            Visibility = Visibility.Visible;
        }
        Display();
        Focus();
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        Visibility = Visibility.Collapsed;
        Picture.Source = null;
        _pressed = null;
        ReleaseMouseCapture();
        _previousFocus?.Focus();
        _previousFocus = null;
    }

    /// <summary>Image suivante (+1) ou précédente (-1) du fil, en boucle.</summary>
    public void Move(int step)
    {
        if (_paths.Count < 2)
            return;
        _index = (_index + step + _paths.Count) % _paths.Count;
        Display();
    }

    /// <summary>Zoome d'un facteur autour d'un point de l'image (coordonnées de l'image ajustée) ; en deçà de l'ajustement, revient à l'ajustement.</summary>
    internal void ZoomAt(double factor, Point center)
    {
        var matrix = Zoom.Matrix;
        factor = Math.Min(factor, MaxZoom / matrix.M11);
        matrix.ScaleAtPrepend(factor, factor, center.X, center.Y);
        Zoom.Matrix = matrix.M11 <= 1.0001 ? Matrix.Identity : matrix;
        UpdateCursor();
    }

    internal void ResetZoom()
    {
        Zoom.Matrix = Matrix.Identity;
        UpdateCursor();
    }

    private static int IndexOf(IReadOnlyList<string> paths, string path)
    {
        for (var i = 0; i < paths.Count; i++)
        {
            if (string.Equals(paths[i], path, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private void Display()
    {
        var path = _paths[_index];
        var source = MarkdownRenderer.ReadBitmap(path);
        Picture.Source = source;
        Unreadable.Visibility = source is null ? Visibility.Visible : Visibility.Collapsed;
        FileName.Text = System.IO.Path.GetFileName(path);
        FileName.ToolTip = path;
        Position.Text = _paths.Count > 1 ? $"{_index + 1} / {_paths.Count}" : "";
        var several = _paths.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.Visibility = several;
        NextButton.Visibility = several;
        ResetZoom();
    }

    private void UpdateCursor() => Picture.Cursor = Scale > 1 ? Cursors.SizeAll : null;

    private void Copy()
    {
        if (Picture.Source is System.Windows.Media.Imaging.BitmapSource bitmap)
            MarkdownRenderer.Copy(() => Clipboard.SetImage(bitmap), CopyIcon);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Escape when modifiers == ModifierKeys.None:
                Close();
                break;
            case Key.Left when modifiers == ModifierKeys.None:
                Move(-1);
                break;
            case Key.Right when modifiers == ModifierKeys.None:
                Move(1);
                break;
            case Key.C when modifiers == ModifierKeys.Control:
                Copy();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (Picture.Source is not null)
            ZoomAt(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(Picture));
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onPicture = ReferenceEquals(e.OriginalSource, Picture);
        if (e.ClickCount == 2 && Picture.Source is not null && _onPicture)
        {
            _pressed = null;
            if (Scale > 1)
                ResetZoom();
            else
                ZoomAt(2, e.GetPosition(Picture));
            return;
        }
        _pressed = _last = e.GetPosition(Backdrop);
        _dragged = false;
        Backdrop.CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed is not { } pressed)
            return;
        var point = e.GetPosition(Backdrop);
        if (!_dragged && (point - pressed).Length < DragThreshold)
            return;
        _dragged = true;
        if (Scale > 1)
        {
            var matrix = Zoom.Matrix;
            matrix.Translate(point.X - _last.X, point.Y - _last.Y);
            Zoom.Matrix = matrix;
        }
        _last = point;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_pressed is null)
            return;
        _pressed = null;
        Backdrop.ReleaseMouseCapture();
        // Simple clic à côté de l'image : ferme ; sur l'image ou après un glissement : rien.
        if (!_dragged && !_onPicture)
            Close();
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e) => Move(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => Move(1);

    private void OnCopyClick(object sender, RoutedEventArgs e) => Copy();

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (Current is { } path)
        {
            Close();
            ShellLauncher.Open(path);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
