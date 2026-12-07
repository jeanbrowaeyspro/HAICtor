using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Updates;

namespace HAICtor.Updates;

/// <summary>
/// Fenêtre de la copie de HAICtor qui mène la mise à jour, affichée du clic sur Installer jusqu'à l'apparition du
/// nouveau HAICtor : fermeture de l'ancien, installation silencieuse, redémarrage. En cas d'échec, elle reste ouverte
/// avec le message et propose de relancer HAICtor.
/// </summary>
internal sealed class UpdateRestartWindow : Window
{
    private const string InstallerArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
    private static readonly TimeSpan RestartTimeout = TimeSpan.FromMinutes(1);

    private readonly UpdateRestartRequest _request;
    private readonly TextBlock _text;
    private readonly ProgressBar _bar = new() { Height = 4, IsIndeterminate = true, Margin = new Thickness(0, 16, 0, 0) };
    private readonly StackPanel _buttons = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 20, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private bool _finished;

    public UpdateRestartWindow(UpdateRestartRequest request)
    {
        _request = request;
        Title = Localizer.Instance["HAICtor update"];
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/HAICtor;component/Ressources/HAICtor.ico"));
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        _text = Dialogs.HaictorDialog.MessageText(Localizer.Instance["Closing HAICtor..."]);
        var restart = new Button { Content = Localizer.Instance["Restart HAICtor"], MinWidth = 96, IsDefault = true };
        restart.SetResourceReference(StyleProperty, "AccentButtonStyle");
        restart.Click += (_, _) =>
        {
            StartApplication();
            Close();
        };
        var close = new Button { Content = Localizer.Instance["Close"], MinWidth = 96, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        _buttons.Children.Add(restart);
        _buttons.Children.Add(close);

        var layout = new StackPanel { Width = 420, Margin = new Thickness(24, 20, 24, 20) };
        layout.Children.Add(_text);
        layout.Children.Add(_bar);
        layout.Children.Add(_buttons);
        Content = layout;

        Loaded += async (_, _) => await RunAsync();
    }

    /// <summary>Fermeture refusée tant que la mise à jour est en cours.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = !_finished;
        base.OnClosing(e);
    }

    private async Task RunAsync()
    {
        await WaitForExitAsync(_request.ProcessId);

        _text.Text = Localizer.Instance.Format("Installing version {0}...", _request.Version);
        int exitCode;
        try
        {
            using var installer = Process.Start(new ProcessStartInfo(_request.Installer, InstallerArguments) { UseShellExecute = true });
            if (installer is null)
                throw new InvalidOperationException(_request.Installer);
            await installer.WaitForExitAsync();
            exitCode = installer.ExitCode;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Error($"Mise à jour : installeur impossible à lancer ({_request.Installer})", exception);
            Fail(Localizer.Instance.Format("Could not start the installation: {0}", exception.Message));
            return;
        }
        if (exitCode != 0)
        {
            Log.Error($"Mise à jour vers {_request.Version} : l'installeur a rendu le code {exitCode}");
            Fail(Localizer.Instance.Format("The installation of version {0} failed (code {1}).", _request.Version, exitCode));
            return;
        }

        _text.Text = Localizer.Instance["Restarting HAICtor..."];
        if (StartApplication() is { } started)
        {
            using (started)
                await WaitForMainWindowAsync(started);
        }
        _finished = true;
        Close();
    }

    /// <summary>Échec : message, barre retirée, boutons Relancer HAICtor et Fermer.</summary>
    private void Fail(string message)
    {
        _finished = true;
        _text.Text = message;
        _bar.Visibility = Visibility.Collapsed;
        _buttons.Visibility = Visibility.Visible;
    }

    private Process? StartApplication()
    {
        try
        {
            return Process.Start(new ProcessStartInfo(_request.Application) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Error($"Mise à jour : HAICtor impossible à relancer ({_request.Application})", exception);
            return null;
        }
    }

    private static async Task WaitForExitAsync(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            await process.WaitForExitAsync();
        }
        catch (ArgumentException)
        {
            // Déjà terminé.
        }
    }

    /// <summary>Attente de la fenêtre du nouveau HAICtor, bornée : il peut se terminer (instance déjà ouverte) ou tarder.</summary>
    private static async Task WaitForMainWindowAsync(Process process)
    {
        var deadline = DateTime.UtcNow + RestartTimeout;
        while (DateTime.UtcNow < deadline)
        {
            process.Refresh();
            if (process.HasExited || process.MainWindowHandle != IntPtr.Zero)
                return;
            await Task.Delay(200);
        }
    }
}
