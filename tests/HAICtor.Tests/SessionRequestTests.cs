using System.Text.Json;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Requests;
using HAICtor.Core.Sessions;

namespace HAICtor.Tests;

/// <summary>Demandes de session d'autres logiciels, sur un dossier d'échange temporaire et une horloge de test.</summary>
[Collection(nameof(ModelCatalog))]
public sealed class SessionRequestTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly Clock _clock = new(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero));
    private readonly Target _target = new();
    private readonly SessionRequestChannel _channel;

    public SessionRequestTests()
    {
        _channel = new SessionRequestChannel(Path.Combine(_temp.Path, "Sessions"), "1.0.11", _target, _clock);
    }

    public void Dispose() => _temp.Dispose();

    private string Project()
    {
        var folder = Path.Combine(_temp.Path, "Projet");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Demande écrite comme le demandeur, datée de l'horloge de test moins <paramref name="age"/>.</summary>
    private Guid WriteRequest(object request, TimeSpan age = default)
    {
        Directory.CreateDirectory(_channel.Directory);
        var id = Guid.NewGuid();
        var file = Path.Combine(_channel.Directory, id + ".json");
        File.WriteAllText(file, JsonSerializer.Serialize(request));
        File.SetLastWriteTimeUtc(file, (_clock.Now - age).UtcDateTime);
        return id;
    }

    private JsonElement Answer(Guid id)
    {
        Assert.False(File.Exists(Path.Combine(_channel.Directory, id + ".encours")));
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_channel.Directory, id + ".reponse.json")));
        return document.RootElement.Clone();
    }

    private const string Local = @"C:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions";

    [Theory]
    [InlineData(@"Z:\Users\jeanb\Projets\Affaire", @"Z:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions", @"C:\Users\jeanb\Projets\Affaire")]
    [InlineData(@"\\VBOXSVR\C_DRIVE\Users\jeanb\Projets", @"\\VBOXSVR\C_DRIVE\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions", @"C:\Users\jeanb\Projets")]
    [InlineData("z:/users/JEANB/Projets/Affaire", "Z:/Users/jeanb/appdata/local/haictor/echanges/sessions", @"C:\users\JEANB\Projets\Affaire")]
    [InlineData(@"Z:\Users", @"Z:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions", @"C:\Users")]
    [InlineData(@"Z:\", @"Z:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions", @"C:\")]
    [InlineData(@"Y:\Projets\Affaire", @"Z:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions", @"Y:\Projets\Affaire")]
    [InlineData(@"Z:\Projets\Affaire", null, @"Z:\Projets\Affaire")]
    [InlineData(@"Z:\Projets\Affaire", "", @"Z:\Projets\Affaire")]
    public void Folder_is_translated_from_the_exchange_folders(string folder, string? requesterExchange, string expected) =>
        Assert.Equal(expected, PathTranslation.Apply(folder, requesterExchange, Local, _ => false));

    [Fact]
    public void Existing_folder_is_kept_as_is() =>
        Assert.Equal(@"Z:\Autre", PathTranslation.Apply(@"Z:\Autre", @"Z:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions", Local, _ => true));

    /// <summary>Chemin tel que le verrait une machine virtuelle qui monte le disque de ce poste en Y:\.</summary>
    private static string Seen(string path) => @"Y:\" + Path.GetRelativePath(Path.GetPathRoot(path)!, path);

    [Fact]
    public void Open_request_starts_a_session_and_answers_with_its_id()
    {
        var project = Project();
        var id = WriteRequest(new { action = "OpenSession", folder = Seen(project), title = "TwinCAT", origin = "TwinCATPlus", machine = "VM-TC", exchange = Seen(_channel.Directory) });

        _channel.Step(true);

        var request = Assert.Single(_target.Opened);
        Assert.Equal(new SessionOpenRequest(project, "TwinCAT", "TwinCATPlus", "VM-TC"), request);
        var answer = Answer(id);
        Assert.True(answer.GetProperty("ok").GetBoolean());
        Assert.Equal(_target.SessionId.ToString(), answer.GetProperty("sessionId").GetString());
        Assert.Equal("TwinCAT", answer.GetProperty("title").GetString());
        Assert.True(File.Exists(_channel.HeartbeatFile));
    }

    [Fact]
    public void Open_request_passes_the_first_message()
    {
        var project = Project();
        WriteRequest(new { action = "OpenSession", folder = project, origin = "TwinCATPlus", prompt = "Ajoute un axe\nau chariot " });

        _channel.Step(true);

        Assert.Equal(new SessionOpenRequest(project, "", "TwinCATPlus", "", "Ajoute un axe\nau chariot"), Assert.Single(_target.Opened));
    }

    [Fact]
    public void Bad_requests_are_refused_and_old_ones_dropped()
    {
        var missing = WriteRequest(new { action = "OpenSession", folder = @"Q:\Absent", origin = "TwinCATPlus" });
        var absent = Path.Combine(_temp.Path, "Absent");
        var shown = WriteRequest(new { action = "OpenSession", folder = Seen(absent), origin = "x", exchange = Seen(_channel.Directory) });
        var unknown = WriteRequest(new { action = "Reboot" });
        var old = WriteRequest(new { action = "OpenSession", folder = Project() }, TimeSpan.FromSeconds(31));
        File.WriteAllText(Path.Combine(_channel.Directory, Guid.NewGuid() + ".reponse.json"), "{}");

        _channel.Step(true);

        Assert.Contains(@"Q:\Absent", Answer(missing).GetProperty("message").GetString());
        Assert.Contains($"{Seen(absent)} -> {absent}", Answer(shown).GetProperty("message").GetString());
        Assert.False(Answer(missing).GetProperty("ok").GetBoolean());
        Assert.False(Answer(unknown).GetProperty("ok").GetBoolean());
        Assert.False(File.Exists(Path.Combine(_channel.Directory, old + ".encours")));
        Assert.False(File.Exists(Path.Combine(_channel.Directory, old + ".reponse.json")));
        Assert.Empty(_target.Opened);
    }

    [Fact]
    public void Answer_left_by_a_requester_that_gave_up_is_removed()
    {
        Directory.CreateDirectory(_channel.Directory);
        var abandoned = Path.Combine(_channel.Directory, Guid.NewGuid() + ".reponse.json");
        var recent = Path.Combine(_channel.Directory, Guid.NewGuid() + ".reponse.json");
        File.WriteAllText(abandoned, "{}");
        File.WriteAllText(recent, "{}");
        File.SetLastWriteTimeUtc(abandoned, (_clock.Now - SessionRequestChannel.AbandonedAnswerAge - TimeSpan.FromSeconds(1)).UtcDateTime);
        File.SetLastWriteTimeUtc(recent, (_clock.Now - TimeSpan.FromSeconds(10)).UtcDateTime);

        _channel.Step(true);

        Assert.False(File.Exists(abandoned));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void Close_request_answers_the_number_of_closed_sessions()
    {
        var project = Project();
        var id = WriteRequest(new { action = "CloseSession", folder = project, origin = "TwinCATPlus" });

        _channel.Step(true);

        Assert.Equal((null, project, "TwinCATPlus"), Assert.Single(_target.Closed));
        Assert.Equal(2, Answer(id).GetProperty("closed").GetInt32());
    }

    [Fact]
    public void Open_request_passes_model_and_effort()
    {
        var project = Project();
        WriteRequest(new { action = "OpenSession", folder = project, origin = "TwinCATPlus", model = "Sonnet", effort = "high" });

        _channel.Step(true);

        var request = Assert.Single(_target.Opened);
        Assert.Equal("sonnet", request.Model);
        Assert.Equal("high", request.Effort);
    }

    [Fact]
    public void Open_request_with_a_known_mistral_model_is_accepted()
    {
        ModelCatalog.SetMistral([new AcpChoice("mistral-5-0-nano", "Mistral 5.0 Nano", ["low", "high"])]);
        try
        {
            var project = Project();
            WriteRequest(new { action = "OpenSession", folder = project, origin = "TwinCATPlus", model = "Mistral-5-0-Nano", effort = "high" });

            _channel.Step(true);

            var request = Assert.Single(_target.Opened);
            Assert.Equal("mistral-5-0-nano", request.Model);
            Assert.Equal("high", request.Effort);
        }
        finally
        {
            ModelCatalog.SetMistral([]);
        }
    }

    [Theory]
    [InlineData("model", "grok")]
    [InlineData("effort", "impossible")]
    public void Open_request_with_unknown_model_or_effort_is_refused(string field, string value)
    {
        var project = Project();
        object request = field == "model"
            ? new { action = "OpenSession", folder = project, origin = "TwinCATPlus", model = value }
            : new { action = "OpenSession", folder = project, origin = "TwinCATPlus", model = "Sonnet", effort = value };
        var id = WriteRequest(request);

        _channel.Step(true);

        var answer = Answer(id);
        Assert.False(answer.GetProperty("ok").GetBoolean());
        Assert.Contains(value, answer.GetProperty("message").GetString());
        Assert.Empty(_target.Opened);
    }

    [Fact]
    public void Effort_without_model_is_left_to_the_target_which_knows_the_model_kept()
    {
        var project = Project();
        WriteRequest(new { action = "OpenSession", folder = project, origin = "TwinCATPlus", effort = "impossible" });

        _channel.Step(true);

        Assert.Equal("impossible", Assert.Single(_target.Opened).Effort);
    }

    [Fact]
    public void Effort_is_checked_against_the_efforts_of_its_model()
    {
        Assert.Equal("high", SessionRequestChannel.KnownEffort("sonnet", "HIGH"));
        var refused = Assert.Throws<InvalidOperationException>(() => SessionRequestChannel.KnownEffort(null, "impossible"));
        Assert.Contains("high", refused.Message);
    }

    [Fact]
    public void Archive_request_answers_the_number_of_archived_sessions()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var one = WriteRequest(new { action = "ArchiveSession", sessionId = first.ToString(), origin = "TwinCATPlus" });
        var many = WriteRequest(new { action = "ArchiveSession", sessionIds = new[] { first.ToString(), second.ToString() }, origin = "TwinCATPlus" });

        _channel.Step(true);

        Assert.Equal(2, _target.Archived.Count);
        Assert.Contains(_target.Archived, ids => ids.SequenceEqual(new[] { first }));
        Assert.Contains(_target.Archived, ids => ids.SequenceEqual(new[] { first, second }));
        Assert.Equal(1, Answer(one).GetProperty("archived").GetInt32());
        Assert.Equal(2, Answer(many).GetProperty("archived").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    public void Archive_request_without_a_valid_session_is_refused(string sessionId)
    {
        var id = WriteRequest(new { action = "ArchiveSession", sessionId = sessionId, origin = "TwinCATPlus" });

        _channel.Step(true);

        Assert.False(Answer(id).GetProperty("ok").GetBoolean());
        Assert.Empty(_target.Archived);
    }

    [Fact]
    public void Show_request_by_id_selects_the_session()
    {
        var sessionId = Guid.NewGuid();
        var id = WriteRequest(new { action = "ShowSession", sessionId = sessionId.ToString(), origin = "CommandLine" });

        _channel.Step(true);

        Assert.Equal(new SessionRef(sessionId, ""), Assert.Single(_target.Shown));
        var answer = Answer(id);
        Assert.True(answer.GetProperty("ok").GetBoolean());
        Assert.Equal(_target.SessionId.ToString(), answer.GetProperty("sessionId").GetString());
    }

    [Fact]
    public void Show_request_by_title_passes_the_title()
    {
        var id = WriteRequest(new { action = "ShowSession", title = "Tests du chariot", origin = "CommandLine" });

        _channel.Step(true);

        Assert.Equal(new SessionRef(null, "Tests du chariot"), Assert.Single(_target.Shown));
        Assert.True(Answer(id).GetProperty("ok").GetBoolean());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    public void Show_request_without_a_valid_session_is_refused(string sessionId)
    {
        var id = WriteRequest(new { action = "ShowSession", sessionId = sessionId, origin = "CommandLine" });

        _channel.Step(true);

        Assert.False(Answer(id).GetProperty("ok").GetBoolean());
        Assert.Empty(_target.Shown);
    }

    [Fact]
    public void Show_request_with_an_unknown_title_is_refused()
    {
        var id = WriteRequest(new { action = "ShowSession", title = "Absente", origin = "CommandLine" });

        _channel.Step(true);

        var answer = Answer(id);
        Assert.False(answer.GetProperty("ok").GetBoolean());
        Assert.Contains("Absente", answer.GetProperty("message").GetString());
    }

    [Fact]
    public void List_request_answers_the_sessions()
    {
        var id = WriteRequest(new { action = "ListSessions", origin = "CommandLine" });

        _channel.Step(true);

        var answer = Answer(id);
        Assert.True(answer.GetProperty("ok").GetBoolean());
        var sessions = answer.GetProperty("sessions");
        Assert.Equal(2, sessions.GetArrayLength());
        Assert.Equal("TwinCAT", sessions[0].GetProperty("title").GetString());
        Assert.Equal(_target.SessionId, sessions[0].GetProperty("id").GetGuid());
        Assert.Equal("Projet", sessions[0].GetProperty("project").GetString());
        Assert.Equal("Running", sessions[0].GetProperty("state").GetString());
    }

    [Fact]
    public void Last_message_request_answers_the_text()
    {
        var id = WriteRequest(new { action = "LastMessage", sessionId = Guid.NewGuid().ToString(), origin = "CommandLine" });

        _channel.Step(true);

        var answer = Answer(id);
        Assert.True(answer.GetProperty("ok").GetBoolean());
        Assert.Equal("Compte rendu du tour", answer.GetProperty("text").GetString());
    }

    [Fact]
    public void Send_prompt_request_passes_the_prompt()
    {
        var sessionId = Guid.NewGuid();
        var id = WriteRequest(new { action = "SendPrompt", sessionId = sessionId.ToString(), prompt = "Continue", origin = "CommandLine" });

        _channel.Step(true);

        Assert.Equal((new SessionRef(sessionId, ""), "Continue"), Assert.Single(_target.Prompted));
        Assert.True(Answer(id).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Send_prompt_without_a_prompt_is_refused()
    {
        var id = WriteRequest(new { action = "SendPrompt", sessionId = Guid.NewGuid().ToString(), origin = "CommandLine" });

        _channel.Step(true);

        Assert.False(Answer(id).GetProperty("ok").GetBoolean());
        Assert.Empty(_target.Prompted);
    }

    [Fact]
    public void Show_dashboard_request_shows_the_dashboard()
    {
        var id = WriteRequest(new { action = "ShowDashboard", origin = "CommandLine" });

        _channel.Step(true);

        Assert.True(_target.DashboardShown);
        Assert.True(Answer(id).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Synchronize_request_gives_the_result()
    {
        var id = WriteRequest(new { action = "Synchronize", origin = "CommandLine" });

        _channel.Step(true);

        Assert.True(Answer(id).GetProperty("ok").GetBoolean());
        Assert.Equal("Synchronisé.", Answer(id).GetProperty("message").GetString());
    }

    [Fact]
    public void Heartbeat_follows_the_setting_and_its_period()
    {
        _channel.Step(true);
        var first = File.ReadAllText(_channel.HeartbeatFile);
        _clock.Now += TimeSpan.FromSeconds(3);
        _channel.Step(true);
        Assert.Equal(first, File.ReadAllText(_channel.HeartbeatFile));
        _clock.Now += TimeSpan.FromSeconds(3);
        _channel.Step(true);
        Assert.NotEqual(first, File.ReadAllText(_channel.HeartbeatFile));

        var request = WriteRequest(new { action = "OpenSession", folder = Project() });
        _channel.Step(false);

        Assert.False(File.Exists(_channel.HeartbeatFile));
        Assert.True(File.Exists(Path.Combine(_channel.Directory, request + ".json")));
        Assert.Empty(_target.Opened);
    }

    [Fact]
    public void Catalog_is_written_then_only_when_it_changes()
    {
        _channel.Step(true);
        var first = File.ReadAllText(_channel.CatalogFile);
        using (var document = JsonDocument.Parse(first))
        {
            var root = document.RootElement;
            Assert.Equal("1.0.11", root.GetProperty("version").GetString());
            Assert.False(string.IsNullOrEmpty(root.GetProperty("date").GetString()));
            Assert.Equal("", root.GetProperty("defaultModel").GetString());
            Assert.Equal("", root.GetProperty("defaultEffort").GetString());
            var sonnet = root.GetProperty("models").EnumerateArray().First(model => model.GetProperty("id").GetString() == "sonnet");
            Assert.Equal(ModelCatalog.ClaudeName("sonnet"), sonnet.GetProperty("label").GetString());
            Assert.Equal("Claude", sonnet.GetProperty("provider").GetString());
            Assert.Contains(sonnet.GetProperty("efforts").EnumerateArray(), effort => effort.GetProperty("id").GetString() == "high");
        }

        _clock.Now += TimeSpan.FromSeconds(10);
        _channel.Step(true);
        Assert.Equal(first, File.ReadAllText(_channel.CatalogFile));

        ModelCatalog.SetMistral([new AcpChoice("mistral-5-0-nano", "Mistral 5.0 Nano", ["low", "high"])]);
        try
        {
            _channel.Step(true);
            var updated = File.ReadAllText(_channel.CatalogFile);
            Assert.NotEqual(first, updated);
            using var changed = JsonDocument.Parse(updated);
            var mistral = changed.RootElement.GetProperty("models").EnumerateArray()
                .First(model => model.GetProperty("id").GetString() == "mistral-5-0-nano");
            Assert.Equal("Mistral", mistral.GetProperty("provider").GetString());
            Assert.Equal(2, mistral.GetProperty("efforts").GetArrayLength());
        }
        finally
        {
            ModelCatalog.SetMistral([]);
        }
    }

    [Fact]
    public void Catalog_publishes_the_default_model_and_effort_of_new_sessions()
    {
        var channel = new SessionRequestChannel(Path.Combine(_temp.Path, "Autres"), "1.0.11", _target, _clock,
            defaultOptions: () => new SessionOptions { Model = "sonnet", Effort = "high" });
        channel.Step(true);

        using var document = JsonDocument.Parse(File.ReadAllText(channel.CatalogFile));
        Assert.Equal("sonnet", document.RootElement.GetProperty("defaultModel").GetString());
        Assert.Equal("high", document.RootElement.GetProperty("defaultEffort").GetString());
    }

    [Fact]
    public void Catalog_is_removed_with_the_heartbeat_and_written_back()
    {
        _channel.Step(true);
        Assert.True(File.Exists(_channel.CatalogFile));

        _channel.Step(false);
        Assert.False(File.Exists(_channel.CatalogFile));
        Assert.False(File.Exists(_channel.HeartbeatFile));

        _channel.Step(true);
        Assert.True(File.Exists(_channel.CatalogFile));
        Assert.True(File.Exists(_channel.HeartbeatFile));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Target : ISessionRequestTarget
    {
        public Guid SessionId { get; } = Guid.NewGuid();

        public List<SessionOpenRequest> Opened { get; } = [];

        public List<(Guid?, string?, string)> Closed { get; } = [];

        public List<IReadOnlyList<Guid>> Archived { get; } = [];

        public List<SessionRef> Shown { get; } = [];

        public List<(SessionRef Ref, string Prompt)> Prompted { get; } = [];

        public bool DashboardShown { get; private set; }

        public OpenedSession Open(SessionOpenRequest request)
        {
            Opened.Add(request);
            return new OpenedSession(SessionId, request.Title);
        }

        public int Close(Guid? sessionId, string? folder, string origin)
        {
            Closed.Add((sessionId, folder, origin));
            return 2;
        }

        public int Archive(IReadOnlyList<Guid> sessionIds)
        {
            Archived.Add(sessionIds);
            return sessionIds.Count;
        }

        public OpenedSession Show(SessionRef reff)
        {
            Shown.Add(reff);
            if (reff.Title == "Absente")
                throw new InvalidOperationException("Session not found: Absente");
            return new OpenedSession(SessionId, reff.Title is { Length: > 0 } title ? title : "Session");
        }

        public IReadOnlyList<SessionInfo> List() =>
        [
            new(SessionId, "TwinCAT", "Projet", "Running"),
            new(Guid.NewGuid(), "Chariot", "Projet", "Idle"),
        ];

        public string LastMessage(SessionRef reff) => "Compte rendu du tour";

        public OpenedSession SendPrompt(SessionRef reff, string prompt)
        {
            Prompted.Add((reff, prompt));
            return new OpenedSession(SessionId, "Session");
        }

        public void ShowDashboard() => DashboardShown = true;

        public (bool Succeeded, string Message) Synchronize() => (true, "Synchronisé.");
    }
}
