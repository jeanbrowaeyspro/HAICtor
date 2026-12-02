using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Sélection multiple de sessions (Ctrl+clic, Maj+clic) et actions groupées.</summary>
public sealed class SidebarMultiSelectTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly WorkspaceStore _store;
    private readonly Project _outil;
    private readonly Project _autre;
    private readonly Session _s1;
    private readonly Session _s2;
    private readonly Session _s3;
    private readonly ScriptedDialogs _dialogs = new();
    private readonly SidebarViewModel _sidebar;
    private readonly List<Session> _stopped = [];

    public SidebarMultiSelectTests()
    {
        _store = new WorkspaceStore(new AppPaths(_temp.Path));
        _outil = _store.AddProject(null, "Outil", @"C:\Outil");
        _autre = _store.AddProject(null, "Autre", @"C:\Autre");
        _s1 = _store.AddSession(_outil, _outil.Environments.Single(), "S1");
        _s2 = _store.AddSession(_outil, _outil.Environments.Single(), "S2");
        _s3 = _store.AddSession(_outil, _outil.Environments.Single(), "S3");
        _sidebar = new SidebarViewModel(_store, new AppSettings(), _dialogs);
        // Comme la zone centrale : l'arrêt est fait tout de suite et la session passe à terminée.
        _sidebar.SessionStopRequested += (_, s) =>
        {
            _stopped.Add(s);
            _sidebar.UpdateSessionState(s, SessionState.Ended);
        };
    }

    public void Dispose()
    {
        _sidebar.Dispose();
        _temp.Dispose();
    }

    private SessionNode Node(Session session) =>
        _sidebar.AllNodes().OfType<SessionNode>().Single(n => n.Session == session);

    private List<SessionNode> TreeSessions() =>
        _sidebar.Nodes.SelectMany(n => n.SelfAndDescendants()).OfType<SessionNode>().ToList();

    private List<Session> Marked() => _sidebar.AllNodes().OfType<SessionNode>().Where(n => n.IsMarked).Select(n => n.Session).ToList();

    private static void Run(TreeNode node, string header) => node.Actions.Single(a => a.Header == header).Command.Execute(null);

    [Fact]
    public void CtrlClick_AddsShownSessionFirst_AndGivesGroupedMenu_ThenToggles()
    {
        _sidebar.UpdateSessionState(_s1, SessionState.Running);
        _sidebar.Select(_s1.Id);

        _sidebar.ToggleMark(Node(_s2));

        Assert.Equal(2, _sidebar.MarkedCount);
        Assert.Equal([_s1, _s2], Marked().OrderBy(s => s.Name));
        Assert.Same(_s1, ((SessionNode)_sidebar.SelectedNode!).Session);
        Assert.Equal(["Stop (1)", "Archive (2)", "Delete (2)"], Node(_s2).Actions.Select(a => a.Header));
        Assert.Contains("Rename", Node(_s3).Actions.Select(a => a.Header));

        _sidebar.ToggleMark(Node(_s2));

        Assert.Equal([_s1], Marked());
        Assert.Contains("Rename", Node(_s1).Actions.Select(a => a.Header));
    }

    [Fact]
    public void ShiftClick_MarksShownSessionsBetweenLastClickedAndTarget()
    {
        var sessions = TreeSessions();
        _sidebar.Select(sessions[0].Session.Id);

        _sidebar.ExtendMarks(TreeSessions()[2]);

        Assert.Equal(TreeSessions().Select(n => n.Session), Marked());
    }

    [Fact]
    public void ShiftArrow_ExtendsAndShrinksTheMarksFromTheShownSession()
    {
        var sessions = TreeSessions().Select(n => n.Session).ToList();
        _sidebar.Select(sessions[0].Id);

        Assert.Same(sessions[1], _sidebar.ExtendMarksBy(1, archived: false)!.Session);
        _sidebar.ExtendMarksBy(1, archived: false);
        _sidebar.ExtendMarksBy(1, archived: false);
        Assert.Equal(sessions, Marked());

        _sidebar.ExtendMarksBy(-1, archived: false);
        Assert.Equal(sessions[..2], Marked());
        Assert.Same(sessions[0], ((SessionNode)_sidebar.SelectedNode!).Session);
        Assert.Null(_sidebar.ExtendMarksBy(1, archived: true));
    }

    [Fact]
    public void ShiftArrow_DoesNothingWhenNoSessionIsShown()
    {
        _sidebar.Select(null);

        Assert.Null(_sidebar.ExtendMarksBy(1, archived: false));
        Assert.Equal(0, _sidebar.MarkedCount);
    }

    [Fact]
    public void GroupedArchive_StopsRunningSessions_AndMovesSelectionToParent_ThenGroupedRestore()
    {
        _sidebar.UpdateSessionState(_s2, SessionState.Running);
        _sidebar.Select(_s1.Id);
        _sidebar.ToggleMark(Node(_s2));

        Assert.Equal(["Stop (1)", "Archive (2)", "Delete (2)"], Node(_s1).Actions.Select(a => a.Header));
        Run(Node(_s1), "Archive (2)");

        Assert.Equal([_s2], _stopped);
        Assert.True(_s1.IsArchived && _s2.IsArchived && !_s3.IsArchived);
        Assert.Equal(0, _sidebar.MarkedCount);
        Assert.IsType<ProjectNode>(_sidebar.SelectedNode);
        Assert.Equal(2, _sidebar.ArchivedNodes.Count);

        _sidebar.ToggleMark(_sidebar.ArchivedNodes[0]);
        _sidebar.ToggleMark(_sidebar.ArchivedNodes[1]);
        Assert.Equal(["Restore (2)", "Delete (2)"], _sidebar.ArchivedNodes[0].Actions.Select(a => a.Header));

        Run(_sidebar.ArchivedNodes[0], "Restore (2)");

        Assert.False(_s1.IsArchived || _s2.IsArchived);
        Assert.False(_sidebar.HasArchived);
        Assert.Equal(0, _sidebar.MarkedCount);
    }

    [Fact]
    public void GroupedDelete_AsksOnceWithTheNames_AndKeepsEverythingIfRefused()
    {
        _sidebar.Select(_s1.Id);
        _sidebar.ToggleMark(Node(_s3));
        _dialogs.Answers.Enqueue(false);

        Run(Node(_s3), "Delete (2)");

        Assert.Equal(3, _store.Sessions.Count);
        var question = Assert.Single(_dialogs.Questions);
        Assert.Contains("- S1", question);
        Assert.Contains("- S3", question);
        Assert.DoesNotContain("- S2", question);

        _dialogs.Answers.Enqueue(true);
        Run(Node(_s3), "Delete (2)");

        Assert.Equal([_s2], _store.Sessions);
        Assert.Equal(0, _sidebar.MarkedCount);
        Assert.IsType<ProjectNode>(_sidebar.SelectedNode);
    }

    [Fact]
    public void DraggingAMarkedSession_MovesAllMarkedSessions_AfterOneConfirmation()
    {
        var moves = new List<SessionMove>();
        _sidebar.SessionMoveRequested += (_, move) => moves.Add(move);
        _sidebar.Select(_s1.Id);
        _sidebar.ToggleMark(Node(_s2));
        var target = _sidebar.Nodes.OfType<ProjectNode>().Single(n => n.Project == _autre);

        Assert.True(_sidebar.CanDrop(Node(_s2), target));
        Assert.False(_sidebar.CanDrop(Node(_s2), Node(_s3)));
        _dialogs.Answers.Enqueue(true);
        _sidebar.Drop(Node(_s2), target);

        Assert.StartsWith("Move 2 sessions to the project \"Autre\", environment", Assert.Single(_dialogs.Questions));
        Assert.Equal([_s1, _s2], moves.Select(m => m.Session).OrderBy(s => s.Name));
        Assert.All(moves, m => Assert.Same(_autre, m.Project));
        Assert.Equal(0, _sidebar.MarkedCount);
    }

    [Fact]
    public void ChangingTheSearch_ClearsTheMarks()
    {
        _sidebar.Select(_s1.Id);
        _sidebar.ToggleMark(Node(_s2));

        _sidebar.Filter.SearchText = "S";

        Assert.Equal(0, _sidebar.MarkedCount);
        Assert.Empty(Marked());
    }
}
