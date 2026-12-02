using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sidebar;

/// <summary>
/// Pastille orange en superposition sur l'icône de la barre des tâches tant qu'au moins une session attend
/// une réponse ou une validation, retirée sinon.
/// </summary>
internal static class WaitingTaskbarOverlay
{
    public static void Attach(Window window, SidebarViewModel sidebar)
    {
        var info = window.TaskbarItemInfo ??= new TaskbarItemInfo();
        void Refresh()
        {
            info.Overlay = sidebar.HasWaitingSession
                ? CreateDot(window.TryFindResource("HaictorStateWaitingBrush") as Brush ?? Brushes.Orange)
                : null;
            info.Description = sidebar.HasWaitingSession ? Localizer.Instance["A session is waiting for your answer"] : "";
        }
        PropertyChangedEventHandler onChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(SidebarViewModel.HasWaitingSession))
                Refresh();
        };
        sidebar.PropertyChanged += onChanged;
        window.Closed += (_, _) => sidebar.PropertyChanged -= onChanged;
        Refresh();
    }

    /// <summary>Disque de 16 px de la couleur donnée, cerclé de blanc pour rester lisible sur toute icône.</summary>
    internal static ImageSource CreateDot(Brush fill)
    {
        var drawing = new GeometryDrawing(fill, new Pen(Brushes.White, 1.5), new EllipseGeometry(new Point(8, 8), 7, 7));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
