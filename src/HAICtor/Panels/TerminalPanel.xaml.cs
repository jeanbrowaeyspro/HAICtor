using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using HAICtor.Core.Localization;
using HAICtor.Localization;
using HAICtor.Sessions;
using HAICtor.Terminal.Controls;

namespace HAICtor.Panels;

/// <summary>
/// Onglet "Terminal" : terminal de commandes de la session affichée, lancé au premier affichage de l'onglet, avec un
/// bouton pour en ouvrir un nouveau quand le shell s'est arrêté.
/// </summary>
public partial class TerminalPanel : SessionPanel
{
    private CommandShell? _shell;
    private bool _isShown;

    public TerminalPanel() => InitializeComponent();

    protected override FrameworkElement NoSessionView => NoSessionText;

    protected override FrameworkElement SessionView => ShellView;

    /// <summary>Terminal de commandes de la session affichée ; aucune session en cours : null.</summary>
    internal CommandShell? Shell
    {
        get => _shell;
        set
        {
            if (ReferenceEquals(_shell, value))
                return;
            if (_shell is not null)
                _shell.StateChanged -= OnStateChanged;
            _shell = value;
            if (value is not null)
                value.StateChanged += OnStateChanged;
            StartIfShown();
            Refresh();
        }
    }

    /// <summary>L'onglet est affiché : le shell de la session est lancé s'il ne l'a jamais été.</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            _isShown = value;
            StartIfShown();
        }
    }

    /// <summary>
    /// Menu du clic droit sur une sélection du terminal de Claude : copier, ou exécuter le texte sélectionné dans le
    /// terminal de commandes.
    /// </summary>
    public static ContextMenu CreateSelectionMenu(TerminalControl terminal)
    {
        var menu = new ContextMenu();
        menu.Items.Add(CreateItem("Copy", null, () => terminal.CopySelection()));
        menu.Items.Add(CreateItem("Run in terminal", "Ctrl+Shift+Enter", () => terminal.RequestRunSelection()));
        return menu;
    }

    private static MenuItem CreateItem(string key, string? gesture, Action action)
    {
        var item = new MenuItem { InputGestureText = gesture ?? string.Empty };
        item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding(nameof(Localizer.Revision))
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay,
            Converter = TranslateConverter.Instance,
            ConverterParameter = key,
        });
        item.Click += (_, _) => action();
        return item;
    }

    private void StartIfShown()
    {
        // Premier affichage seulement : un shell arrêté attend le bouton "Nouveau terminal".
        if (_isShown && _shell is { Terminal: null, StartError: null })
            _shell.EnsureStarted();
    }

    private void OnStateChanged(object? sender, EventArgs e) => Refresh();

    private void OnNewTerminalClick(object sender, RoutedEventArgs e) => _shell?.EnsureStarted();

    private void Refresh()
    {
        var shell = _shell;
        ShowSession(shell is not null);
        TerminalHost.Content = shell?.Terminal;
        var stopped = shell is not null && (shell.HasStopped || shell.StartError is not null);
        StoppedView.Visibility = stopped ? Visibility.Visible : Visibility.Collapsed;
        StoppedText.Text = shell?.StartError is { } error
            ? Localizer.Instance.Format("The terminal could not start: {0}", error)
            : Localizer.Instance["The terminal has stopped."];
    }
}
