using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Json;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers.Codex;
using Microsoft.Web.WebView2.Core;

namespace HAICtor.Audio;

/// <summary>
/// Micro, haut-parleur et liaison WebRTC d'une session vocale, tenus par un navigateur Edge WebView2 sans fenêtre, qui
/// annule l'écho. Tout se passe sur le fil de l'interface, où le navigateur doit vivre.
/// </summary>
/// <param name="folder">Dossier du navigateur, distinct de celui de l'aperçu des fichiers : ses options diffèrent.</param>
internal sealed class WebRtcPeer(string folder, Dispatcher dispatcher) : IVoicePeer
{
    private const string Page = """
        <script>
        const post = message => chrome.webview.postMessage(message);
        const player = new Audio();
        player.autoplay = true;
        let connection, microphone;
        function mute() { microphone.getTracks().forEach(track => track.enabled = false); }
        async function start() {
          microphone = await navigator.mediaDevices.getUserMedia({audio: {echoCancellation: true, noiseSuppression: true}});
          connection = new RTCPeerConnection();
          microphone.getTracks().forEach(track => connection.addTrack(track, microphone));
          connection.ontrack = event => { player.srcObject = event.streams[0]; };
          connection.createDataChannel("oai-events");
          connection.onconnectionstatechange = () => post({state: connection.connectionState});
          await connection.setLocalDescription(await connection.createOffer());
          post({offer: connection.localDescription.sdp});
        }
        chrome.webview.addEventListener("message", event =>
          connection.setRemoteDescription({type: "answer", sdp: event.data}).catch(error => post({error: String(error)})));
        start().catch(error => post({error: String(error), microphone: !microphone}));
        </script>
        """;

    /// <summary>Fenêtre réservée aux messages : le navigateur n'est jamais affiché.</summary>
    private static readonly IntPtr MessageOnlyWindow = new(-3);

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    private readonly TaskCompletionSource<string> _offer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2Controller? _controller;
    private bool _disposed;

    /// <summary>Options ajoutées au navigateur : faux micro et son coupé des essais.</summary>
    internal string BrowserArguments { get; init; } = "";

    public event Action<string>? Failed;

    public Task<string> OpenAsync(bool playsSound) => dispatcher.InvokeAsync(() => OpenBrowserAsync(playsSound)).Task.Unwrap();

    public Task ConnectAsync(string answer) => dispatcher.InvokeAsync(() =>
    {
        if (_controller is null)
            throw new IOException("The voice session was closed.");
        _controller.CoreWebView2.PostWebMessageAsString(answer);
        return _connected.Task;
    }).Task.Unwrap();

    public void Mute() => dispatcher.InvokeAsync(() => _controller?.CoreWebView2.ExecuteScriptAsync("mute()"));

    public void PlaySound(bool on) => dispatcher.InvokeAsync(() =>
    {
        if (_controller is not null)
            _controller.CoreWebView2.IsMuted = !on;
    });

    private async Task<string> OpenBrowserAsync(bool playsSound)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var page = Path.Combine(folder, "voice.html");
            await File.WriteAllTextAsync(page, Page);
            var environment = await CoreWebView2Environment.CreateAsync(null, folder,
                new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required " + BrowserArguments));
            var controller = await environment.CreateCoreWebView2ControllerAsync(MessageOnlyWindow);
            if (_disposed)
            {
                controller.Close();
                throw new IOException("The voice session was closed.");
            }
            _controller = controller;
            var browser = controller.CoreWebView2;
            browser.IsMuted = !playsSound;
            browser.PermissionRequested += (_, e) =>
            {
                if (e.PermissionKind == CoreWebView2PermissionKind.Microphone)
                    e.State = CoreWebView2PermissionState.Allow;
            };
            browser.WebMessageReceived += (_, e) => OnMessage(e.WebMessageAsJson);
            browser.ProcessFailed += (_, e) => Fail($"WebView2: {e.ProcessFailedKind}");
            browser.Navigate(new Uri(page).AbsoluteUri);
            return await _offer.Task.WaitAsync(OpenTimeout);
        }
        catch (WebView2RuntimeNotFoundException exception)
        {
            throw new IOException(Localizer.Instance["The Microsoft Edge WebView2 runtime is needed to use the microphone."], exception);
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException or TimeoutException or InvalidOperationException)
        {
            throw new IOException(exception.Message, exception);
        }
    }

    private void OnMessage(string json)
    {
        using var document = JsonDocument.Parse(json);
        var message = document.RootElement;
        if (JsonText.Text(message, "offer") is { } offer)
        {
            _offer.TrySetResult(offer);
        }
        else if (JsonText.Text(message, "error") is { } error)
        {
            Log.Warning($"Voix : {error}");
            Fail(message.TryGetProperty("microphone", out var microphone) && microphone.ValueKind == JsonValueKind.True
                ? Localizer.Instance["No microphone found, or Windows does not let applications use it."] : error);
        }
        else if (JsonText.Text(message, "state") is { } state)
        {
            Log.Info($"Voix : liaison {state}");
            if (state == "connected")
                _connected.TrySetResult();
            else if (state == "failed")
                Fail(Localizer.Instance["The voice connection was lost."]);
        }
    }

    private void Fail(string error)
    {
        if (_disposed)
            return;
        End(error);
        Failed?.Invoke(error);
    }

    /// <summary>Personne n'attend plus une étape déjà passée : son échec est lu ici.</summary>
    private void End(string error)
    {
        _offer.TrySetException(new IOException(error));
        _connected.TrySetException(new IOException(error));
        _ = _offer.Task.Exception;
        _ = _connected.Task.Exception;
    }

    public void Dispose()
    {
        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(Dispose);
            return;
        }
        if (_disposed)
            return;
        _disposed = true;
        End("The voice session was closed.");
        _controller?.Close();
        _controller = null;
    }
}
