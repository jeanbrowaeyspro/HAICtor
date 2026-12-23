using System.Text.Json;
using System.Text.Json.Serialization;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Requests;

/// <summary>
/// Ouverture d'une session demandée par un autre logiciel, dossier déjà ramené à ce poste. Premier message
/// <paramref name="Prompt"/> envoyé à Claude Code dès qu'il accepte la saisie ; sans titre, la session prend celui que
/// Claude lui donne. <paramref name="Model"/> et <paramref name="Effort"/> : choix de la session seule, vide : choix
/// de l'environnement.
/// </summary>
public sealed record SessionOpenRequest(string Folder, string Title, string Origin, string Machine, string Prompt = "",
    string Model = "", string Effort = "");

/// <summary>Session ouverte sur demande : identifiant HAICtor et nom donné.</summary>
public sealed record OpenedSession(Guid Id, string Title);

/// <summary>Session désignée par une demande : son identifiant HAICtor, ou son titre exact quand il est absent.</summary>
public sealed record SessionRef(Guid? Id, string Title);

/// <summary>Une session de la liste rendue par <see cref="ISessionRequestTarget.List"/>.</summary>
public sealed record SessionInfo(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("project")] string Project,
    [property: JsonPropertyName("state")] string State);

/// <summary>
/// Ce que HAICtor fait des demandes : ouvrir une session, l'afficher, lister les sessions, lire le dernier message,
/// envoyer un message, afficher le tableau de bord, fermer ou archiver des sessions.
/// </summary>
public interface ISessionRequestTarget
{
    OpenedSession Open(SessionOpenRequest request);

    /// <summary>
    /// Ferme la session <paramref name="sessionId"/>, sinon les sessions actives du dossier ouvertes à la demande de
    /// <paramref name="origin"/> ; rend le nombre de sessions fermées.
    /// </summary>
    int Close(Guid? sessionId, string? folder, string origin);

    /// <summary>
    /// Archive les sessions <paramref name="sessionIds"/>, arrêtées d'abord si elles tournent ; rend le nombre de
    /// sessions archivées. Lève <see cref="InvalidOperationException"/> si une session est introuvable.
    /// </summary>
    int Archive(IReadOnlyList<Guid> sessionIds);

    /// <summary>
    /// Sélectionne et affiche la session, fenêtre mise au premier plan. Lève <see cref="InvalidOperationException"/>
    /// si la session est introuvable ou si son titre en désigne plusieurs.
    /// </summary>
    OpenedSession Show(SessionRef session);

    /// <summary>Sessions de l'arbre (archivées exclues), titre, projet et état compris.</summary>
    IReadOnlyList<SessionInfo> List();

    /// <summary>
    /// Dernier message de l'agent dans la session. Lève <see cref="InvalidOperationException"/> si la session est
    /// introuvable ou sans message.
    /// </summary>
    string LastMessage(SessionRef session);

    /// <summary>
    /// Envoie <paramref name="prompt"/> dans la session, relancée si elle est arrêtée. Lève
    /// <see cref="InvalidOperationException"/> si la session est introuvable ou n'a pas pu démarrer.
    /// </summary>
    OpenedSession SendPrompt(SessionRef session, string prompt);

    /// <summary>Affiche le tableau de bord, fenêtre mise au premier plan.</summary>
    void ShowDashboard();

    /// <summary>Synchronise les réglages et attend la fin ; rend la réussite et le bilan.</summary>
    (bool Succeeded, string Message) Synchronize();
}

/// <summary>Réponse écrite dans <c>&lt;guid&gt;.reponse.json</c>.</summary>
public sealed record SessionRequestAnswer(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("sessionId")] string? SessionId = null,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("closed")] int? Closed = null,
    [property: JsonPropertyName("archived")] int? Archived = null,
    [property: JsonPropertyName("text")] string? Text = null,
    [property: JsonPropertyName("sessions")] IReadOnlyList<SessionInfo>? Sessions = null);

/// <summary>Niveau d'effort d'un modèle dans le catalogue publié : identifiant transmis dans <c>effort</c> et libellé.</summary>
public sealed record CatalogEffort(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label);

