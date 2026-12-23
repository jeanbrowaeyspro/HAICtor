using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Json;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Providers.Codex;

/// <summary>
/// Dictée par la voix de Codex, dans un fil jetable qui ne sert qu'à elle : la session affichée n'en voit rien. Codex
/// lance un tour avec chaque phrase entendue, interrompu aussitôt. Les évènements sont levés sur le fil de lecture.
/// </summary>
internal sealed class CodexDictation : IDisposable
{
    /// <summary>Attente d'une phrase pas encore transcrite, une fois le micro coupé.</summary>
    internal TimeSpan QuietDelay { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>Attente de la fin d'une phrase commencée.</summary>
    internal TimeSpan SentenceDelay { get; init; } = TimeSpan.FromSeconds(6);

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(50);

    private readonly CodexClient _client;
    private readonly CodexVoice _voice;
    private long _heardAt = Environment.TickCount64;
    private volatile bool _inSentence;
    private bool _needsSpace;

    private CodexDictation(CodexClient client, CodexVoice voice)
    {
        _client = client;
        _voice = voice;
        _voice.Heard += OnHeard;
        _voice.Said += OnSaid;
        _voice.Ended += error => Failed?.Invoke(error ?? "The voice session was closed.");
        _client.Notification += OnNotification;
    }

    /// <summary>Morceau de texte dicté.</summary>
    public event Action<string>? Delta;

    /// <summary>Dictée interrompue d'elle-même.</summary>
    public event Action<string>? Failed;

    /// <summary>Fil réservé à la dictée.</summary>
    public string ThreadId => _voice.ThreadId;

    /// <summary>Ouvre le micro et le fil réservé en même temps, puis la session vocale.</summary>
    /// <param name="created">Appelé dès que la dictée existe, avant que la première phrase puisse arriver.</param>
    public static async Task<CodexDictation> StartAsync(CodexClient client, IVoicePeer peer, string directory, string model,
        Action<CodexDictation> created)
    {
        CodexVoice? voice = null;
        try
        {
            var opening = peer.OpenAsync(playsSound: false);
            var thread = await client.StartThreadAsync(directory, new CodexSettings(PermissionMode.Manual, model, ""), ephemeral: true);
            voice = new CodexVoice(client, peer, thread.Id);
            var dictation = new CodexDictation(client, voice);
            created(dictation);
            // Transcription seule : l'agent ne reçoit ni le contexte de la session ni les demandes dictées.
            await voice.StartAsync(await opening, new JsonObject { ["includeStartupContext"] = false, ["clientManagedHandoffs"] = true });
            return dictation;
        }
        catch when (voice is null)
        {
            peer.Dispose();
            throw;
        }
    }

    /// <summary>Coupe le micro, attend la fin de la transcription puis referme.</summary>
    public async Task StopAsync()
    {
        _voice.Mute();
        var muted = Environment.TickCount64;
        while (true)
        {
            var now = Environment.TickCount64;
            var quiet = now - Math.Max(muted, Interlocked.Read(ref _heardAt));
            if (quiet >= (_inSentence ? SentenceDelay : QuietDelay).TotalMilliseconds)
                break;
            await Task.Delay(Step);
        }
        await CancelAsync();
    }

    /// <summary>Referme sans attendre la suite du texte.</summary>
    public async Task CancelAsync()
    {
        await _voice.StopAsync();
        Dispose();
        await _client.ForgetAsync(ThreadId);
    }

    public void Dispose()
    {
        _client.Notification -= OnNotification;
        _voice.Dispose();
    }

    private void OnHeard(string role, string text)
    {
        if (role != "user" || text.Length == 0)
            return;
        Interlocked.Exchange(ref _heardAt, Environment.TickCount64);
        _inSentence = true;
        Delta?.Invoke(_needsSpace && !char.IsWhiteSpace(text[0]) ? " " + text : text);
        _needsSpace = false;
    }

    private void OnSaid(string role, string text)
    {
        if (role != "user")
            return;
        _inSentence = false;
        _needsSpace = true;
    }

    private void OnNotification(string method, JsonElement parameters)
    {
        if (method == "turn/started" && CodexClient.ThreadOf(parameters) == ThreadId
            && parameters.TryGetProperty("turn", out var turn) && JsonText.Text(turn, "id") is { } id)
            InterruptAsync(id).Forget();
    }

    private async Task InterruptAsync(string turnId)
    {
        try
        {
            await _client.InterruptAsync(ThreadId, turnId);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Codex : tour de la dictée déjà fini ({exception.Message})");
        }
    }
}
