using HAICtor.Core.Activity;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Extensions;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Stats;
using HAICtor.Core.Transcripts;
using HAICtor.Core.Usage;

namespace HAICtor.Tests;

/// <summary>
/// Échantillons de Claude Code relevés sur la version <see cref="ClaudeCodeFormat.ValidatedVersion"/> (dossier
/// Samples, anonymisés) relus par HAICtor : à rejouer, et à remplacer par de nouveaux relevés, à chaque nouvelle version
/// de Claude Code (procédure dans RESTE_A_FAIRE.md).
/// </summary>
public sealed class ClaudeCodeFormatTests
{
    private static string SamplePath(string name) => Path.Combine(AppContext.BaseDirectory, "Samples", name);

    private static string Sample(string name) => File.ReadAllText(SamplePath(name));

    private static TerminalScreen Screen(string name) =>
        TerminalScreen.Read([.. File.ReadAllLines(SamplePath(name)).Select(line => new ScreenRow(line))]);

    [Fact]
    public void Terminal_screens_are_read()
    {
        var trust = Screen("menu-trust.txt").Choices!;
        Assert.Equal(["No, exit", "Yes, I trust this folder"], trust.OptionList);
        Assert.Equal(0, trust.Focused);

        var model = Screen("menu-model.txt").Choices!;
        Assert.Equal(["Default", "Haiku 5.5 ✔", "Sonnet 5.5"], model.OptionList);
        Assert.Equal((1, "Select model"), (model.Focused, model.Text));

        var working = Screen("working.txt");
        Assert.True(working.InputBox);
        Assert.False(working.Setup);

        // Premier lancement : choix du thème, sans aide de menu, réponse attendue dans le terminal.
        var theme = Screen("setup-theme.txt");
        Assert.True(theme.Setup);
        Assert.True(new SessionActivity { Screen = theme }.AsksInTerminal);

        // Dictée : écoute avec texte sur quatre lignes et niveau du micro, texte final, fin sans parole.
        Assert.Equal(new DictationScreen("Oh là là, il faut que je parle longtemps là. Ça va durer combien de temps cet essai? 30 secondes, "
            + "c'est hyper long. Pourquoi tu peux pas générer un texte tout seul toi-même? C'est bizarre de devoir générer un texte moi-même. "
            + "Comment je vais faire pour générer un texte moi-même? Il faut que je lise quelque chose, je vais lire le texte de solution "
            + "Twin43 reconnu.sln à la racine et .tsproj ou .hmiproj. Une question", Listening: true, Level: 7),
            Screen("voice-listening.txt").Dictation);
        Assert.Equal(new DictationScreen("Je parle. Je m'appelle Jean et je parle à Claude. Où es-tu, Claude? M'entends-tu? Allô, allô? "
            + "Je suis là. Je parle."), Screen("voice-final.txt").Dictation);
        Assert.Equal(new DictationScreen("", NoSpeech: true), Screen("voice-nospeech.txt").Dictation);
    }

    /// <summary>Écrans relevés sur Claude Code 2.1.346 : aide des menus en minuscules, trait "▔", confirmation du retour en arrière réécrite.</summary>
    [Fact]
    public void Terminal_screens_of_2_1_346_are_read()
    {
        static TerminalScreen Recent(string name) => Screen(Path.Combine("2.1.346", name));

        var trust = Recent("menu-trust.txt").Choices!;
        Assert.Equal(["No, exit", "Yes, I trust this folder"], trust.OptionList);
        Assert.Equal(0, trust.Focused);

        var model = Recent("menu-model.txt").Choices!;
        Assert.Equal(5, model.OptionList.Count);
        Assert.StartsWith("Sonnet 5.5 ✔", model.OptionList[model.Focused]);
        Assert.StartsWith("Select model\n", model.Text);

        Assert.True(Recent("menu-mcp.txt").Menu);

        // Tour en cours : "esc to interrupt" dans la barre du bas n'est pas l'aide d'un menu.
        var working = Recent("working.txt");
        Assert.True(working.InputBox);
        Assert.False(working.Menu);

        var question = Recent("question.txt").Choices!;
        Assert.Equal(["Rouge", "Bleu", "Type something else"], question.OptionList);
        Assert.Equal(["Submit answers", "Cancel"], Recent("question-review.txt").Choices!.OptionList);

        var list = Recent("rewind-list.txt").Rewind!;
        Assert.Equal((false, false, "(current)"), (list.Confirm, list.Empty, list.Focused));
        Assert.True(Recent("rewind-empty.txt").Rewind!.Empty);

        var confirmation = Recent("rewind-confirm.txt").Rewind!;
        Assert.True(confirmation.Confirm);
        Assert.Equal([ClaudeCodeFormat.Rewind.ConversationOption, "Summarize from here", "Summarize up to here", "Never mind"], confirmation.OptionList);
        Assert.Equal(0, confirmation.FocusedOption);

        var withCode = Recent("rewind-confirm-code.txt").Rewind!;
        Assert.True(withCode.Confirm);
        Assert.Equal([ClaudeCodeFormat.Rewind.BothOption, ClaudeCodeFormat.Rewind.ConversationOption, ClaudeCodeFormat.Rewind.CodeOption],
            withCode.OptionList.Take(3));
        Assert.Equal(0, withCode.FocusedOption);
    }

