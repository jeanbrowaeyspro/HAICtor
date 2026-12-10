using System.Windows.Controls;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;
using HAICtor.Panels;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Tableau de bord : bandes, tri, durées, sélection depuis la barre latérale, résumé de fin de tour et rendu.</summary>
public sealed class DashboardTests
{
    [Fact]
    public void Sessions_go_to_their_band_waiting_sorted_by_oldest_wait()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var sessions = Enumerable.Range(1, 4).Select(i => store.AddSession(project, project.Environments[0], $"S{i}")).ToList();
        var clock = new ChatViewModelTests.TestClock(new DateTimeOffset(2026, 11, 17, 10, 0, 0, TimeSpan.Zero));
        var opened = new List<Session>();
        var dashboard = new DashboardViewModel(opened.Add, clock) { WaitReminder = () => TimeSpan.FromMinutes(10) };
        void Set(int index, SessionState state)
        {
            store.SetState(sessions[index], state);
            dashboard.Update([.. sessions.Select(s => new DashboardEntry(s, "Outil", null, null))]);
        }

        Assert.True(dashboard.IsEmpty);
        Set(2, SessionState.WaitingForInput);
        clock.Advance(TimeSpan.FromMinutes(12));
        Set(0, SessionState.WaitingForInput);
        Set(1, SessionState.Running);
        Set(3, SessionState.Idle);

        Assert.Equal(["S3", "S1"], dashboard.Waiting.Select(c => c.Name));
        Assert.Equal(["S2"], dashboard.Running.Select(c => c.Name));
        Assert.False(dashboard.HasFinished);
        Assert.Equal(SessionState.WaitingForInput, dashboard.DotState);
        Assert.Equal("waiting 12 min", dashboard.Waiting[0].Elapsed);
        Assert.Equal("waiting < 1 min", dashboard.Waiting[1].Elapsed);
        Assert.True(dashboard.Waiting[0].IsOverdue);
        Assert.False(dashboard.Waiting[1].IsOverdue);