/// <summary>Modèle du catalogue publié : identifiant transmis dans <c>model</c>, libellé, fournisseur et niveaux d'effort.</summary>
public sealed record CatalogModel(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("efforts")] IReadOnlyList<CatalogEffort> Efforts);

/// <summary>
/// Contenu de <c>haictor.catalogue.json</c> : date et version comme le signe de vie, modèle et effort par défaut des
/// nouvelles sessions (vides : défaut de l'agent), modèles de <see cref="ModelCatalog.Models"/> avec leurs efforts.
/// </summary>
public sealed record CatalogContent(
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("defaultModel")] string DefaultModel,
    [property: JsonPropertyName("defaultEffort")] string DefaultEffort,
    [property: JsonPropertyName("models")] IReadOnlyList<CatalogModel> Models);

/// <summary>
/// Dossier d'échange des demandes de session d'autres logiciels (<c>%LOCALAPPDATA%\HAICtor\Echanges\Sessions</c>) :
/// demande <c>&lt;guid&gt;.json</c> prise en la renommant <c>&lt;guid&gt;.encours</c> (une seule instance de HAICtor la
/// traite), réponse <c>&lt;guid&gt;.reponse.json</c> écrite d'un coup, signe de vie <c>haictor.vivant</c> récrit toutes
/// les 5 s, catalogue des modèles <c>haictor.catalogue.json</c> récrit seulement quand il change. Une passe par
/// <see cref="Step"/>, appelée chaque seconde hors du fil de l'interface.
/// </summary>
public sealed class SessionRequestChannel
{
    public const string HeartbeatName = "haictor.vivant";

    /// <summary>Signe de vie d'avant le renommage en HAICtor, supprimé s'il en reste un (<c>LegacyDataMigration</c>).</summary>
    public const string LegacyHeartbeatName = "haic.vivant";

    /// <summary>Catalogue des modèles publié à côté du signe de vie, pour les listes du demandeur.</summary>
    public const string CatalogName = "haictor.catalogue.json";

    /// <summary>Demande plus vieille à la lecture : HAICtor était fermé, le demandeur a abandonné.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan HeartbeatPeriod = TimeSpan.FromSeconds(5);

    /// <summary>Réponse plus vieille : son demandeur a abandonné (délai dépassé), elle est supprimée.</summary>
    public static readonly TimeSpan AbandonedAnswerAge = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions AnswerOptions = new()
    {
        Encoder = Json.JsonText.Encoder,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _version;
    private readonly ISessionRequestTarget _target;
    private readonly TimeProvider _clock;
    private readonly Func<SessionOptions> _defaultOptions;
    private DateTimeOffset? _heartbeatAt;
    private string? _catalogSignature;

    public SessionRequestChannel(string directory, string version, ISessionRequestTarget target, TimeProvider? clock = null,
        Func<SessionOptions>? defaultOptions = null)
    {
        Directory = directory;
        _version = version;
        _target = target;
        _clock = clock ?? TimeProvider.System;
        _defaultOptions = defaultOptions ?? (() => new SessionOptions());
    }

    public string Directory { get; }

    public string HeartbeatFile => Path.Combine(Directory, HeartbeatName);

    public string CatalogFile => Path.Combine(Directory, CatalogName);

    /// <summary>
    /// Une passe : demandes refusées, signe de vie retiré tant que <paramref name="accept"/> est faux ; sinon signe de
    /// vie récrit à échéance et demandes en attente traitées.
    /// </summary>
    public void Step(bool accept)
    {
        if (!accept)
        {
            RemoveHeartbeat();
            return;
        }
        System.IO.Directory.CreateDirectory(Directory);
        WriteHeartbeatIfDue();
        WriteCatalogIfChanged();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json").ToList())
        {
            if (Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id))
                Process(file, id);
            else if (file.EndsWith(".reponse.json", StringComparison.OrdinalIgnoreCase)
                     && _clock.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(file) > AbandonedAnswerAge)
                SafeFile.TryDelete(file);
        }
    }

