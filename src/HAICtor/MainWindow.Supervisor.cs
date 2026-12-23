using System.Windows;
using HAICtor.Audio;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Supervision;
using HAICtor.Dialogs;
using HAICtor.Sessions;

namespace HAICtor;

/// <summary>Superviseur vocal : raccordement aux sessions, à l'annonce vocale, au forfait ChatGPT et à l'interface.</summary>
public partial class MainWindow
{
    internal Supervisor Supervisor { get; }

    private void OnSupervisorClick(object sender, RoutedEventArgs e) => Supervisor.Toggle();

    private Supervisor CreateSupervisor()
    {
        var host = new SupervisorHost(_store, SidebarModel, Sessions, Statistics.Database, SessionRequests.Open, () => this.BringToFront());
        var supervisor = new Supervisor(host, new SupervisorMemory(_paths.SupervisorFile), _settings.GetSupervisor, TimeProvider.System,
            action => Dispatcher.BeginInvoke(action))
        {
            CreateVoice = () => new CodexSupervisorVoice(OpenCodexAsync,
                () => new WebRtcPeer(Path.Combine(_paths.LocalDataDirectory, "WebView2Voice"), Dispatcher), CodexProcess.DataDirectory),
            Speak = Notifications.Announcer.Say,
            CloseOthers = Sessions.CloseConversations,
        };
        supervisor.Cue += _dictationSounds.Play;
        supervisor.PlanUsageChanged += usage => Sessions.SetCodexPlan(usage, partial: true);
        Sessions.CodexPlan.Changed += (_, _) => supervisor.OnPlan(Sessions.CodexPlan.Current);
        Sessions.ConversationHeard += supervisor.OnSessionHeard;
        Sessions.ConversationOpened += () =>
        {
            if (supervisor.IsActive)
                supervisor.Toggle();
        };
        void Watch(Session session, bool inspect)
        {
            if (!supervisor.IsEnabled)
                return;
            var view = host.View(session);
            supervisor.Watcher.Update(view);
            if (inspect)
                supervisor.Watcher.Inspect(view, host.Steps(session));
            supervisor.Refresh();
        }
        Sessions.ActivityChanged += (_, running) => Watch(running.Session, inspect: true);
        SidebarModel.SessionStateChanged += (_, session) => Watch(session, inspect: false);
        Notifications.Supervisor = supervisor;
        DashboardPanel.SupervisorView.DataContext = supervisor;
        SupervisorItem.DataContext = supervisor;
        supervisor.OnPlan(Sessions.CodexPlan.Current);
        return supervisor;
    }

    /// <summary>codex app-server du superviseur ; une mise à jour de Codex attend sa fin.</summary>
    private static async Task<CodexServer> OpenCodexAsync()
    {
        var codex = ExternalTools.Shared.Codex ?? throw new IOException("Codex is not installed.");
        var use = await CodexProcess.Gate.EnterAsync();
        CodexProcess? process = null;
        try
        {
            Directory.CreateDirectory(CodexProcess.DataDirectory);
            process = new CodexProcess(codex, CodexProcess.DataDirectory, new Dictionary<string, string>(), "Superviseur vocal");
            await process.Client.InitializeAsync("HAICtor", AboutContent.Version);
            return new CodexServer(process.Client, new Use(process, use));
        }
        catch
        {
            process?.Dispose();
            use.Dispose();
            throw;
        }
    }

    /// <summary>Processus et accès à Codex rendus ensemble, une seule fois.</summary>
    private sealed class Use(IDisposable process, IDisposable gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            process.Dispose();
            gate.Dispose();
        }
    }
}