        var card = dashboard.Waiting[0];
        Set(2, SessionState.Finished);
        Assert.Same(card, Assert.Single(dashboard.Finished));
        card.OpenCommand.Execute(null);
        Assert.Same(sessions[2], Assert.Single(opened));
    }

    [Fact]
    public async Task Status_update_sends_the_cards_to_the_summary_model_and_speaks_the_answer()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var waiting = store.AddSession(project, project.Environments[0], "Chariot");
        var running = store.AddSession(project, project.Environments[0], "Notice");
        var clock = new ChatViewModelTests.TestClock(new DateTimeOffset(2026, 11, 17, 10, 0, 0, TimeSpan.Zero));
        var model = "";
        var asked = new List<(string Model, string Prompt)>();
        string? answer = "**Chariot attend une autorisation.**\nNotice travaille.";
        var spoken = new List<string>();
        var dashboard = new DashboardViewModel(_ => { }, clock)
        {
            BriefingModel = () => model,
            Ask = (m, prompt) => { asked.Add((m, prompt)); return Task.FromResult<string?>(answer); },
            Speak = spoken.Add,
        };
        void Update() => dashboard.Update([new DashboardEntry(waiting, "Outil", null, null), new DashboardEntry(running, "Outil", null, null)]);

        // Sans modèle de résumé : bouton masqué, aucun appel.
        Update();
        Assert.False(dashboard.CanBrief);
        await dashboard.BriefAsync();
        Assert.Empty(asked);

        // Tableau vide : texte fixe lu sans appel.
        model = "haiku";
        Update();
        Assert.True(dashboard.CanBrief);
        await dashboard.BriefAsync();
        Assert.Empty(asked);
        Assert.Equal(Localizer.Instance["No session in progress"], dashboard.Briefing);
        Assert.Equal([dashboard.Briefing!], spoken);

        store.SetState(waiting, SessionState.WaitingForInput);
        store.SetSummary(waiting, new TurnSummary("Axes réglés.", "Valider la course.") { Say = "wants to delete the build folder" });
        store.SetState(running, SessionState.Running);
        Update();
        clock.Advance(TimeSpan.FromMinutes(14));
        await dashboard.BriefAsync();
        var (sentModel, prompt) = Assert.Single(asked);
        Assert.Equal("haiku", sentModel);
        Assert.Contains("Chariot (Outil): waiting for the user for 14 min, reason: answer finished; done: Axes réglés.; " +
            "left: Valider la course.; waits because it wants to delete the build folder", prompt);
        Assert.Contains("Notice (Outil): working for 14 min", prompt);
        Assert.Equal("Chariot attend une autorisation. Notice travaille.", dashboard.Briefing);
        Assert.Equal("Chariot attend une autorisation. Notice travaille.", spoken[^1]);
        Assert.False(dashboard.IsBriefing);

        // Échec : rien d'affiché ni de dit.
        answer = null;
        await dashboard.BriefAsync();
        Assert.Null(dashboard.Briefing);
        Assert.Equal(2, spoken.Count);
    }

    [Fact]
    public void Memory_and_context_updates_reach_the_card_without_rebuilding_the_dashboard()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var session = store.AddSession(project, project.Environments[0], "S1");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        sidebar.UpdateSessionState(session, SessionState.Running);
        var card = Assert.Single(sidebar.Dashboard.Running);
        Assert.Null(card.Resources);

        sidebar.UpdateSessionMemory(session, 850L * 1024 * 1024);
        sidebar.UpdateSessionContext(session, 42);

        Assert.Same(card, Assert.Single(sidebar.Dashboard.Running));
        Assert.Equal($"{SessionNode.MemoryText(850L * 1024 * 1024)} · {SessionNode.ContextText(42)}", card.Resources);
    }

    [Fact]
    public void Dashboard_row_and_tree_selection_exclude_each_other()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var session = store.AddSession(project, project.Environments[0], "S1");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        sidebar.Select(session.Id);

        sidebar.IsDashboardSelected = true;
        Assert.Null(sidebar.SelectedNode);
        sidebar.UpdateSessionState(session, SessionState.Running);
        Assert.Equal("S1", Assert.Single(sidebar.Dashboard.Running).Name);
        Assert.Equal("Outil", sidebar.Dashboard.Running[0].Place);

        sidebar.Dashboard.Running[0].OpenCommand.Execute(null);
        Assert.False(sidebar.IsDashboardSelected);
        Assert.Same(session, ((SessionNode)sidebar.SelectedNode!).Session);
    }

    [Fact]
    public void Dashboard_renders_in_french_dark()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var store = new WorkspaceStore(new AppPaths(temp.Path));
                var group = store.AddGroup(null, "Clients");
                var project = store.AddProject(group, "Scierie", @"C:\Scierie");
                var waiting = store.AddSession(project, project.Environments[0], "Réglage axes");
                var running = store.AddSession(project, project.Environments[0], "Notice");
                var finished = store.AddSession(project, project.Environments[0], "Câblage");
                using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
                var responder = new RecordingResponder();
                var chat = new ChatViewModel(new RecordingConsole(), responder);
                chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, PermissionPending: true),
                    [RelayPermission.FromHookInput(RelayInputs.Permission(), "p1", DateTimeOffset.Now, 1)!]);
                sidebar.Dashboard.ChatOf = id => id == waiting.Id ? chat : null;
                sidebar.Dashboard.BriefingModel = () => "haiku";
                store.SetSummary(waiting, new TurnSummary("Axes réglés.", "Valider la course.") { Risk = PermissionRisk.Delete });
                store.SetSummary(finished, new TurnSummary("Plan fait.", "Relire le plan."));
                sidebar.UpdateSessionState(finished, SessionState.Finished);
                sidebar.UpdateSessionState(waiting, SessionState.WaitingForInput);
                sidebar.UpdateSessionState(running, SessionState.Running);
                var view = new DashboardView { DataContext = sidebar.Dashboard };

                UiThread.Render(view, 760, 520, Path.Combine(captures, "dashboard_dark.png"));

                // Autorisation de la carte "À toi" : même carte et même réponse que dans le chat.
                var allow = ChatViewRenderTests.Descendants<Button>(view).Single(b => b.Content as string == "Autoriser");
                allow.Command.Execute(null);
                Assert.Equal([("p1", PermissionChoice.Allow)], responder.Calls);
                Assert.Empty(chat.Permissions);

                var texts = ChatViewRenderTests.Descendants<TextBlock>(view).Select(t => t.Text).ToList();
                Assert.Contains("À toi (1)", texts);
                Assert.Contains("Fais le point", texts);
                Assert.Contains("En cours (1)", texts);
                Assert.Contains("Clients / Scierie", texts);
                Assert.Contains("L'agent travaille…", texts);
                Assert.Contains("Fait : Axes réglés.", texts);
                Assert.Contains("Reste : Relire le plan.", texts);
                Assert.DoesNotContain("Reste : Valider la course.", texts);
                Assert.DoesNotContain("Fait : Plan fait.", texts);
                var badge = ChatViewRenderTests.Descendants<Border>(view).Single(b => b.Child is TextBlock { Text: "Suppression" });
                Assert.Equal(System.Windows.Visibility.Visible, badge.Visibility);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
