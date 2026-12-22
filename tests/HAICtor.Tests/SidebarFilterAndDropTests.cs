using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Recherche, filtres et glisser-déposer de la barre latérale, déplacement de l'historique d'une session.</summary>
public sealed class SidebarFilterAndDropTests
{
    /// <summary>
    /// Clients > Scierie Été > Ligne (seul environnement "Local", non affiché) > Essai, et à la racine
    /// Divers > local > Autre, Divers > Distant (vide).
    /// </summary>
    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _temp = new();

        public Fixture()
        {
            Paths = new AppPaths(_temp.Path);
            Store = new WorkspaceStore(Paths);
            Clients = Store.AddGroup(null, "Clients");
            Scierie = Store.AddGroup(Clients, "Scierie Été");
            Ligne = Store.AddProject(Scierie, "Ligne", @"C:\Travail\Ligne");
            var ligneLocal = Ligne.Environments.Single();
            Store.UpdateEnvironment(ligneLocal, "Local", []);
            Essai = Store.AddSession(Ligne, ligneLocal, "Essai");
            Divers = Store.AddProject(null, "Divers", @"C:\Travail\Divers");
            var diversLocal = Divers.Environments.Single();
            Store.UpdateEnvironment(diversLocal, "local", []);
            Store.AddEnvironment(Divers, "Distant", []);
            Autre = Store.AddSession(Divers, diversLocal, "Autre");
            Sidebar = new SidebarViewModel(Store, Settings, Dialogs);
        }

        public AppPaths Paths { get; }
        public WorkspaceStore Store { get; }
        public AppSettings Settings { get; } = new();
        public ScriptedDialogs Dialogs { get; } = new();
        public SidebarViewModel Sidebar { get; }
        public Group Clients { get; }
        public Group Scierie { get; }
        public Project Ligne { get; }
        public Project Divers { get; }
        public Session Essai { get; }
        public Session Autre { get; }

        public SidebarFilter Filter => Sidebar.Filter;

        public TreeNode Node(WorkspaceItem item) => Sidebar.AllNodes().Single(n => n.Item == item);

        public TreeNode Node(string name) => Sidebar.AllNodes().Single(n => n.Name == name);

        public string[] Visible() => Sidebar.AllNodes().Where(n => n.IsVisible).Select(n => n.Name).ToArray();

        public static void Choose(FilterList list, object key) => list.Selected = list.Choices.Single(c => Equals(c.Key, key));

