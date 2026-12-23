using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Réponses préparées à l'avance pour les dialogues, dans l'ordre où ils sont demandés.</summary>
internal sealed class ScriptedDialogs : IDialogs
{
    public Queue<object?> Answers { get; } = new();

    public List<string> Errors { get; } = [];

    /// <summary>Messages des questions posées (Confirm et AskYesNo), dans l'ordre.</summary>
    public List<string> Questions { get; } = [];

    public bool Confirm(string title, string message)
    {
        Questions.Add(message);
        return (bool)Answers.Dequeue()!;
    }

    public bool AskYesNo(string title, string message)
    {
        Questions.Add(message);
        return (bool)Answers.Dequeue()!;
    }

    public void ShowError(string title, string message) => Errors.Add(message);

    public int? Choose(string title, string message, IReadOnlyList<string> choices)
    {
        Questions.Add(message);
        return (int?)Answers.Dequeue();
    }

    public string? AskText(string title, string label, string initialValue) => (string?)Answers.Dequeue();

    /// <summary>Emplacements proposés et emplacement choisi d'avance, à chaque demande de nom et d'emplacement.</summary>
    public List<(IReadOnlyList<string> Places, int Selected)> PlaceChoices { get; } = [];

    /// <summary>Réponse préparée : un nom seul garde l'emplacement choisi d'avance, sinon (nom, emplacement) ou null.</summary>
    public (string Name, int Place)? AskNameAndPlace(string title, string label, string placeLabel, IReadOnlyList<string> places, int selected)
    {
        PlaceChoices.Add((places, selected));
        var answer = Answers.Dequeue();
        return answer is string name ? (name, selected) : ((string, int)?)answer;
    }

    /// <summary>Réponse préparée : index de l'emplacement, ou null. Emplacements proposés notés dans <see cref="PlaceChoices"/>.</summary>
    public int? ChoosePlace(string title, string label, IReadOnlyList<string> places, int selected)
    {
        PlaceChoices.Add((places, selected));
        return (int?)Answers.Dequeue();
    }

    public (string Name, string Variables)? EditEnvironment(string title, string name, string variables) =>
        ((string, string)?)Answers.Dequeue();

    /// <summary>Réponse préparée : action sur l'éditeur (modifications de l'utilisateur) puis validation, ou false.</summary>
    public bool EditPermissions(string title, HAICtor.Core.ClaudeCode.PermissionsEditor editor)
    {
        if (Answers.Dequeue() is not Action<HAICtor.Core.ClaudeCode.PermissionsEditor> edit)
            return false;
        edit(editor);
        return true;
    }

    public string? ChooseFolder(string title, string? initialFolder) => (string?)Answers.Dequeue();
}

public sealed class SidebarViewModelTests
{
    private static MenuAction Action(TreeNode node, string header) => node.Actions.Single(a => a.Header == header);

    [Fact]
    public void Commands_BuildTreeAndPersistIt()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var settings = new AppSettings();
        var dialogs = new ScriptedDialogs();
        using var sidebar = new SidebarViewModel(new WorkspaceStore(paths), settings, dialogs);
        Session? started = null;
        sidebar.SessionStartRequested += (_, s) => started = s;
        Assert.True(sidebar.IsEmpty);

