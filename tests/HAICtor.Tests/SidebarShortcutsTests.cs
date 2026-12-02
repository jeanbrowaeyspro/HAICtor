using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Raccourcis de la fenêtre : Ctrl+N et Ctrl+Tab / Ctrl+Maj+Tab sur la barre latérale.</summary>
public sealed class SidebarShortcutsTests
{
    [Fact]
    public void Ctrl_n_starts_a_session_in_the_selected_project_and_ctrl_tab_cycles_open_sessions()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var local = store.AddEnvironment(project, "Local", []);
        var distant = store.AddEnvironment(project, "Distant", []);
        var first = store.AddSession(project, distant, "S1");
        store.AddSession(project, distant, "S2");
        var third = store.AddSession(project, local, "S3");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        var started = new List<Session>();
        sidebar.SessionStartRequested += (_, session) => started.Add(session);

        Assert.False(sidebar.SelectOpenSession(1));

        sidebar.Select(first.Id);
        Assert.True(sidebar.NewSessionInSelectedProject());
        Assert.Equal(distant.Id, Assert.Single(started).EnvironmentId);
        sidebar.Select(project.Id);
        sidebar.NewSessionInSelectedProject();
        Assert.Equal(project.Environments[0].Id, started[1].EnvironmentId);

        foreach (var session in new[] { first, third })
            sidebar.UpdateSessionState(session, SessionState.Idle);
        sidebar.Select(first.Id);
        var order = new List<Session>();
        for (var i = 0; i < 2; i++)
        {
            sidebar.SelectOpenSession(1);
            order.Add(((SessionNode)sidebar.SelectedNode!).Session);
        }
        Assert.Equal([third, first], order);
        sidebar.SelectOpenSession(-1);
        Assert.Equal(order[0], ((SessionNode)sidebar.SelectedNode!).Session);
    }
}
