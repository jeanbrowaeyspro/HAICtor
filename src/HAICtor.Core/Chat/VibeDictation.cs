using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Threading;

namespace HAICtor.Core.Chat;

/// <summary>Écoute et transcription faites par un agent sans terminal (Vibe par ACP).</summary>
public interface IVoiceTranscriber
{
    /// <summary>Morceau du texte dicté, à la suite des précédents (fil de l'interface).</summary>
    event Action<string>? TranscriptionDelta;

    /// <summary>Échec de la transcription en cours (fil de l'interface).</summary>
    event Action<string>? TranscriptionFailed;

    /// <summary>Commence l'écoute du micro ; rend le message d'échec, null si l'agent écoute.</summary>
    Task<string?> StartTranscriptionAsync();

    /// <summary>Arrête l'écoute et rend la main une fois tout le texte reçu ; rend le message d'échec, null sinon.</summary>
    Task<string?> StopTranscriptionAsync();

    /// <summary>Abandonne la transcription en cours.</summary>
    Task CancelTranscriptionAsync();
}

/// <summary>Dictée de Mistral Vibe : micro et transcription par l'agent, texte reçu par morceaux.</summary>
public sealed class VibeDictation : ChatDictation
{
    private const string NotStartedMessage = "Mistral Vibe did not start the dictation.";
    private const string FailedMessage = "Mistral Vibe dictation failed: {0}";

    private readonly IVoiceTranscriber _transcriber;
    private Task<string?> _starting = Task.FromResult<string?>(null);
    private string _text = "";
    private int _version;

    public VibeDictation(IVoiceTranscriber transcriber, TimeProvider clock, Func<string> getDraft, Action<string> setDraft)
        : base(clock, getDraft, setDraft)
    {
        _transcriber = transcriber;
        transcriber.TranscriptionDelta += OnDelta;
        transcriber.TranscriptionFailed += OnFailed;
    }

    protected override void BeginRecording()
    {
        _text = "";
        StartAsync(++_version).Forget();
    }

    protected override void EndRecording()
    {
        SetDeadline(OnDeadline, FinalTimeout);
        StopAsync(_version).Forget();
    }

    public override void Cancel()
    {
        if (!IsActive)
            return;
        _version++;
        base.Cancel();
        CancelAsync().Forget();
    }

    private async Task StartAsync(int version)
    {
        _starting = AnswerAsync(_transcriber.StartTranscriptionAsync);
        var error = await _starting;
        if (version != _version)
            return;
        if (error is null)
        {
            Listening();
            return;
        }
        Log.Warning($"Dictée : Vibe n'a pas commencé l'écoute ({error}).");
        Message = Localizer.Instance.Format(FailedMessage, error);
        _version++;
        Fail();
        Finish();
    }

    private async Task StopAsync(int version)
    {
        // Arrêt demandé avant la réponse au démarrage : envoyé ensuite, sinon il ne trouverait rien à arrêter.
        if (await _starting is not null || version != _version)
            return;
        var error = await AnswerAsync(_transcriber.StopTranscriptionAsync);
        if (version != _version)
            return;
        if (error is not null)
            Message = Localizer.Instance.Format(FailedMessage, error);
        Log.Info("Dictée : texte final reçu.");
        _version++;
        Finish();
    }

    private async Task CancelAsync()
    {
        await _starting;
        await AnswerAsync(async () =>
        {
            await _transcriber.CancelTranscriptionAsync();
            return null;
        });
    }

    /// <summary>Appel à l'agent : son arrêt ou son refus deviennent un message d'échec.</summary>
    private static async Task<string?> AnswerAsync(Func<Task<string?>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception exception) when (exception is Providers.Rpc.RpcException or IOException
                                              or ObjectDisposedException or OperationCanceledException)
        {
            return exception.Message;
        }
    }

    private void OnDelta(string delta)
    {
        if (!IsActive)
            return;
        Listening();
        _text += delta;
        Show(_text.Trim());
    }

    private void OnFailed(string error)
    {
        if (!IsActive)
            return;
        Log.Warning($"Dictée : échec de la transcription de Vibe ({error}).");
        Message = Localizer.Instance.Format(FailedMessage, error);
        Cancel();
        Finish();
    }

    private void OnDeadline(object? state)
    {
        if (CurrentPhase != Phase.Stopping)
            return;
        Log.Warning("Dictée : texte final non reçu, passage dicté retiré.");
        Expire(NotStartedMessage);
        _version++;
        CancelAsync().Forget();
        Finish();
    }
}
