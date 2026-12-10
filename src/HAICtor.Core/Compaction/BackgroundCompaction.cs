using System.ComponentModel;
using System.Text;
using System.Windows.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Compaction;

public enum CompactionState
{
    /// <summary>Aucun compactage en cours ni résumé en attente.</summary>
    Idle,

    /// <summary>Claude Code invisible en train de résumer la copie de l'historique.</summary>
    Running,

    /// <summary>Résumé prêt : la bascule se fait au prochain message tapé dans HAICtor, session au repos.</summary>
    Ready,

    /// <summary>Le résumé n'a pas pu être obtenu ; le message reste affiché jusqu'à ce qu'il soit écarté.</summary>
    Failed,
}

/// <summary>Compactage automatique : activé ou non, et remplissage du contexte (%) qui le déclenche.</summary>
public sealed record AutoCompactSettings(bool Enabled, int Threshold)
{
    public const int DefaultThreshold = 70;
    public const int MinimumThreshold = 10;
    public const int MaximumThreshold = 99;

    public static AutoCompactSettings Disabled { get; } = new(false, DefaultThreshold);
}

/// <summary>Session à compacter : son fichier .jsonl, son identifiant, son dossier de travail, ses variables et son modèle.</summary>
public sealed record CompactionSource(
    string TranscriptPath,
    Guid SessionId,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment,
    string Model = "");

/// <summary>
/// Bascule d'une session compactée : résumé à écrire dans son fichier .jsonl (<see cref="CompactionLines"/>) avant de
/// la reprendre, puis message de l'utilisateur à lui envoyer (null pour le bouton Compacter).
/// </summary>
public sealed record CompactionSwitch(string Summary, string? Message);

/// <summary>
/// Compactage d'une session en arrière-plan, pendant qu'elle continue : l'historique est copié sous un autre
/// identifiant, un Claude Code invisible y lance /compact (à défaut, répond à une demande de résumé explicite), puis
/// au message suivant tapé dans HAICtor, session au repos, le résumé et les échanges faits entre-temps sont écrits dans
/// la session, reprise ensuite sous le même identifiant (<see cref="TrySwitch"/>) : la session en cours n'est jamais coupée et sa dernière réponse reste
/// lisible jusque-là. Rien n'est demandé ni affiché pendant ce temps (bouton Compacter grisé), seul un échec
/// s'affiche dans un bandeau. Déclenché par le bouton Compacter ou, une fois par passage, quand le contexte atteint
/// le seuil réglé.
/// </summary>
public sealed class BackgroundCompaction : ObservableObject, IDisposable
{
    /// <summary>Délai maximal de chaque lancement de Claude Code invisible.</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Demande de résumé explicite, quand /compact n'a pas écrit de résumé dans la copie.</summary>
    public const string SummaryRequest =
        "Summarize this whole conversation so that it can be continued in a new session: goals, decisions, files involved, " +
        "current state and remaining work, with the details needed to carry on. Reply with the summary only.";

    private readonly IBackgroundClaude _claude;
    private readonly Func<CompactionSource?> _source;
    private readonly Func<AutoCompactSettings> _settings;
    private readonly Func<bool> _canSwitch;
    private CancellationTokenSource? _cancel;
    private CompactionState _state;
    private string? _error;
    private CompactSummary? _summary;
    private CompactionTranscript? _transcript;
    private bool _autoArmed = true;
    private bool _switchRequested;

    /// <param name="claude">Claude Code invisible qui fait le résumé.</param>
    /// <param name="source">Session à compacter au moment du lancement, null si son historique est introuvable.</param>
    /// <param name="settings">Réglage du compactage automatique, relu à chaque changement du contexte.</param>
    /// <param name="canSwitch">Session au repos (aucun tour en cours, rien en attente) : la bascule peut se faire.</param>
    public BackgroundCompaction(IBackgroundClaude claude, Func<CompactionSource?> source, Func<AutoCompactSettings> settings,
        Func<bool> canSwitch)
    {
        _claude = claude;
        _source = source;
        _settings = settings;
        _canSwitch = canSwitch;
        DismissCommand = new RelayCommand(Dismiss);
        Localizer.Instance.PropertyChanged += OnLanguageChanged;
    }

