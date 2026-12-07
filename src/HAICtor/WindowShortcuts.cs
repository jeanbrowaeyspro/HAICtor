using System.Windows.Input;
using HAICtor.Core.ViewModels;

namespace HAICtor;

/// <summary>
/// Raccourcis de la fenêtre, pris avant le contrôle qui a le focus (terminal compris) : Ctrl+N nouvelle session dans
/// le projet sélectionné, Ctrl+Tab et Ctrl+Maj+Tab session ouverte suivante ou précédente, Ctrl+F recherche dans le
/// chat affiché (barre latérale sans chat à l'écran), Ctrl+Maj+F recherche de la barre latérale, Ctrl+0 tableau de bord, Ctrl+Maj+0
/// "Fais le point".
/// </summary>
internal static class WindowShortcuts
{
    /// <summary>Vrai si l'appui est un raccourci de la fenêtre et qu'il a servi.</summary>
    /// <param name="searchChat">Ouvre la recherche du chat affiché ; faux sans chat à l'écran.</param>
    public static bool Handle(Key key, ModifierKeys modifiers, SidebarViewModel sidebar, Action focusSearch, Func<bool> searchChat)
    {
        switch (key, modifiers)
        {
            case (Key.N, ModifierKeys.Control):
                return sidebar.NewSessionInSelectedProject();
            case (Key.Tab, ModifierKeys.Control):
                return sidebar.SelectOpenSession(1);
            case (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift):
                return sidebar.SelectOpenSession(-1);
            case (Key.D0 or Key.NumPad0, ModifierKeys.Control):
                sidebar.IsDashboardSelected = true;
                return true;
            case (Key.D0 or Key.NumPad0, ModifierKeys.Control | ModifierKeys.Shift):
                if (!sidebar.Dashboard.CanBrief)
                    return false;
                sidebar.Dashboard.BriefCommand.Execute(null);
                return true;
            case (Key.F, ModifierKeys.Control):
                if (!searchChat())
                    focusSearch();
                return true;
            case (Key.F, ModifierKeys.Control | ModifierKeys.Shift):
                focusSearch();
                return true;
            default:
                return false;
        }
    }
}
