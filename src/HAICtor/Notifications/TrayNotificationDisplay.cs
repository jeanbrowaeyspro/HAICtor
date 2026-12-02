using System.Windows;
using HAICtor.Core.Notifications;
using Forms = System.Windows.Forms;

namespace HAICtor.Notifications;

/// <summary>
/// Notifications par l'icône de la zone de notification : Windows 10 et 11 affichent la bulle comme une notification
/// toast, sans empaquetage MSIX ni inscription de l'application. L'icône n'est créée qu'à la première notification
/// et reste visible jusqu'au retour dans HAICtor (<see cref="Withdraw"/>), pour que la notification reste dans le
/// centre de notifications.
/// </summary>
internal sealed class TrayNotificationDisplay : INotificationDisplay
{
    private static readonly Uri IconUri = new("pack://application:,,,/Ressources/HAICtor.ico");

    private Forms.NotifyIcon? _icon;
    private Guid? _sessionId;

    public event EventHandler<Guid>? Clicked;

    public void Show(WaitingAlert alert)
    {
        _sessionId = alert.SessionId;
        var icon = _icon ??= CreateIcon();
        icon.Visible = true;
        icon.ShowBalloonTip(0, alert.Title, alert.Message, Forms.ToolTipIcon.None);
    }

    /// <summary>Retire l'icône, et avec elle les notifications encore affichées.</summary>
    public void Withdraw()
    {
        if (_icon is not null)
            _icon.Visible = false;
    }

    public void Dispose()
    {
        if (_icon is null)
            return;
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.Dispose();
        _icon = null;
    }

    private Forms.NotifyIcon CreateIcon()
    {
        using var stream = Application.GetResourceStream(IconUri).Stream;
        var icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = "HAICtor",
        };
        icon.BalloonTipClicked += (_, _) => OnClicked();
        icon.MouseClick += (_, _) => OnClicked();
        return icon;
    }

    private void OnClicked()
    {
        if (_sessionId is { } id)
            Clicked?.Invoke(this, id);
    }
}
