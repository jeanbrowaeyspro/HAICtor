using HAICtor.Core.Chat;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers;

/// <summary>
/// Jetons d'une session : contexte occupé, taille de la fenêtre, total de la session et jetons de sortie de la session.
/// </summary>
public sealed record AgentUsage(long Used, long Size, long TotalTokens, long OutputTokens)
{
    /// <summary>Remplissage du contexte en %, null si la taille est inconnue.</summary>
    public double? ContextPercent => Size > 0 ? 100.0 * Used / Size : null;
}

/// <summary>Commande ou skill proposé par un agent : nom sans "/" et description.</summary>
public sealed record AgentCommand(string Name, string Description)
{
    /// <summary>Skill, et non commande de l'agent.</summary>
    public bool IsSkill { get; init; }
}

/// <summary>
/// Fil d'une session menée par un agent sans terminal (Mistral Vibe, Codex) : ce que l'agent envoie devient des éléments
/// du fil (<see cref="TranscriptEntry"/>), les mêmes que ceux lus dans le .jsonl de Claude Code, avec le titre, les jetons
/// et les commandes de la session.
/// </summary>
public abstract class AgentTranscript(TimeProvider? clock)
{
    private readonly List<TranscriptEntry> _ready = [];
    private long _outputBeforeTurn;

    protected TimeProvider Clock { get; } = clock ?? TimeProvider.System;

    /// <summary>Dernier usage reçu, null avant le premier.</summary>
    public AgentUsage? Usage { get; private set; }

    /// <summary>Jetons de sortie du tour en cours, ou du dernier tour.</summary>
    public long TurnOutputTokens => Math.Max(0, (Usage?.OutputTokens ?? 0) - _outputBeforeTurn);

    /// <summary>Titre donné par l'agent, null tant qu'il n'en a pas donné.</summary>
    public string? Title { get; private set; }

    /// <summary>Commandes et skills proposés par l'agent.</summary>
    public IReadOnlyList<AgentCommand> Commands { get; private set; } = [];

    /// <summary>Réponse en cours d'écriture, à compléter en direct dans le fil ; null si l'agent n'en écrit pas.</summary>
    public virtual TranscriptEntry? LiveReply => null;

    /// <summary>Plan de travail de l'agent, vide s'il n'en donne pas.</summary>
    public virtual IReadOnlyList<TranscriptTask> Tasks => [];

    /// <summary><see cref="LiveReply"/> a été complétée.</summary>
    public event EventHandler? LiveReplyChanged;

    /// <summary>Usage changé.</summary>
    public event EventHandler? UsageChanged;

    /// <summary>Titre changé.</summary>
    public event EventHandler? TitleChanged;

    /// <summary>Liste des commandes changée.</summary>
    public event EventHandler? CommandsChanged;

    /// <summary>Un tour commence : ses jetons de sortie partent de zéro.</summary>
    public void BeginTurn() => _outputBeforeTurn = Usage?.OutputTokens ?? 0;

    /// <summary>Message envoyé par HAICtor (l'agent ne le renvoie pas pendant le tour).</summary>
    /// <param name="id">Identifiant du message chez l'agent, null s'il n'en a pas.</param>
    public void AddPrompt(string text, string? id = null)
    {
        Flush();
        AddUserText(Clock.GetUtcNow(), text, id: id);
    }

    /// <summary>Notice (commande locale, erreur, connexion) ajoutée au fil.</summary>
    public void AddNotice(string title, string text)
    {
        Flush();
        Add(new TranscriptEntry(TranscriptEntryKind.Notice, Clock.GetUtcNow(), title, text));
    }

    /// <summary>Vide le fil en attente, avant que l'agent ne le rejoue en entier.</summary>
    public virtual void Reset() => _ready.Clear();

    /// <summary>Termine le message en cours (fin de tour).</summary>
    public abstract void Flush();

    /// <summary>Éléments complets depuis le dernier appel, à donner au fil.</summary>
    public IReadOnlyList<TranscriptEntry> TakeReady()
    {
        if (_ready.Count == 0)
            return [];
        var ready = _ready.ToArray();
        _ready.Clear();
        return ready;
    }

    /// <summary>Élément complet, prêt pour le fil.</summary>
    protected void Add(TranscriptEntry entry) => _ready.Add(entry);

    /// <summary>Message de l'utilisateur ; un texte de reprise (changement d'agent) devient le résumé puis le message.</summary>
    protected void AddUserText(DateTimeOffset time, string text, IReadOnlyList<string>? attachments = null, string? id = null)
    {
        if (attachments is { Count: > 0 })
            text = ChatMessage.Compose(text.TrimEnd(), attachments);
        _ready.AddRange((TranscriptEntries.ResumeEntries(time, text) ?? [new TranscriptEntry(TranscriptEntryKind.Prompt, time, null, text)])
            .Select(entry => entry.Kind == TranscriptEntryKind.Prompt ? entry with { MessageId = id } : entry));
    }

    /// <summary>Usage reçu de l'agent.</summary>
    /// <param name="outputBefore">Jetons de sortie d'avant le tour, pour un premier usage reçu pendant un tour.</param>
    protected void SetUsage(AgentUsage usage, long outputBefore = 0)
    {
        if (usage == Usage)
            return;
        if (Usage is null)
            _outputBeforeTurn = outputBefore;
        Usage = usage;
        UsageChanged?.Invoke(this, EventArgs.Empty);
    }

    protected void OnLiveReplyChanged() => LiveReplyChanged?.Invoke(this, EventArgs.Empty);

    protected void SetTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title) || title == Title)
            return;
        Title = title;
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    protected void SetCommands(IReadOnlyList<AgentCommand> commands)
    {
        Commands = commands;
        CommandsChanged?.Invoke(this, EventArgs.Empty);
    }
}
