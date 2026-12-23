using System.Diagnostics;
using System.Windows.Threading;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Sessions;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Processes;

namespace HAICtor.Tests;

/// <summary>Session Mistral : arrêt de vibe-acp quand la session ne peut pas être créée.</summary>
[Collection(nameof(ModelCatalog))]
public class VibeSessionTests
{
    [Fact]
    public void Failed_creation_leaves_no_process()
    {
        using var temp = new TempDirectory();
        // cmd.exe sous un nom unique tient lieu de vibe-acp : il attend sur son entrée standard.
        var name = "vibe-" + Guid.NewGuid().ToString("N")[..12];
        var executable = Path.Combine(temp.Path, name + ".exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), executable);
        var session = new Session { Name = "Essai", Provider = SessionProvider.Mistral, VibeSessionId = "abc" };

        UiThread.Run(() =>
        {
            // Sans dossier des fils, la lecture de la copie échoue après le lancement du processus.
            Assert.ThrowsAny<Exception>(() => new VibeSession(new AgentSessionSetup(session, executable, temp.Path, new Dictionary<string, string>(),
                new SessionOptions(), TerminalPalette.Dark, () => new TerminalLaunchSpec("cmd.exe", ["/q"], temp.Path, new Dictionary<string, string?>()),
                null, Dispatcher.CurrentDispatcher, null!)));
        });

        Assert.True(SpinWait.SpinUntil(() => Process.GetProcessesByName(name).Length == 0, TimeSpan.FromSeconds(5)));
    }
}