        public void Dispose()
        {
            Sidebar.Dispose();
            _temp.Dispose();
        }
    }

    [Fact]
    public void Search_ShowsSessionsFoundInTheirConversation_WithExcerpt_UntilTheTextChanges()
    {
        using var fixture = new Fixture();
        var filter = fixture.Filter;
        var earlier = Guid.NewGuid();
        fixture.Autre.EarlierClaudeSessionIds.Add(earlier);
        var at = DateTimeOffset.Now;

        filter.SearchText = "convoyeur";
        Assert.Empty(fixture.Visible());
        filter.SetContentHits("convoyeur", new Dictionary<Guid, SidebarFilter.TextHitView>
        {
            [earlier] = new("... le convoyeur aval", at),
            [fixture.Autre.ClaudeSessionId] = new("le convoyeur repart", at.AddMinutes(1)),
        });

        Assert.Equal(["Divers", "local", "Autre"], fixture.Visible());
        Assert.Equal("le convoyeur repart", fixture.Node(fixture.Autre).SearchExcerpt);
        Assert.Null(fixture.Node(fixture.Divers).SearchExcerpt);

        // Résultat d'une recherche dépassée : ignoré. Texte changé : les extraits disparaissent.
        filter.SetContentHits("convoy", new Dictionary<Guid, SidebarFilter.TextHitView> { [fixture.Essai.ClaudeSessionId] = new("x", at) });
        filter.SearchText = "Autre";
        Assert.Equal(["Divers", "local", "Autre"], fixture.Visible());
        Assert.Null(fixture.Node(fixture.Autre).SearchExcerpt);
    }

    [Fact]
    public void ContentSearch_AsksTheDatabaseAfterThreeCharacters_AndClearsBelow()
    {
        using var fixture = new Fixture();
        var asked = new List<string>();
        using var search = new SidebarContentSearch(fixture.Filter, text =>
        {
            lock (asked)
                asked.Add(text);
            return [new HAICtor.Core.Stats.TextHit(fixture.Essai.ClaudeSessionId.ToString(), "extrait", DateTimeOffset.Now)];
        });

        fixture.Filter.SearchText = "co";
        fixture.Filter.SearchText = "conv";
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (fixture.Node(fixture.Essai).SearchExcerpt is null && DateTime.UtcNow < deadline)
            Thread.Sleep(20);

        Assert.Equal(["conv"], asked);
        Assert.Equal("extrait", fixture.Node(fixture.Essai).SearchExcerpt);
        fixture.Filter.SearchText = "es";
        Assert.Null(fixture.Node(fixture.Essai).SearchExcerpt);
        Assert.Equal(["Clients", "Scierie Été", "Ligne", "Essai"], fixture.Visible());
    }

    [Fact]
    public void Search_IgnoresCaseAndAccents_AndRevealsAncestorsWithoutChangingSettings()
    {
        using var fixture = new Fixture();
        var filter = fixture.Filter;

        // Un groupe trouvé montre tout son contenu, ses ancêtres sont dépliés.
        filter.SearchText = "ete";
        Assert.Equal(["Clients", "Scierie Été", "Ligne", "Essai"], fixture.Visible());
        Assert.True(fixture.Node(fixture.Clients).IsExpanded);
        Assert.False(fixture.Node(fixture.Scierie).IsExpanded);

        // Une session trouvée : tout le chemin jusqu'à elle est déplié.
        filter.SearchText = "ESSAI";
        Assert.Equal(["Clients", "Scierie Été", "Ligne", "Essai"], fixture.Visible());
        Assert.All(new[] { "Clients", "Scierie Été", "Ligne" }, name => Assert.True(fixture.Node(name).IsExpanded));
        Assert.False(fixture.Node("Divers").IsExpanded);
        Assert.Empty(fixture.Settings.ExpandedNodes);

        filter.SearchText = "introuvable";
        Assert.Empty(fixture.Visible());
        Assert.True(fixture.Sidebar.HasNoMatch);

        // Échap ou "Effacer les filtres" : tout revient, replié comme avant.
        filter.Clear();
        Assert.Equal(fixture.Sidebar.AllNodes().Count(), fixture.Visible().Length);
        Assert.All(fixture.Sidebar.AllNodes(), n => Assert.False(n.IsExpanded));
        Assert.False(fixture.Sidebar.HasNoMatch);
        Assert.False(filter.IsActive);
    }

    [Fact]
    public void Filters_StateGroupProjectEnvironment_Combine()
    {
        using var fixture = new Fixture();
        var filter = fixture.Filter;
        Assert.Equal(["All states", "Waiting for your answer", "New reply", "Running", "Idle", "Ended"], filter.States.Choices.Select(c => c.Label));
        Assert.Equal(["All folders", "Clients", "Clients / Scierie Été"], filter.Groups.Choices.Select(c => c.Label));
        // Environnements de même nom à la casse près : un seul choix.
        Assert.Equal(["All environments", "Distant", "local"], filter.Environments.Choices.Select(c => c.Label));

        // État : seules les sessions comptent, la liste suit les changements d'état.
        Fixture.Choose(filter.States, SessionState.Running);
        Assert.True(fixture.Sidebar.HasNoMatch);
        fixture.Sidebar.UpdateSessionState(fixture.Autre, SessionState.Running);
        Assert.Equal(["Divers", "local", "Autre"], fixture.Visible());

        // Groupe et état combinés : aucune session en cours dans Clients.
        Fixture.Choose(filter.Groups, fixture.Clients.Id);
        Assert.Empty(fixture.Visible());
        Fixture.Choose(filter.States, SessionState.Ended);
        Assert.Equal(["Clients", "Scierie Été", "Ligne", "Essai"], fixture.Visible());

        // Environnement par nom, sans tenir compte de la casse, sur tous les projets, affiché ou non (Ligne).
        filter.Clear();
        Fixture.Choose(filter.Environments, "local");
        Assert.Equal(["Clients", "Scierie Été", "Ligne", "Essai", "Divers", "local", "Autre"], fixture.Visible());
        Fixture.Choose(filter.Projects, fixture.Divers.Id);
        Assert.Equal(["Divers", "local", "Autre"], fixture.Visible());

        // Le choix est gardé quand l'arbre est reconstruit.
        fixture.Sidebar.Rebuild();
        Assert.Equal(fixture.Divers.Id, filter.Projects.Key);
        Assert.Equal(["Divers", "local", "Autre"], fixture.Visible());
    }

    [Fact]
    public void DropGroupsAndProjects_RefusesCyclesAndPersists()
    {
        using var fixture = new Fixture();
        var sidebar = fixture.Sidebar;
        var clients = fixture.Node(fixture.Clients);
        var scierie = fixture.Node(fixture.Scierie);

        Assert.False(sidebar.CanDrop(clients, clients));
        Assert.False(sidebar.CanDrop(clients, scierie));
        Assert.False(sidebar.CanDrop(clients, null));
        Assert.False(sidebar.CanDrop(scierie, clients));
        Assert.False(sidebar.CanDrop(clients, fixture.Node(fixture.Divers)));
        Assert.False(sidebar.CanDrop(fixture.Node("local"), clients));

        // Projet de la racine dans un groupe, puis sous-groupe sorti à la racine.
        sidebar.Drop(fixture.Node(fixture.Divers), scierie);
        Assert.Contains(fixture.Divers, fixture.Scierie.Projects);
        Assert.DoesNotContain(fixture.Divers, fixture.Store.Workspace.Projects);
        Assert.IsType<ProjectNode>(sidebar.SelectedNode);
        sidebar.Drop(fixture.Node(fixture.Scierie), null);
        Assert.Contains(fixture.Scierie, fixture.Store.Workspace.Groups);
        Assert.Empty(fixture.Clients.Groups);

        // Scierie Été n'est plus dans Clients : Clients peut maintenant y être rangé.
        Assert.True(sidebar.CanDrop(fixture.Node(fixture.Clients), fixture.Node(fixture.Scierie)));

        var reloaded = new WorkspaceStore(fixture.Paths).Workspace;
        Assert.Equal(["Clients", "Scierie Été"], reloaded.Groups.Select(g => g.Name));
        Assert.Equal("Divers", Assert.Single(reloaded.Groups[1].Projects, p => p.Id == fixture.Divers.Id).Name);
        Assert.Empty(reloaded.Projects);
    }

    [Fact]
    public void Reorder_BeforeAfterAndShift_KeepUnclassifiedLast_AndPersist()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var sidebar = fixture.Sidebar;
        var unclassified = store.UnclassifiedGroup("Non classées");
        var atelier = store.AddGroup(null, "Atelier");
        var banc = store.AddProject(fixture.Scierie, "Banc", @"C:\Travail\Banc");
        sidebar.Rebuild();
        string[] Root() => sidebar.Nodes.Select(n => n.Name).ToArray();
        string[] Headers(WorkspaceItem item) => fixture.Node(item).Actions.Select(a => a.Header).ToArray();

        // Un groupe créé après "Non classées" passe avant, et "Non classées" s'affiche après les projets de la racine.
        Assert.Equal(["Clients", "Atelier", "Divers", "Non classées"], Root());
        Assert.False(sidebar.CanDrop(fixture.Node(unclassified), fixture.Node(fixture.Clients)));
        Assert.False(sidebar.CanDrop(fixture.Node(unclassified), fixture.Node(fixture.Clients), DropPlacement.Before));
        Assert.DoesNotContain("Move up", Headers(unclassified));
        Assert.False(sidebar.CanDrop(fixture.Node(atelier), fixture.Node(unclassified), DropPlacement.After));

        sidebar.Drop(fixture.Node(atelier), fixture.Node(fixture.Clients), DropPlacement.Before);
        Assert.Equal(["Atelier", "Clients", "Divers", "Non classées"], Root());
        Assert.False(sidebar.CanDrop(fixture.Node(atelier), fixture.Node(fixture.Clients), DropPlacement.Before));
        sidebar.Drop(fixture.Node(atelier), fixture.Node(unclassified), DropPlacement.Before);
        Assert.Equal(["Clients", "Atelier", "Divers", "Non classées"], Root());

        // Monter et Descendre seulement quand la place peut changer.
        Assert.Equal(["New session", "Open the sessions folder", "Folder CLAUDE.md", "New folder", "New project", "Move to...", "Move up", "Rename", "Delete"], Headers(atelier));
        fixture.Node(atelier).Actions.Single(a => a.Header == "Move up").Command.Execute(null);
        Assert.Equal(["Atelier", "Clients", "Divers", "Non classées"], Root());
        Assert.Equal(["New session", "Open the sessions folder", "Folder CLAUDE.md", "New folder", "New project", "Move to...", "Move down", "Rename", "Delete"], Headers(atelier));

        // Projet contre un groupe : en tête des projets du parent. Entre deux projets : à sa place.
        sidebar.Drop(fixture.Node(fixture.Divers), fixture.Node(fixture.Scierie), DropPlacement.After);
        Assert.Equal([fixture.Divers], fixture.Clients.Projects);
        sidebar.Drop(fixture.Node(banc), fixture.Node(fixture.Ligne), DropPlacement.Before);
        Assert.Equal(["Banc", "Ligne"], fixture.Scierie.Projects.Select(p => p.Name));
        Assert.Same(banc, sidebar.SelectedNode?.Item);

        // Ordre enregistré, et "Non classées" remis en dernier s'il ne l'était pas (fichier d'une version antérieure).
        store.Workspace.Groups.Add(new Group { Name = "Ancien" });
        store.Save();
        var reloaded = new WorkspaceStore(fixture.Paths).Workspace;
        Assert.Equal(["Atelier", "Clients", "Ancien", "Non classées"], reloaded.Groups.Select(g => g.Name));
        Assert.Equal(["Banc", "Ligne"], reloaded.AllGroups().Single(g => g.Id == fixture.Scierie.Id).Projects.Select(p => p.Name));
    }

    [Fact]
    public void NewGroup_ProposesClickedGroup_AndPlacesItWhereChosen()
    {
        using var fixture = new Fixture();
        fixture.Store.UnclassifiedGroup("Non classées");
        fixture.Sidebar.Rebuild();

        // Menu de Scierie Été : ce groupe est proposé, le premier niveau est choisi à la place.
        fixture.Dialogs.Answers.Enqueue(("Hangar", 0));
        fixture.Node(fixture.Scierie).Actions.Single(a => a.Header == "New folder").Command.Execute(null);
        var (places, selected) = Assert.Single(fixture.Dialogs.PlaceChoices);
        Assert.Equal(["(top level)", "Clients", "Clients / Scierie Été", "Non classées"], places);
        Assert.Equal(2, selected);
        Assert.Equal(["Clients", "Hangar", "Divers", "Non classées"], fixture.Sidebar.Nodes.Select(n => n.Name));

        // Bouton de la barre d'outils : groupe de l'élément sélectionné proposé, gardé tel quel.
        fixture.Sidebar.Select(fixture.Ligne.Id);
        fixture.Dialogs.Answers.Enqueue("Poste");
        fixture.Sidebar.NewGroupCommand.Execute(null);
        Assert.Equal(["Poste"], fixture.Scierie.Groups.Select(g => g.Name));
    }

    [Fact]
    public void MistralSession_HasNeitherRemoteControlNorMove()
    {
        using var fixture = new Fixture();
        Assert.Contains(fixture.Node(fixture.Essai).Actions, action => action.Header == "Remote Control");

        fixture.Store.SetProvider(fixture.Essai, SessionProvider.Mistral);
        fixture.Sidebar.Rebuild();
        var essai = fixture.Node(fixture.Essai);
        Assert.DoesNotContain(essai.Actions, action => action.Header == "Remote Control");
        Assert.Contains(essai.Actions, action => action.Header == "Rename");
        Assert.False(fixture.Sidebar.CanDrop(essai, fixture.Node("Distant")));
        Assert.False(fixture.Sidebar.CanDrop(essai, fixture.Node(fixture.Clients)));
    }

    [Fact]
    public void DropSession_ChoosesEnvironmentAndAsksConfirmation()
    {
        using var fixture = new Fixture();
        var sidebar = fixture.Sidebar;
        var moves = new List<SessionMove>();
        sidebar.SessionMoveRequested += (_, move) => moves.Add(move);
        var essai = fixture.Node(fixture.Essai);

        Assert.False(sidebar.CanDrop(essai, essai.Parent));
        Assert.False(sidebar.CanDrop(essai, fixture.Node(fixture.Ligne)));
        Assert.True(sidebar.CanDrop(essai, fixture.Node(fixture.Clients)));
        Assert.False(sidebar.CanDrop(essai, null));
        Assert.True(sidebar.CanDrop(essai, fixture.Node("Distant")));
        Assert.True(sidebar.CanDrop(essai, fixture.Node(fixture.Autre)));

        // Refus de la confirmation : rien ne bouge.
        fixture.Dialogs.Answers.Enqueue(false);
        sidebar.Drop(essai, fixture.Node(fixture.Divers));
        Assert.Empty(moves);

        // Sur un projet : l'environnement de même nom (sans tenir compte de la casse), pas le premier.
        fixture.Dialogs.Answers.Enqueue(true);
        sidebar.Drop(essai, fixture.Node(fixture.Divers));
        var move = Assert.Single(moves);
        Assert.Same(fixture.Essai, move.Session);
        Assert.Same(fixture.Divers, move.Project);
        Assert.Equal("local", move.Environment.Name);

        // Sur un projet à un seul environnement, ou sur une de ses sessions : cet environnement.
        var autre = fixture.Node(fixture.Autre);
        Assert.True(sidebar.CanDrop(autre, essai));
        fixture.Dialogs.Answers.Enqueue(true);
        sidebar.Drop(autre, fixture.Node(fixture.Ligne));
        Assert.Same(fixture.Ligne, moves[^1].Project);
        Assert.Same(fixture.Ligne.Environments.Single(), moves[^1].Environment);
    }

    [Fact]
    public void TranscriptMover_MovesFileAndSessionFolder_AndRefusesOccupiedDestination()
    {
        using var temp = new TempDirectory();
        var id = Guid.NewGuid();
        var sourceRoot = Path.Combine(temp.Path, "config-a", "projects");
        var targetRoot = Path.Combine(temp.Path, "config-b", "projects");
        const string sourceFolder = @"C:\Travail\Ancien";
        const string targetFolder = @"C:\Travail\Nouveau";
        var mover = new TranscriptMover { Attempts = 1 };

        // Rien à déplacer : pas d'erreur.
        mover.Move(id, sourceRoot, sourceFolder, targetRoot, targetFolder);
        Assert.False(Directory.Exists(targetRoot));

        var source = TranscriptLocator.Expected(sourceRoot, sourceFolder, id);
        var sourceDirectory = TranscriptLocator.SessionFolder(source, id);
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "subagents"));
        File.WriteAllText(source, "{}\n");
        File.WriteAllText(Path.Combine(sourceDirectory, "subagents", "agent.jsonl"), "{}\n");

        mover.Move(id, sourceRoot, sourceFolder, targetRoot, targetFolder);
        var target = TranscriptLocator.Expected(targetRoot, targetFolder, id);
        Assert.False(File.Exists(source));
        Assert.False(Directory.Exists(sourceDirectory));
        Assert.Equal("{}\n", File.ReadAllText(target));
        Assert.True(File.Exists(Path.Combine(TranscriptLocator.SessionFolder(target, id), "subagents", "agent.jsonl")));

        // Retour vers une place occupée : refus, rien ne bouge.
        File.WriteAllText(source, "autre");
        Assert.Throws<IOException>(() => mover.Move(id, targetRoot, targetFolder, sourceRoot, sourceFolder));
        Assert.True(File.Exists(target));
        Assert.Equal("autre", File.ReadAllText(source));
    }

    [Fact]
    public void TranscriptMover_CopyFailingHalfway_LeavesNothingBehind_AndCanBeRetried()
    {
        using var temp = new TempDirectory();
        var id = Guid.NewGuid();
        var sourceRoot = Path.Combine(temp.Path, "config-a", "projects");
        var targetRoot = Path.Combine(temp.Path, "config-b", "projects");
        const string sourceFolder = @"C:\Travail\Ancien";
        const string targetFolder = @"C:\Travail\Nouveau";
        // Copie d'un disque à l'autre simulée : un fichier verrouillé la fait échouer après le premier fichier.
        var mover = new TranscriptMover { Attempts = 2, RetryDelay = TimeSpan.Zero, SameVolume = (_, _) => false };
        var source = TranscriptLocator.Expected(sourceRoot, sourceFolder, id);
        var sourceDirectory = TranscriptLocator.SessionFolder(source, id);
        Directory.CreateDirectory(sourceDirectory);
        File.WriteAllText(source, "{}\n");
        File.WriteAllText(Path.Combine(sourceDirectory, "a.jsonl"), "a");
        var locked = Path.Combine(sourceDirectory, "b.jsonl");
        File.WriteAllText(locked, "b");
        var target = TranscriptLocator.Expected(targetRoot, targetFolder, id);

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => mover.Move(id, sourceRoot, sourceFolder, targetRoot, targetFolder));
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(target));
        Assert.False(Directory.Exists(TranscriptLocator.SessionFolder(target, id)));

        mover.Move(id, sourceRoot, sourceFolder, targetRoot, targetFolder);
        Assert.False(Directory.Exists(sourceDirectory));
        Assert.Equal("b", File.ReadAllText(Path.Combine(TranscriptLocator.SessionFolder(target, id), "b.jsonl")));
    }
}