    /// <summary>Retire le signe de vie et le catalogue : réglage décoché ou HAICtor qui se ferme.</summary>
    public void RemoveHeartbeat()
    {
        _heartbeatAt = null;
        _catalogSignature = null;
        if (File.Exists(HeartbeatFile))
            SafeFile.TryDelete(HeartbeatFile);
        if (File.Exists(CatalogFile))
            SafeFile.TryDelete(CatalogFile);
    }

    private void WriteHeartbeatIfDue()
    {
        var now = _clock.GetUtcNow();
        if (_heartbeatAt is { } last && now - last < HeartbeatPeriod)
            return;
        SafeFile.Write(HeartbeatFile, JsonSerializer.Serialize(new { date = now.ToLocalTime().ToString("o"), version = _version }));
        _heartbeatAt = now;
    }

    /// <summary>
    /// Catalogue récrit seulement quand son contenu change (modèles, efforts ou défaut des nouvelles sessions) ou quand
    /// le fichier a disparu : la signature, recalculée à chaque passe, évite une réécriture à l'identique.
    /// </summary>
    private void WriteCatalogIfChanged()
    {
        var options = _defaultOptions();
        var models = ModelCatalog.Models.Select(model => new CatalogModel(model.Value, model.Label, model.Group ?? "",
            ModelCatalog.EffortsFor(model.Value).Select(effort => new CatalogEffort(effort.Value, effort.Label)).ToArray())).ToArray();
        var signature = JsonSerializer.Serialize(new { options.Model, options.Effort, models }, AnswerOptions);
        if (signature == _catalogSignature && File.Exists(CatalogFile))
            return;
        var content = new CatalogContent(_clock.GetUtcNow().ToLocalTime().ToString("o"), _version,
            options.Model, options.Effort, models);
        SafeFile.Write(CatalogFile, JsonSerializer.Serialize(content, AnswerOptions));
        _catalogSignature = signature;
    }

