using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Json;
using HAICtor.Core.Providers.Rpc;

namespace HAICtor.Core.Providers.Codex;

/// <summary>Micro, haut-parleur et liaison WebRTC d'une session vocale, tenus par l'interface.</summary>
public interface IVoicePeer : IDisposable
{
    /// <summary>Liaison perdue ou micro refusé, avec le message à afficher.</summary>
    event Action<string>? Failed;

    /// <summary>Ouvre le micro et prépare la liaison ; offre SDP à donner à Codex.</summary>
    /// <param name="playsSound">Joue la voix de l'agent, sinon elle est ignorée.</param>
    Task<string> OpenAsync(bool playsSound);

    /// <summary>Réponse SDP de Codex ; rend la main une fois la liaison établie.</summary>
    Task ConnectAsync(string answer);

    /// <summary>Coupe le micro sans fermer la liaison : la fin de la parole est encore transcrite.</summary>
    void Mute();

    /// <summary>Joue ou coupe la voix de l'agent, micro inchangé.</summary>
    void PlaySound(bool on);
}

/// <summary>
/// Session vocale de Codex (thread/realtime) sur un fil : dictée dans un fil réservé, ou conversation dans celui de la
/// session. Les évènements sont levés sur le fil de lecture.
/// </summary>
internal sealed class CodexVoice : IDisposable
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);

    private readonly CodexClient _client;
    private readonly IVoicePeer _peer;
    private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _ended;

    public CodexVoice(CodexClient client, IVoicePeer peer, string threadId)
    {
        _client = client;
        _peer = peer;
        ThreadId = threadId;
        _client.Notification += OnNotification;
        _client.Closed += OnClosed;
        _peer.Failed += End;
    }

    public string ThreadId { get; }

    /// <summary>Phrase en cours : rôle ("user", "assistant") et morceau de texte.</summary>
    public event Action<string, string>? Heard;

    /// <summary>Phrase finie : rôle et texte.</summary>
    public event Action<string, string>? Said;

    /// <summary>Session vocale terminée d'elle-même, avec l'erreur s'il y en a une.</summary>
    public event Action<string?>? Ended;

    /// <summary>Démarre la session vocale et attend que la liaison soit établie.</summary>
    /// <param name="offer">Offre SDP du micro déjà ouvert.</param>
    /// <param name="options">Réglages de thread/realtime/start propres à l'usage, null sans réglage.</param>
    public async Task StartAsync(string offer, JsonObject? options = null)
    {
        var parameters = options ?? [];
        parameters["threadId"] = ThreadId;
        parameters["outputModality"] = "audio";
        parameters["version"] = "v3";
        parameters["transport"] = new JsonObject { ["type"] = "webrtc", ["sdp"] = offer };
        await _client.RequestAsync("thread/realtime/start", parameters);
        try
        {
            await _peer.ConnectAsync(await _answer.Task.WaitAsync(StartTimeout)).WaitAsync(StartTimeout);
        }
        catch (TimeoutException exception)
        {
            throw new IOException(exception.Message, exception);
        }
    }

    public void Mute() => _peer.Mute();

    /// <summary>Fait dire un texte à l'agent.</summary>
    public Task SayAsync(string text) =>
        _client.RequestAsync("thread/realtime/appendSpeech", new JsonObject { ["threadId"] = ThreadId, ["text"] = text });

    /// <summary>Referme la session vocale chez Codex, puis le micro.</summary>
    public async Task StopAsync()
    {
        var running = Interlocked.Exchange(ref _ended, 1) == 0;
        Dispose();
        if (!running)
            return;
        try
        {
            await _client.RequestAsync("thread/realtime/stop", new JsonObject { ["threadId"] = ThreadId });
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Diagnostics.Log.Info($"Codex : session vocale déjà refermée ({exception.Message})");
        }
    }

    public void Dispose()
    {
        _client.Notification -= OnNotification;
        _client.Closed -= OnClosed;
        _peer.Failed -= End;
        _peer.Dispose();
    }

    private void OnNotification(string method, JsonElement parameters)
    {
        if (CodexClient.ThreadOf(parameters) != ThreadId)
            return;
        switch (method)
        {
            case "thread/realtime/sdp":
                _answer.TrySetResult(JsonText.Text(parameters, "sdp") ?? "");
                break;
            case "thread/realtime/transcript/delta":
                Heard?.Invoke(JsonText.Text(parameters, "role") ?? "", JsonText.Text(parameters, "delta") ?? "");
                break;
            case "thread/realtime/transcript/done":
                Said?.Invoke(JsonText.Text(parameters, "role") ?? "", JsonText.Text(parameters, "text") ?? "");
                break;
            case "thread/realtime/error":
                End(JsonText.Text(parameters, "message") ?? "");
                break;
            case "thread/realtime/closed":
                End(null);
                break;
        }
    }

    private void OnClosed() => End("Codex closed.");

    private void End(string? error)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
            return;
        _answer.TrySetException(new IOException(error ?? "The voice session was closed."));
        // Personne n'attend plus la réponse si la liaison était déjà établie.
        _ = _answer.Task.Exception;
        Ended?.Invoke(error);
    }
}
