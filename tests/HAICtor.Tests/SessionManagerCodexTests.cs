using System.Text;
using HAICtor.Chat;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;
using HAICtor.Sessions;

namespace HAICtor.Tests;

/// <summary>Sessions Codex de la zone centrale, avec un script PowerShell qui répond à la place de codex app-server.</summary>
public sealed partial class SessionManagerTests
{
    /// <summary>
    /// Faux codex app-server : chaque tour répond "Réponse à" suivi du message, ou un résumé sur une copie jetable. Chaque
    /// demande reçue est notée dans demandes.txt, à côté de lui.
    /// </summary>
    private sealed class FakeCodex : IDisposable
    {
        private const string Script = """
            [Console]::InputEncoding = [Console]::OutputEncoding = New-Object Text.UTF8Encoding $false
            $log = Join-Path $PSScriptRoot 'demandes.txt'
            function Send($value) { [Console]::Out.WriteLine(($value | ConvertTo-Json -Compress -Depth 12)); [Console]::Out.Flush() }
            function Notify($method, $values) { Send @{ method = $method; params = $values } }
            $turns = 0
            while ($null -ne ($line = [Console]::In.ReadLine())) {
                [IO.File]::AppendAllText($log, $line + "`n")
                $message = $line | ConvertFrom-Json
                if ($null -eq $message.id -or -not $message.method) { continue }
                $p = $message.params
                $result = @{}
                $after = $null
                switch ($message.method) {
                    'account/read' { $result = @{ account = @{ type = 'chatgpt'; email = 'a@b.c'; planType = 'plus' } } }
                    'model/list' { $result = @{ data = @(
                        @{ model = 'essai-astra'; displayName = 'Essai Astra'; isDefault = $true
                           supportedReasoningEfforts = @(@{ reasoningEffort = 'low' }, @{ reasoningEffort = 'high' }) }
                        @{ model = 'essai-luna'; displayName = 'Essai Luna'; supportedReasoningEfforts = @(@{ reasoningEffort = 'low' }) }) } }
                    'account/rateLimits/read' { $result = @{ rateLimits = @{
                        primary = @{ usedPercent = 14; windowDurationMins = 300 }; secondary = @{ usedPercent = 9; windowDurationMins = 10080 } } } }
                    'thread/list' {
                        $list = @()
                        if (-not $p.archived) { $list = @(@{ id = 'dehors'; name = 'Fil du terminal'; cwd = (Split-Path $PSScriptRoot); createdAt = 1; updatedAt = 2 }) }
                        $result = @{ data = $list } }
                    'thread/start' { $result = @{ thread = @{ id = 'nouveau' }; model = 'essai-astra'; reasoningEffort = 'high' } }
                    'thread/resume' { $result = @{ thread = @{ id = $p.threadId; turns = @() }; model = 'essai-astra'; reasoningEffort = 'low' } }
                    'thread/fork' { $id = 'copie'; if ($p.ephemeral) { $id = 'jetable' }; $result = @{ thread = @{ id = $id }; model = 'essai-luna' } }
                    'turn/start' {
                        $turns++
                        $turn = "tour$turns"
                        $result = @{ turn = @{ id = $turn } }
                        $text = 'Réponse à ' + $p.input[0].text
                        if ($p.threadId -eq 'jetable') { $text = "DONE: Axes réglés.`nLEFT: Valider." }
                        $after = {
                            Notify 'turn/started' @{ threadId = $p.threadId; turn = @{ id = $turn } }
                            Notify 'item/completed' @{ threadId = $p.threadId; turnId = $turn; item = @{ type = 'agentMessage'; id = "m$turns"; text = $text } }
                            Notify 'turn/completed' @{ threadId = $p.threadId; turn = @{ id = $turn; status = 'completed' } }
                        } }
                }
                Send @{ id = $message.id; result = $result }
                if ($after) { & $after }
            }
            """;

        private readonly TempDirectory _temp = new();