    private void Process(string file, Guid id)
    {
        var taken = Path.ChangeExtension(file, ".encours");
        try
        {
            File.Move(file, taken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Prise par une autre instance de HAICtor, ou encore ouverte par le demandeur : revue à la passe suivante.
            return;
        }
        try
        {
            if (_clock.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(taken) > MaximumAge)
            {
                Log.Info($"Demande de session {id} trop ancienne, supprimée sans réponse");
                return;
            }
            var answer = Handle(JsonFile.TryReadRoot(taken));
            SafeFile.Write(Path.Combine(Directory, id + ".reponse.json"), JsonSerializer.Serialize(answer, AnswerOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Réponse à la demande de session {id} impossible", exception);
        }
        finally
        {
            SafeFile.TryDelete(taken);
        }
    }

    private SessionRequestAnswer Handle(JsonElement? root)
    {
        if (root is not { ValueKind: JsonValueKind.Object } request)
            return Refuse(Localizer.Instance["Unreadable request"]);
        var action = Text(request, "action");
        var origin = Text(request, "origin");
        var machine = Text(request, "machine");
        var asked = Text(request, "folder");
        var folder = asked.Length > 0
            ? PathTranslation.Apply(asked, Text(request, "exchange"), Directory, System.IO.Directory.Exists)
            : "";
        var subject = folder.Length > 0 ? folder
            : Text(request, "sessionId") is { Length: > 0 } sessionId ? sessionId
            : Text(request, "title");
        Log.Info($"Demande {action} de {Named(origin)} depuis {Named(machine)} : {subject}");
        try
        {
            return action.ToLowerInvariant() switch
            {
                "opensession" => Open(asked, folder, Text(request, "title"), Text(request, "prompt"), origin, machine,
                    Text(request, "model"), Text(request, "effort")),
                "closesession" => Close(Text(request, "sessionId"), folder, origin),
                "archivesession" => Archive(request),
                "showsession" => Show(request),
                "listsessions" => List(request),
                "lastmessage" => LastMessage(request),
                "sendprompt" => SendPrompt(request),
                "showdashboard" => ShowDashboard(request),
                "synchronize" => Synchronize(request),
                _ => Refuse(Localizer.Instance.Format("Unknown action: {0}", action)),
            };
        }
        catch (Exception exception)
        {
            Log.Error($"Demande {action} de {Named(origin)} en échec", exception);
            return Refuse(exception.Message);
        }
    }

    private SessionRequestAnswer Open(string asked, string folder, string title, string prompt, string origin, string machine,
        string model, string effort)
    {
        if (folder.Length == 0)
            return Refuse(Localizer.Instance["No folder in the request"]);
        if (!System.IO.Directory.Exists(folder))
            return Refuse(Localizer.Instance.Format("Folder not found on this computer: {0} (project on a disk of the virtual machine?)", folder == asked ? folder : $"{asked} -> {folder}"));
        var knownModel = model.Length > 0 ? Known(ModelCatalog.Models, SessionCommands.CurrentModel(model)) : null;
        if (model.Length > 0 && knownModel is null)
            return Refuse(Localizer.Instance.Format("Unknown model: {0} (expected: {1})", model, List(ModelCatalog.Models)));
        // Sans modèle, l'effort se contrôle sur le modèle retenu pour la session, connu seulement de la cible.
        var knownEffort = knownModel is not null && effort.Length > 0 ? KnownEffort(knownModel.Value, effort) : effort;
        var session = _target.Open(new SessionOpenRequest(folder, title, origin, machine, prompt,
            knownModel?.Value ?? "", knownEffort));
        Log.Info($"Session {session.Id} ouverte à la demande de {Named(origin)} : {folder}");
        return new SessionRequestAnswer(true, Localizer.Instance["Session started"], session.Id.ToString(), session.Title);
    }

    private SessionRequestAnswer Archive(JsonElement request)
    {
        var ids = new List<Guid>();
        var sessionId = Text(request, "sessionId");
        if (sessionId.Length > 0)
        {
            if (!Guid.TryParse(sessionId, out var parsed))
                return Refuse(Localizer.Instance.Format("Invalid session id: {0}", sessionId));
            ids.Add(parsed);
        }
        if (request.TryGetProperty("sessionIds", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var parsed))
                    return Refuse(Localizer.Instance.Format("Invalid session id: {0}", item.ToString()));
                if (!ids.Contains(parsed))
                    ids.Add(parsed);
            }
        }
        if (ids.Count == 0)
            return Refuse(Localizer.Instance["No session in the request"]);
        var archived = _target.Archive(ids);
        Log.Info($"{archived} session(s) archivée(s) à la demande de {Named(Text(request, "origin"))}");
        return new SessionRequestAnswer(true, Localizer.Instance.Format("Sessions archived: {0}", archived), Archived: archived);
    }

    private SessionRequestAnswer Show(JsonElement request)
    {
        if (!TryRef(request, out var reff, out var refusal))
            return refusal!;
        var session = _target.Show(reff);
        Log.Info($"Session {session.Id} affichée à la demande de {Named(Text(request, "origin"))} : {session.Title}");
        return new SessionRequestAnswer(true, Localizer.Instance["Session shown"], session.Id.ToString(), session.Title);
    }

    private SessionRequestAnswer List(JsonElement request)
    {
        var sessions = _target.List();
        Log.Info($"Liste de {sessions.Count} session(s) demandée par {Named(Text(request, "origin"))}");
        return new SessionRequestAnswer(true, sessions.Count > 0
            ? Localizer.Instance.Format("Sessions: {0}", sessions.Count)
            : Localizer.Instance["No session"], Sessions: sessions);
    }

    private SessionRequestAnswer LastMessage(JsonElement request)
    {
        if (!TryRef(request, out var reff, out var refusal))
            return refusal!;
        var text = _target.LastMessage(reff);
        Log.Info($"Dernier message lu à la demande de {Named(Text(request, "origin"))}");
        return new SessionRequestAnswer(true, Localizer.Instance["Last message"], Text: text);
    }

    private SessionRequestAnswer SendPrompt(JsonElement request)
    {
        if (!TryRef(request, out var reff, out var refusal))
            return refusal!;
        var prompt = Text(request, "prompt");
        if (prompt.Length == 0)
            return Refuse(Localizer.Instance["No prompt in the request"]);
        var session = _target.SendPrompt(reff, prompt);
        Log.Info($"Message envoyé dans la session {session.Id} à la demande de {Named(Text(request, "origin"))}");
        return new SessionRequestAnswer(true, Localizer.Instance["Prompt sent"], session.Id.ToString(), session.Title);
    }

    private SessionRequestAnswer ShowDashboard(JsonElement request)
    {
        _target.ShowDashboard();
        Log.Info($"Tableau de bord affiché à la demande de {Named(Text(request, "origin"))}");
        return new SessionRequestAnswer(true, Localizer.Instance["Dashboard shown"]);
    }

    private SessionRequestAnswer Synchronize(JsonElement request)
    {
        var (succeeded, message) = _target.Synchronize();
        Log.Info($"Synchronisation à la demande de {Named(Text(request, "origin"))} : {message}");
        return new SessionRequestAnswer(succeeded, message);
    }

    /// <summary>Session désignée par sessionId ou title ; refus si aucune des deux, ou identifiant invalide.</summary>
    private bool TryRef(JsonElement request, out SessionRef reff, out SessionRequestAnswer? refusal)
    {
        var sessionId = Text(request, "sessionId");
        var title = Text(request, "title");
        Guid? id = null;
        if (sessionId.Length > 0)
        {
            if (!Guid.TryParse(sessionId, out var parsed))
            {
                reff = new SessionRef(null, "");
                refusal = Refuse(Localizer.Instance.Format("Invalid session id: {0}", sessionId));
                return false;
            }
            id = parsed;
        }
        if (id is null && title.Length == 0)
        {
            reff = new SessionRef(null, "");
            refusal = Refuse(Localizer.Instance["No session in the request"]);
            return false;
        }
        reff = new SessionRef(id, title);
        refusal = null;
        return true;
    }

    /// <summary>Entrée de la liste dont la valeur est <paramref name="value"/>, casse ignorée, nulle si absente.</summary>
    private static SessionChoice<string>? Known(IReadOnlyList<SessionChoice<string>> choices, string value) =>
        choices.FirstOrDefault(choice => string.Equals(choice.Value, value, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Effort de la liste de <paramref name="model"/> (casse ignorée), avec la casse du catalogue ; lève
    /// <see cref="InvalidOperationException"/> avec les valeurs attendues s'il n'y figure pas.
    /// </summary>
    public static string KnownEffort(string? model, string effort)
    {
        var efforts = ModelCatalog.EffortsFor(model);
        return Known(efforts, effort)?.Value
            ?? throw new InvalidOperationException(Localizer.Instance.Format("Unknown effort: {0} (expected: {1})", effort, List(efforts)));
    }

    /// <summary>Valeurs acceptées, pour le message de refus (Claude puis Mistral pour les modèles).</summary>
    private static string List(IReadOnlyList<SessionChoice<string>> choices) =>
        string.Join(", ", choices.Select(choice => choice.Value).Where(value => value.Length > 0));

    private SessionRequestAnswer Close(string sessionId, string folder, string origin)
    {
        Guid? id = Guid.TryParse(sessionId, out var parsed) ? parsed : null;
        if (id is null && folder.Length == 0)
            return Refuse(Localizer.Instance["No session or folder in the request"]);
        var closed = _target.Close(id, folder.Length > 0 ? folder : null, origin);
        Log.Info($"{closed} session(s) fermée(s) à la demande de {Named(origin)}");
        return new SessionRequestAnswer(true, Localizer.Instance.Format("Sessions closed: {0}", closed), Closed: closed);
    }

    private static SessionRequestAnswer Refuse(string message)
    {
        Log.Info($"Demande de session refusée : {message}");
        return new SessionRequestAnswer(false, message);
    }

    private static string Text(JsonElement request, string name) =>
        request.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    private static string Named(string text) => text.Length > 0 ? text : "?";
}