        dialogs.Answers.Enqueue("Client");
        sidebar.NewGroupCommand.Execute(null);
        // Le groupe créé est sélectionné : le projet suivant s'y range, nom proposé = nom du dossier.
        dialogs.Answers.Enqueue(@"C:\Travail\Scierie\");
        dialogs.Answers.Enqueue("Scierie");
        sidebar.NewProjectCommand.Execute(null);
        var project = Assert.IsType<ProjectNode>(sidebar.SelectedNode);
        Assert.IsType<GroupNode>(project.Parent);
        Assert.Equal(@"C:\Travail\Scierie\", settings.LastFolder);

        // Le projet est créé avec son environnement, du même nom, dont l'étage n'est pas affiché.
        var single = project.SingleEnvironment!;
        Assert.Equal("Scierie", single.Name);
        Assert.Empty(project.Children);
        Assert.Equal(["New session", "Edit environment", "New environment", "Change folder...", "Move to...", "Rename", "Delete"],
            project.Actions.Select(a => a.Header));
        Assert.True(sidebar.Open(project));
        var first = Assert.IsType<SessionNode>(sidebar.SelectedNode);
        Assert.Same(project.Project, Assert.IsType<ProjectNode>(first.Parent).Project);
        Assert.Same(single, first.Environment);
        Assert.Same(first.Session, started);

        // Avec un deuxième environnement, les environnements réapparaissent comme sous-niveaux.
        // Une ligne incorrecte redemande la saisie avec un message d'erreur.
        dialogs.Answers.Enqueue(("Local", "MAUVAIS"));
        dialogs.Answers.Enqueue(("Local", "MODE=essai"));
        Action(project, "New environment").Command.Execute(null);
        Assert.Single(dialogs.Errors);
        var environment = Assert.IsType<EnvironmentNode>(sidebar.SelectedNode);
        Assert.Equal("essai", environment.Environment.Variables["MODE"]);
        project = environment.OwningProject!;
        Assert.Equal(["Scierie", "Local"], project.Children.Select(c => c.Name));
        Assert.Equal(["New environment", "Change folder...", "Move to...", "Rename", "Delete"], project.Actions.Select(a => a.Header));
        Assert.False(sidebar.Open(project));

        Action(environment, "New session").Command.Execute(null);
        var session = Assert.IsType<SessionNode>(sidebar.SelectedNode);
        Assert.Same(session.Session, started);
        Assert.Equal("Start", session.Actions[0].Header);
        Assert.Equal("Scierie", sidebar.CurrentProjectName);
        Assert.Equal("Client/Scierie", sidebar.CurrentProjectPath);
        Assert.True(project.IsExpanded && environment.IsExpanded);

        sidebar.UpdateSessionState(session.Session, SessionState.WaitingForInput);
        Assert.Equal("Waiting for your answer", session.Detail);
        Assert.Equal("Stop", session.Actions[0].Header);

        using var reloaded = new SidebarViewModel(new WorkspaceStore(paths), settings, new ScriptedDialogs());
        var reloadedSession = reloaded.AllNodes().OfType<SessionNode>().Single(s => s.Item.Id == session.Item.Id);
        Assert.Equal("Resume", reloadedSession.Actions[0].Header);
        Assert.True(reloadedSession.Parent!.IsExpanded);
    }

    [Fact]
    public void Delete_AsksConfirmation_StopsRunningSessions_AndKeepsParentSelected()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var environment = store.AddEnvironment(project, "Local", []);
        var session = store.AddSession(project, environment, "S1");
        var dialogs = new ScriptedDialogs();
        using var sidebar = new SidebarViewModel(store, new AppSettings(), dialogs);
        sidebar.UpdateSessionState(session, SessionState.Running);
        var stopped = new List<Session>();
        sidebar.SessionStopRequested += (_, s) => stopped.Add(s);
        var environmentNode = sidebar.AllNodes().OfType<EnvironmentNode>().Single(e => e.Environment == environment);

        dialogs.Answers.Enqueue(false);
        Action(environmentNode, "Delete").Command.Execute(null);
        Assert.Single(store.Sessions);

        // Le projet revient à un seul environnement : l'étage n'est plus affiché.
        dialogs.Answers.Enqueue(true);
        Action(environmentNode, "Delete").Command.Execute(null);
        Assert.Empty(store.Sessions);
        Assert.Equal([session], stopped);
        var projectNode = Assert.IsType<ProjectNode>(sidebar.SelectedNode);
        Assert.Same(project, projectNode.Project);
        Assert.Empty(projectNode.Children);
    }

    [Fact]
    public void MostUrgent_PrefersWaitingThenFinishedThenRunningThenIdleThenEnded()
    {
        Assert.Null(SessionStateRollup.MostUrgent([]));
        Assert.Equal(SessionState.Ended, SessionStateRollup.MostUrgent([SessionState.Ended, SessionState.Ended]));
        Assert.Equal(SessionState.Idle, SessionStateRollup.MostUrgent([SessionState.Ended, SessionState.Idle]));
        Assert.Equal(SessionState.Running, SessionStateRollup.MostUrgent([SessionState.Idle, SessionState.Running]));
        Assert.Equal(SessionState.Finished, SessionStateRollup.MostUrgent([SessionState.Running, SessionState.Finished]));
        Assert.Equal(SessionState.WaitingForInput,
            SessionStateRollup.MostUrgent([SessionState.Finished, SessionState.WaitingForInput, SessionState.Ended]));
        Assert.Equal("A session has a new reply", SessionStateRollup.ToolTip(SessionState.Finished));
        Assert.Equal("No session is working", SessionStateRollup.ToolTip(SessionState.Idle));
    }