    public CompactionState State
    {
        get => _state;
        private set
        {
            if (!SetField(ref _state, value))
                return;
            if (value != CompactionState.Ready)
                _switchRequested = false;
            OnPropertyChanged(nameof(IsBannerVisible));
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanPress));
            OnPropertyChanged(nameof(Message));
        }
    }

    /// <summary>Résumé en cours ou prêt : pas de nouveau lancement.</summary>
    public bool IsBusy => _state is CompactionState.Running or CompactionState.Ready;

    /// <summary>
    /// Bouton Compacter actif : grisé pendant le résumé et, résumé prêt, une fois la bascule demandée (elle attend
    /// la fin du tour en cours).
    /// </summary>
    public bool CanPress => _state != CompactionState.Running && !_switchRequested;

    /// <summary>Bascule demandée par le bouton Compacter, en attente de la fin du tour.</summary>
    public bool IsSwitchRequested => _switchRequested;

    /// <summary>Bandeau affiché dans la session : seulement en cas d'échec.</summary>
    public bool IsBannerVisible => _state == CompactionState.Failed;

    /// <summary>Texte du bandeau d'échec, dans la langue courante.</summary>
    public string Message => _state == CompactionState.Failed
        ? Localizer.Instance.Format("The summary could not be prepared: {0}", _error ?? "")
        : "";

    /// <summary>Résumé obtenu, null tant qu'il n'est pas prêt.</summary>
    public string? Summary => _summary?.Text;

    /// <summary>Lancement en cours (pour attendre sa fin).</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Bascule : résumé à écrire dans la session, et message de l'utilisateur à lui envoyer ensuite.</summary>
    public event EventHandler<CompactionSwitch>? SwitchRequested;

    /// <summary>Écarte l'échec affiché.</summary>
    public ICommand DismissCommand { get; }

    /// <summary>
    /// Remplissage du contexte relu : le compactage part quand il atteint le seuil, une seule fois tant qu'il ne
    /// redescend pas en dessous (résumé écarté, échec, compactage fait dans la session).
    /// </summary>
    public void OnContextPercent(double? percent)
    {
        if (percent is not { } value)
            return;
        var settings = _settings();
        if (value < settings.Threshold)
        {
            _autoArmed = true;
            return;
        }
        if (!settings.Enabled || !_autoArmed)
            return;
        _autoArmed = false;
        if (_state == CompactionState.Idle)
            StartAsync().Forget();
    }

    /// <summary>Lance le compactage ; sans effet s'il est déjà en cours ou si la bascule attend la fin du tour.</summary>
    public Task StartAsync()
    {
        if (IsBusy)
            return Completion;
        _summary = null;
        _transcript = null;
        if (_source() is not { } source)
        {
            Fail(Localizer.Instance["The session history was not found."]);
            return Task.CompletedTask;
        }
        _cancel = new CancellationTokenSource();
        State = CompactionState.Running;
        Completion = RunAsync(source, _cancel.Token);
        return Completion;
    }

    /// <summary>Début du texte de reprise, en anglais (clé) ; reconnu aussi dans le chat dans chaque langue.</summary>
    public const string ResumeIntroduction = "This conversation continues an earlier session. Summary of that session:";

    /// <summary>Ligne qui sépare, dans le texte de reprise, le contexte du message de l'utilisateur (clé anglaise).</summary>
    public const string MessageIntroduction = "Take this context into account, then reply to my message below:";

    /// <summary>
    /// Résumé écrit dans la session : le résumé de /compact, les derniers échanges qu'il garde tels quels, puis les
    /// demandes et réponses ajoutées à l'historique depuis la copie.
    /// </summary>
    public string BuildSummary()
    {
        var text = new StringBuilder(Localizer.Instance[ResumeIntroduction]).Append("\n\n").Append(_summary?.Text);
        AppendExchanges(text, "Most recent exchanges before the summary, kept as they were:", _summary?.Kept ?? []);
        AppendExchanges(text, "Exchanges made while the summary was being prepared:", LaterExchanges());
        return text.ToString();
    }

    /// <summary>
    /// Texte de reprise donné au nouvel agent d'une session (changement de fournisseur) : le résumé de la conversation,
    /// puis le message de l'utilisateur. Le chat l'affiche en résumé suivi du message.
    /// </summary>
    public static string ResumePrompt(string summary, string message) =>
        $"{Localizer.Instance[ResumeIntroduction]}\n\n{summary.Trim()}\n\n{Localizer.Instance[MessageIntroduction]}\n\n{message}";

    /// <summary>
    /// Texte de reprise d'une session compactée par les versions précédentes (relance sur un nouvel identifiant),
    /// dans l'une ou l'autre langue : reconnu pour l'affichage des anciennes conversations.
    /// </summary>
    public static bool IsResumePrompt(string text) =>
        text.StartsWith(ResumeIntroduction, StringComparison.Ordinal)
        || text.StartsWith(FrenchCatalog.Texts[ResumeIntroduction], StringComparison.Ordinal);

    /// <summary>
    /// Texte de reprise coupé en deux : le contexte, et le message de l'utilisateur qui le suit (null pour un texte de
    /// reprise sans message, celui des versions précédentes).
    /// </summary>
    public static (string Context, string? Message) SplitResumePrompt(string text)
    {
        foreach (var introduction in new[] { MessageIntroduction, FrenchCatalog.Texts[MessageIntroduction] })
        {
            var separator = "\n\n" + introduction + "\n\n";
            var index = text.LastIndexOf(separator, StringComparison.Ordinal);
            if (index >= 0)
                return (text[..index], text[(index + separator.Length)..]);
        }
        return (text, null);
    }

    /// <summary>Titre puis un paragraphe "Utilisateur: ..." ou "Claude: ..." par échange ; rien sans échange.</summary>
    private static void AppendExchanges(StringBuilder text, string title, IReadOnlyList<ConversationExchange> exchanges)
    {
        if (exchanges.Count == 0)
            return;
        text.Append("\n\n").Append(Localizer.Instance[title]);
        foreach (var exchange in exchanges)
            text.Append("\n\n").Append(exchange.FromUser ? Localizer.Instance["User"] : "Claude").Append(": ").Append(exchange.Text);
    }

    public void Dispose()
    {
        Localizer.Instance.PropertyChanged -= OnLanguageChanged;
        _cancel?.Cancel();
    }

    private IReadOnlyList<ConversationExchange> LaterExchanges()
    {
        try
        {
            return _transcript?.ReadLaterExchanges() ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private async Task RunAsync(CompactionSource source, CancellationToken token)
    {
        using var timing = Log.Time("Compactage en arrière-plan");
        CompactionTranscript? copy = null;
        try
        {
            copy = await Task.Run(() => CompactionTranscript.Create(source.TranscriptPath, source.SessionId, Guid.NewGuid()), token);
            await _claude.RunAsync(Request(source, copy, [SessionCommands.Compact]), token);
            var summary = await Task.Run(copy.ReadCompactSummary, token);
            if (summary is null)
            {
                var result = await _claude.RunAsync(Request(source, copy, [SummaryRequest, "--output-format", "text"]), token);
                summary = result.ExitCode == 0 && result.Output.Trim() is { Length: > 0 } output ? new CompactSummary(output, []) : null;
                if (summary is null)
                {
                    if (!token.IsCancellationRequested)
                        Fail(ErrorOf(result));
                    return;
                }
            }
            if (token.IsCancellationRequested)
                return;
            if (CompactedMeanwhile(copy))
                return;
            _transcript = copy;
            _summary = summary;
            State = CompactionState.Ready;
        }
        catch (OperationCanceledException)
        {
            // Annulé : le bandeau est déjà fermé.
        }
        catch (Exception exception)
        {
            // Toute autre erreur passe en échec : le bandeau ne reste jamais sur "en cours".
            Log.Error("Compactage en arrière-plan en échec", exception);
            if (!token.IsCancellationRequested)
                Fail(exception.Message);
        }
        finally
        {
            copy?.Delete();
        }
    }

    /// <summary>
    /// Claude Code non interactif (-p) sur la copie, reprise par son identifiant : la session d'origine n'est pas
    /// touchée, pas de --fork-session puisque la copie est jetable et que son fichier doit recevoir le résumé.
    /// </summary>
    private static BackgroundClaudeRequest Request(CompactionSource source, CompactionTranscript copy, IEnumerable<string> prompt) =>
        BackgroundClaudeRequest.Resume(source, copy.CopyId, prompt, RunTimeout);

    private static string ErrorOf(BackgroundClaudeResult result)
    {
        if (result.TimedOut)
            return Localizer.Instance["Claude Code took too long to summarize the conversation."];
        return result.FirstErrorLine ?? Localizer.Instance["Claude Code did not return a summary."];
    }

    private void Fail(string error)
    {
        _error = error;
        if (_state == CompactionState.Failed)
            OnPropertyChanged(nameof(Message));
        State = CompactionState.Failed;
    }

    /// <summary>
    /// Message envoyé depuis la saisie de HAICtor : résumé prêt et session au repos, il part dans la session reprise
    /// après l'écriture du résumé, et rend vrai. Une commande (/, !) reste dans la session en cours, comme tout message
    /// envoyé pendant un tour. Un résumé que Claude Code a rendu inutile en compactant lui-même est écarté.
    /// </summary>
    public bool TrySwitch(string message)
    {
        var trimmed = message.TrimStart();
        return !trimmed.StartsWith('/') && !trimmed.StartsWith('!') && Switch(message);
    }

    /// <summary>
    /// Bouton Compacter, résumé prêt : bascule sans message, tout de suite si la session est au repos, sinon à la
    /// fin du tour en cours (<see cref="SwitchIfRequested"/>).
    /// </summary>
    public void RequestSwitch()
    {
        if (_state != CompactionState.Ready)
            return;
        _switchRequested = true;
        OnPropertyChanged(nameof(CanPress));
        SwitchIfRequested();
    }

    /// <summary>Session revenue au repos : fait la bascule demandée par le bouton Compacter.</summary>
    public void SwitchIfRequested()
    {
        if (IsSwitchRequested)
            Switch(null);
    }

    private bool Switch(string? message)
    {
        if (_state != CompactionState.Ready || !_canSwitch())
            return false;
        if (_transcript is { } transcript && CompactedMeanwhile(transcript))
            return false;
        var summary = BuildSummary();
        State = CompactionState.Idle;
        SwitchRequested?.Invoke(this, new CompactionSwitch(summary, message));
        return true;
    }

    /// <summary>Claude Code a compacté lui-même la session depuis la copie : le résumé est écarté, sans bandeau.</summary>
    private bool CompactedMeanwhile(CompactionTranscript transcript)
    {
        bool compacted;
        try
        {
            compacted = transcript.CompactedSince();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (!compacted)
            return false;
        Log.Info("Compactage en arrière-plan écarté : Claude Code a compacté lui-même la session entre-temps");
        _summary = null;
        _transcript = null;
        State = CompactionState.Idle;
        return true;
    }

    private void Dismiss()
    {
        if (_state == CompactionState.Failed)
            State = CompactionState.Idle;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(Message));
}
