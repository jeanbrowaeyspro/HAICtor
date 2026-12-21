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
            : new { action = "OpenSession", folder = project, origin = "TwinCATPlus", effort = value };
        var id = WriteRequest(request);

        _channel.Step(true);

        var answer = Answer(id);
        Assert.False(answer.GetProperty("ok").GetBoolean());
        Assert.Contains(value, answer.GetProperty("message").GetString());
        Assert.Empty(_target.Opened);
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
    }
}