        public FakeCodex()
        {
            var folder = Path.Combine(_temp.Path, "codex");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "codex.ps1"), Script, new UTF8Encoding(true));
            Executable = Path.Combine(folder, "codex.cmd");
            File.WriteAllText(Executable,
                "@powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0codex.ps1\"\r\n", Encoding.ASCII);
        }

        public string Executable { get; }

        /// <summary>Demandes reçues, une par ligne.</summary>
        public string Requests
        {
            get
            {
                var path = Path.Combine(Path.GetDirectoryName(Executable)!, "demandes.txt");
                if (!File.Exists(path))
                    return "";
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(file);
                return reader.ReadToEnd();
            }
        }

        public bool Received(string method, string text) =>
            Requests.Split('\n').Any(line => line.Contains($"\"{method}\"") && line.Contains(text));

        public void Dispose()
        {
            ModelCatalog.SetCodex([]);
            _temp.Dispose();
        }
    }

    private static CodexSession StartCodex(Fixture fixture, string name)
    {
        // Le modèle choisi à la création donne le fournisseur.
        ModelCatalog.SetCodex([new("essai-astra", "Essai Astra", ["low", "high"], true), new("essai-luna", "Essai Luna", ["low"], false)]);
        var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, name);
        session.LaunchOptions = fixture.Store.DefaultLaunchOptions() with { Model = "essai-astra" };
        fixture.Sidebar.Rebuild();
        fixture.Manager.Start(session);
        var codex = Assert.IsType<CodexSession>(fixture.Manager.FindRunning(session));
        PumpUntil(() => codex.IsAtRest);
        return codex;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewSession_GoesToCodex_WhenClaudeIsUnusable(bool claudeInstalled)
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeCodex();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), codexPath: () => agent.Executable);
            var installed = AgentAvailability.IsInstalled;
            // Seul compte : ChatGPT, dont les modèles ne sont pas encore lus.
            AgentAvailability.IsInstalled = provider => provider == SessionProvider.Codex || provider == SessionProvider.Claude && claudeInstalled;
            AgentAvailability.SetConnected(SessionProvider.Claude, false);
            AgentAvailability.SetConnected(SessionProvider.Codex, true);
            try
            {
                fixture.Environment.LaunchOptions = new SessionOptions { Model = "opus", Effort = "max" };
                var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Un seul compte");
                fixture.Sidebar.Rebuild();
                fixture.Manager.Start(session);
                var codex = Assert.IsType<CodexSession>(fixture.Manager.FindRunning(session));
                PumpUntil(() => codex.IsAtRest);
                Assert.Equal((SessionProvider.Codex, "essai-astra"), (session.Provider, codex.Controls.Model));
                Assert.Equal(claudeInstalled, ModelCatalog.ChoicesFor("essai-astra").Any(choice => choice.Group == ModelCatalog.ClaudeGroup));

                // Session Claude déjà lancée : elle garde son agent et ses choix.
                var started = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Déjà lancée");
                started.NeverStarted = false;
                fixture.Environment.LaunchOptions = new SessionOptions { Model = "opus" };
                Assert.Equal("opus", fixture.Store.ChosenOptionsOf(started).Model);

                // Environnement avec son propre compte Claude : l'état lu du compte par défaut ne le concerne pas.
                fixture.Environment.Variables = new() { ["CLAUDE_CONFIG_DIR"] = @"C:\cfg" };
                var own = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Autre compte");
                Assert.Equal(claudeInstalled ? SessionProvider.Claude : SessionProvider.Codex, fixture.Store.ProviderOfNewSession(own));
            }
            finally
            {
                AgentAvailability.IsInstalled = installed;
                AgentAvailability.SetConnected(SessionProvider.Claude, null);
                AgentAvailability.SetConnected(SessionProvider.Codex, null);
            }
        });
    }

    [Fact]
    public void Codex_ReadsModelsPlanAndOutsideThreads()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeCodex();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), codexPath: () => agent.Executable);
            CodexPlanUsage? recorded = null;
            fixture.Manager.CodexPlanRead += (plan, _) => recorded = plan;
            _ = fixture.Manager.CodexReading.RefreshAsync();
            PumpUntil(() => fixture.Store.Sessions.Any(session => session.CodexThreadId == "dehors"));

            Assert.Equal(["essai-astra", "essai-luna"], ModelCatalog.Models.Where(choice => choice.Group == ModelCatalog.CodexGroup).Select(choice => choice.Value));
            Assert.Equal((14.0, 9.0), (fixture.Manager.CodexPlan.Current!.FiveHours!.UsedPercent, fixture.Manager.CodexPlan.Current.Week!.UsedPercent));
            Assert.Equal(fixture.Manager.CodexPlan.Current, recorded);
            var outside = fixture.Store.Sessions.Single(session => session.CodexThreadId == "dehors");
            Assert.Equal(("Fil du terminal", SessionProvider.Codex, false), (outside.Name, outside.Provider, outside.NeverStarted));
            Assert.Equal("Fil du terminal", fixture.Node(outside).Name);

            // Même liste relue : rien n'est ajouté.
            var count = fixture.Store.Sessions.Count();
            Assert.False(new CodexThreadImport(fixture.Store).Apply([new CodexThread("dehors", "Renommé", "C:\\ailleurs", default, default)], []));
            Assert.Equal((count, "Renommé"), (fixture.Store.Sessions.Count(), outside.Name));
        });
    }

    [Fact]
    public void CodexSession_AnswersAndIsSummarizedByItsSmallModel()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeCodex();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), codexPath: () => agent.Executable, summaryModel: () => "haiku");
            var codex = StartCodex(fixture, "a");
            Assert.Equal("nouveau", codex.Session.CodexThreadId);
            Assert.Equal(("essai-astra", "high"), (codex.Controls.Model, codex.Controls.Effort));
            Assert.Equal(["low", "high"], codex.Controls.EffortChoices.Select(choice => choice.Value));
            // Aucun micro donné par l'application : pas de bouton de conversation.
            Assert.Null(codex.Chat.Conversation);

            var arrived = 0;
            fixture.Manager.SummaryArrived += (_, _) => arrived++;
            _ = codex.SendTextAsync("bonjour", submit: true);
            PumpUntil(() => arrived == 1);
            Assert.Equal(SessionState.Finished, codex.Session.State);
            Assert.Equal(new TurnSummary("Axes réglés.", "Valider."), codex.Session.Summary);
            Assert.True(agent.Received("thread/fork", "essai-luna"));
            Assert.Contains(codex.Chat.Items.OfType<Core.Chat.ChatReplyItem>(), item => item.Markdown.Contains("Réponse à bonjour"));
            Assert.DoesNotContain(codex.Chat.Items.OfType<Core.Chat.ChatReplyItem>(), item => item.Markdown.Contains("DONE"));
        });
    }

    [Fact]
    public void CodexSession_TellsCodexItsNameArchiveCopyAndDeletion()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeCodex();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), codexPath: () => agent.Executable);
            var codex = StartCodex(fixture, "a");
            var session = codex.Session;
            _ = codex.SendTextAsync("bonjour", submit: true);
            PumpUntil(() => session.State == SessionState.Finished);

            fixture.Store.Rename(session, "Réglage des axes");
            PumpUntil(() => agent.Received("thread/name/set", "des axes"));

            var prompt = codex.Chat.Items.OfType<Core.Chat.ChatPromptItem>().Single();
            Assert.True(prompt.HasActions);
            prompt.DuplicateCommand!.Execute(null);
            PumpUntil(() => fixture.Store.Sessions.Any(other => other.CodexThreadId == "copie"));

            fixture.Store.SetArchived(session, true);
            PumpUntil(() => agent.Received("thread/archive", "nouveau"));

            fixture.Store.Delete(session);
            PumpUntil(() => agent.Received("thread/delete", "nouveau"));
            // Encore donnée par Codex à la lecture suivante : elle ne revient pas.
            Assert.False(new CodexThreadImport(fixture.Store).Apply([new CodexThread("nouveau", "x", fixture.Project.Folder, default, default)], []));
        });
    }
}