    [Fact]
    public void CollapsedNodes_ShowMostUrgentSession_AndWaitingIsTracked()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var group = store.AddGroup(null, "Clients");
        var project = store.AddProject(group, "Scierie", @"C:\Scierie");
        var environment = project.Environments.Single();
        var first = store.AddSession(project, environment, "S1");
        var second = store.AddSession(project, environment, "S2");
        store.AddProject(null, "Vide", @"C:\Vide");
        var settings = new AppSettings();
        settings.ExpandedNodes.Add(group.Id);
        using var sidebar = new SidebarViewModel(store, settings, new ScriptedDialogs());
        var groupNode = sidebar.AllNodes().OfType<GroupNode>().Single();
        var projectNode = sidebar.AllNodes().OfType<ProjectNode>().Single(p => p.Name == "Scierie");
        var notified = new List<string?>();
        projectNode.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        // Déplié : pas de pastille. Replié : la plus urgente de ses sessions. Sans session : pas de pastille.
        Assert.Null(groupNode.DotState);
        Assert.Equal(SessionState.Ended, projectNode.DotState);
        Assert.Null(sidebar.AllNodes().OfType<ProjectNode>().Single(p => p.Name == "Vide").DotState);
        Assert.False(sidebar.HasWaitingSession);

        sidebar.UpdateSessionState(first, SessionState.Running);
        Assert.Equal(SessionState.Running, projectNode.DotState);
        Assert.Contains(nameof(TreeNode.DotState), notified);
        sidebar.UpdateSessionState(second, SessionState.WaitingForInput);
        Assert.Equal(SessionState.WaitingForInput, projectNode.DotState);
        Assert.Equal("A session is waiting for your answer", projectNode.DotToolTip);
        Assert.True(sidebar.HasWaitingSession);

        groupNode.IsExpanded = false;
        Assert.Equal(SessionState.WaitingForInput, groupNode.DotState);
        projectNode.IsExpanded = true;
        Assert.Null(projectNode.DotState);
        Assert.Equal(SessionState.Running, sidebar.AllNodes().OfType<SessionNode>().Single(s => s.Session == first).DotState);

        sidebar.UpdateSessionState(second, SessionState.Ended);
        Assert.False(sidebar.HasWaitingSession);
        Assert.Equal(SessionState.Running, groupNode.DotState);
    }

    [Fact]
    public void LanguageChange_TranslatesMenusAndStates()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        store.AddSession(project, project.Environments.Single(), "S1");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        try
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            var session = sidebar.AllNodes().OfType<SessionNode>().Single();
            Assert.Equal("Terminée", session.Detail);
            Assert.Equal("Lancer", session.Actions[0].Header);
        }
        finally
        {
            Localizer.Instance.SetLanguage(LanguageChoice.English);
        }
    }

    [Fact]
    public void NewSession_WithFirstMessage_IsStartedWithItAndNamedByClaude()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        var plain = 0;
        (Session Session, string Prompt)? started = null;
        sidebar.SessionStartRequested += (_, _) => plain++;
        sidebar.SessionStartWithPromptRequested += (_, start) => started = start;

        var session = sidebar.StartNewSession(project, project.Environments.Single(), null, "Ajoute un axe");

        Assert.Equal(0, plain);
        Assert.Equal((session, "Ajoute un axe"), started);
        Assert.False(session.NameChosen);
    }

    [Fact]
    public void Duplicate_IsPlacedUnderItsSourceStartedAndSelected()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var environment = project.Environments.Single();
        var source = store.AddSession(project, environment, "Axe");
        store.AddSession(project, environment, "Suivante");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        Session? started = null;
        sidebar.SessionStartRequested += (_, session) => started = session;
        var copyId = Guid.NewGuid();

        var copy = sidebar.StartDuplicate(source, copyId.ToString());

        Assert.Equal(["Axe", "Axe (copy)", "Suivante"], store.SessionsOf(environment).Select(session => session.Name));
        Assert.Equal((copyId, false, environment.Id), (copy.ClaudeSessionId, copy.NeverStarted, copy.EnvironmentId));
        Assert.Same(copy, started);
        Assert.Same(copy, Assert.IsType<SessionNode>(sidebar.SelectedNode).Session);
    }
}