    /// <summary>Écrans relevés sur Claude Code 2.1.355 : premier lancement dans l'ordre où il se déroule, /model et retour en arrière.</summary>
    [Fact]
    public void Terminal_screens_of_2_1_355_are_read()
    {
        static TerminalScreen Recent(string name) => Screen(Path.Combine("2.1.355", name));

        // Écrans sans choix lisible : réponse attendue dans le terminal.
        foreach (var name in new[] { "setup-theme.txt", "setup-login.txt", "setup-security.txt" })
        {
            var setup = Recent(name);
            Assert.True(setup.Setup, name);
            Assert.True(new SessionActivity { Screen = setup }.AsksInTerminal, name);
        }

        var key = Recent("menu-api-key.txt").Choices!;
        Assert.Equal(["Yes", "No (recommended)"], key.OptionList);
        Assert.Equal(1, key.Focused);

        var trust = Recent("menu-trust.txt").Choices!;
        Assert.Equal(["No, exit", "Yes, I trust this folder"], trust.OptionList);
        Assert.Equal(0, trust.Focused);
        Assert.StartsWith("Trust this folder?", trust.Text);

        var server = Recent("menu-mcp-project.txt").Choices!;
        Assert.Equal(3, server.OptionList.Count);
        Assert.Equal((2, "Continue without using this MCP server"), (server.Focused, server.OptionList[2]));

        var model = Recent("menu-model.txt").Choices!;
        Assert.Equal((5, 0), (model.OptionList.Count, model.Focused));
        Assert.StartsWith("Select model\n", model.Text);

        var list = Recent("rewind-list.txt").Rewind!;
        Assert.Equal((false, false, "(current)"), (list.Confirm, list.Empty, list.Focused));
        Assert.True(Recent("rewind-empty.txt").Rewind!.Empty);

        var confirmation = Recent("rewind-confirm.txt").Rewind!;
        Assert.True(confirmation.Confirm);
        Assert.Equal([ClaudeCodeFormat.Rewind.ConversationOption, "Summarize from here", "Summarize up to here", "Never mind"], confirmation.OptionList);
    }

    [Fact]
    public void Command_outputs_are_read()
    {
        var connectors = ClaudeExtensions.ParseConnectors(Sample("mcp-list.txt"));
        Assert.Equal([ConnectorState.Connected, ConnectorState.NeedsAuthentication, ConnectorState.Failed], connectors.Select(c => c.State));
        Assert.True(connectors[0].IsClaudeAi);

        var plugins = ClaudeExtensions.ParsePlugins(Sample("plugin-list.json"));
        Assert.Equal([("outils@exemple", true, true), ("docs@exemple", false, false)], plugins.Select(p => (p.Id, p.IsInstalled, p.IsEnabled)));
        Assert.Equal(("1.0.14", "user", "Notices"), (plugins[0].Version, plugins[0].Scope, plugins[1].Description));
    }

    [Fact]
    public void Transcript_status_line_and_account_usage_are_read()
    {
        var transcript = new SessionTranscript();
        foreach (var line in File.ReadLines(SamplePath("transcript.jsonl")))
            transcript.Apply(line);
        var snapshot = transcript.Snapshot();
        Assert.Equal((SessionState.Finished, "claude-opus-5-5", 2L + 3567 + 65889, "auto"),
            (snapshot.State, snapshot.Model, snapshot.ContextTokens, snapshot.PermissionMode));

        var entries = File.ReadLines(SamplePath("transcript.jsonl")).SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true));
        Assert.Equal([TranscriptEntryKind.Prompt, TranscriptEntryKind.ToolUse, TranscriptEntryKind.ToolResult, TranscriptEntryKind.Text],
            entries.Select(entry => entry.Kind).Where(kind => kind != TranscriptEntryKind.Thinking));

        var usage = TranscriptUsageReader.Read(SamplePath("transcript.jsonl"), 0, null, "s");
        Assert.Equal(2, usage.Records.Count);
        Assert.Equal((65889L, 3567L, 884L, 408L), (usage.Records[1].Tokens.CacheRead, usage.Records[1].Tokens.CacheWrite1h,
            usage.Records[1].Tokens.Output, usage.Records[1].Tokens.Thinking));

        var status = StatusLineData.Parse(Sample("statusline.json"))!;
        Assert.Equal(("Opus 5.5", 45.4, 23.4, 61.5), (status.Model, status.ContextPercent, status.FiveHour?.UsedPercent, status.SevenDay?.UsedPercent));

        var account = AccountUsageClient.Parse(Sample("usage.json"))!;
        Assert.Equal((2.0, 0.0), (account.FiveHour?.Percent, account.SevenDay?.Percent));
    }

    [Fact]
    public void Installed_version_is_compared_with_the_validated_one()
    {
        var version = new ClaudeCodeVersion();
        Assert.False(version.IsNewerThanValidated);
        version.Set("2.1.0");
        Assert.False(version.IsNewerThanValidated);
        version.Set(ClaudeCodeFormat.ValidatedVersion);
        Assert.False(version.IsNewerThanValidated);
        version.Set("2.2.1");
        Assert.True(version.IsNewerThanValidated);
    }

    [Fact]
    public void FormatDrift_IsReportedOncePerKind()
    {
        var warnings = new List<string>();
        var drift = new FormatDrift((message, _, _) => warnings.Add(message));

        Assert.True(drift.Report(FunctionFamily.Extensions, "état de connecteur inconnu", "✔ Ready"));
        Assert.False(drift.Report(FunctionFamily.Extensions, "état de connecteur inconnu", "✔ Ready"));
        Assert.True(drift.Report(FunctionFamily.Extensions, "état de connecteur inconnu", "Paused"));
        Assert.True(drift.Report(FunctionFamily.Extensions, "ligne de .jsonl illisible"));

        Assert.Equal(3, warnings.Count);
        Assert.Contains(ClaudeCodeFormat.ValidatedVersion, warnings[0]);
        Assert.Contains("✔ Ready", warnings[0]);
    }
}
