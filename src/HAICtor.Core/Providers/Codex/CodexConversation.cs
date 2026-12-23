using HAICtor.Core.Providers.Rpc;

namespace HAICtor.Core.Providers.Codex;

/// <summary>
/// Conversation vocale sur le fil d'une session Codex. Ce qui est dit arrive dans le fil par les notifications de la
/// session, le travail demandé par ses tours. À appeler sur le fil de l'interface, où les évènements sont levés.
/// </summary>
internal sealed class CodexConversation(Func<CodexClient> client, Func<string?> threadId, Func<IVoicePeer>? createPeer, Action<Action> post)
    : IVoiceConversation
{
    private CodexVoice? _voice;
    private int _version;

    public bool IsActive { get; private set; }

    public bool IsListening { get; private set; }

    public event EventHandler? Changed;

    public event Action<string>? Failed;

    public event Action<string>? Heard;

    public async Task StartAsync()
    {
        if (IsActive || createPeer is null || threadId() is not { } thread)
            return;
        var version = ++_version;
        Set(active: true, listening: false);
        var peer = createPeer();
        CodexVoice? voice = null;
        try
        {
            var offer = await peer.OpenAsync(playsSound: true);
            if (version != _version)
            {
                peer.Dispose();
                return;
            }
            voice = _voice = new CodexVoice(client(), peer, thread);
            voice.Ended += error => post(() => OnEnded(voice, error));
            voice.Said += (role, text) =>
            {
                if (role == "user")
                    post(() => Heard?.Invoke(text));
            };
            await voice.StartAsync(offer);
            // Arrêtée pendant la liaison : StopAsync l'a déjà refermée.
            if (version == _version)
                Set(active: true, listening: true);
        }
        catch (Exception exception) when (exception is RpcException or IOException or InvalidOperationException)
        {
            if (voice is null)
                peer.Dispose();
            if (version != _version)
                return;
            await StopAsync();
            Failed?.Invoke(exception.Message);
        }
    }

    public async Task StopAsync()
    {
        _version++;
        var voice = _voice;
        _voice = null;
        Set(active: false, listening: false);
        if (voice is not null)
            await voice.StopAsync();
    }

    /// <summary>Session fermée ou reprise dans le terminal : micro coupé tout de suite.</summary>
    public void Drop()
    {
        _version++;
        _voice?.Dispose();
        _voice = null;
        Set(active: false, listening: false);
    }

    private void OnEnded(CodexVoice voice, string? error)
    {
        // Pendant la liaison, l'erreur est rendue par StartAsync.
        if (voice != _voice || !IsListening)
            return;
        Drop();
        if (!string.IsNullOrEmpty(error))
            Failed?.Invoke(error);
    }

    private void Set(bool active, bool listening)
    {
        if (IsActive == active && IsListening == listening)
            return;
        IsActive = active;
        IsListening = listening;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
