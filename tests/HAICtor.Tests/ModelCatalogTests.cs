using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;

namespace HAICtor.Tests;

/// <summary>Liste unique des modèles Claude et Mistral, fournisseur déduit du modèle, effort le plus proche.</summary>
[Collection(nameof(ModelCatalog))]
public sealed class ModelCatalogTests : IDisposable
{
    private static readonly AcpChoice[] Vibe =
    [
        new("mistral-large-4-0", "Mistral Large 4", ["low", "medium", "high"]),
        new("zai-glm-5-3-flash", "GLM 5.3 Flash (Mistral Hosted)", ["low", "high", "max"]),
    ];

    public ModelCatalogTests() => ModelCatalog.SetMistral(Vibe);

    public void Dispose()
    {
        ModelCatalog.SetMistral([]);
        ModelCatalog.SetClaudeUsed([]);
        ModelCatalog.SetClaudeListed([]);
        ModelCatalog.SetDefault("");
    }

    /// <summary>Famille inconnue de HAICtor trouvée dans .claude.json : proposée après les autres, lancée par son identifiant complet.</summary>
    [Fact]
    public void NewClaudeFamily_ComesFromTheListOfClaudeCode()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Path, ClaudeModelList.FileName);
        Assert.Empty(ClaudeModelList.Read([temp.Path])!);
        File.WriteAllText(file, """{"additionalModelCostsCache":{"claude-saga-1":{},"claude-opus-5-6":{},"claude-saga-1-2-20300101":{},"autre":{}}}""");

        ModelCatalog.SetClaudeListed(ClaudeModelList.Read([temp.Path])!);

        Assert.Equal(["", "fable", "opus", "sonnet", "haiku", "saga"], SessionCommands.Models.Select(model => model.Value));
        Assert.Equal("Saga 1.2", SessionCommands.Models[^1].Label);
        Assert.Equal("saga", SessionCommands.ForClaude(new SessionOptions { Model = "saga" }).Model);
        Assert.Equal("/model claude-saga-1-2", SessionCommands.Model("saga"));
        Assert.Equal("/model opus", SessionCommands.Model("opus"));
        Assert.Equal("/model default", SessionCommands.Model(""));

        // Champ absent ou d'une autre forme : les familles connues. Fichier en cours d'écriture : rien à changer.
        File.WriteAllText(file, """{"additionalModelCostsCache":null}""");
        Assert.Empty(ClaudeModelList.Read([temp.Path])!);
        File.WriteAllText(file, """{"additionalModel""");
        Assert.Null(ClaudeModelList.Read([temp.Path]));
    }

    /// <summary>Barre : modèle des nouvelles sessions marqué, "Modèle par défaut" seulement s'il sert.</summary>
    [Fact]
    public void BarChoices_MarkTheDefault()
    {
        Assert.Contains(ModelCatalog.ChoicesFor("opus"), choice => choice.Value == "");

        ModelCatalog.SetDefault("sonnet");
        var choices = ModelCatalog.ChoicesFor("opus");

        Assert.DoesNotContain(choices, choice => choice.Value == "");
        Assert.Equal("sonnet", Assert.Single(choices, choice => choice.IsDefault).Value);
        Assert.Contains(ModelCatalog.ChoicesFor(""), choice => choice.Value == "");
    }

    /// <summary>"opus[1m]" enregistré par une version précédente : devient "opus".</summary>
    [Fact]
    public void RetiredOpus1M_BecomesOpus()
    {
        Assert.Equal("opus", new SessionOptions { Model = "opus[1m]" }.Model);
        Assert.Equal("opus", System.Text.Json.JsonSerializer.Deserialize<SessionOptions>("""{"model":"opus[1m]"}""", JsonFile.Options)!.Model);
    }

    /// <summary>Version la plus haute utilisée sur le poste, sinon la plus haute au tarif connu ; un modèle plus ancien n'y change rien.</summary>
    [Fact]
    public void ClaudeModels_ShowTheVersionInUse()
    {
        var changes = 0;
        void Count(object? sender, EventArgs e) => changes++;
        ModelCatalog.Changed += Count;
        try
        {
            ModelCatalog.SetClaudeUsed(["claude-opus-9-10[1m]", "claude-opus-9-9", "claude-sonnet-4-6", "claude-haiku-9-20300101", "mistral-large-4-0", "<synthetic>"]);
            ModelCatalog.SetClaudeUsed(["claude-opus-9-10", "claude-sonnet-4-6", "claude-haiku-9"]);
        }
        finally
        {
            ModelCatalog.Changed -= Count;
        }

        Assert.Equal(1, changes);
        var labels = ModelCatalog.Models.Where(model => model.Group == ModelCatalog.ClaudeGroup).Select(model => model.Label).ToList();
        Assert.Equal(["Default model", "Fable 5.2", "Opus 9.10", "Sonnet 4.6", "Haiku 9"], labels);
    }

    /// <summary>Barre Codex : seule la dernière version de chaque famille, plus celle de la session et le défaut.</summary>
    [Fact]
    public void BarChoices_CodexShowsOnlyTheLatestOfEachFamily()
    {
        ModelCatalog.SetCodex(
        [
            new CodexModel("gpt-6.3-astra", "GPT-6.3-Astra", ["low"], false),
            new CodexModel("gpt-6.2-astra", "GPT-6.2-Astra", ["low"], false),
            new CodexModel("gpt-6-astra", "GPT-6-Astra", ["low", "high"], false),
            new CodexModel("gpt-6.2-sol", "GPT-6.2-Sol", ["low"], false),
            new CodexModel("gpt-6-sol", "GPT-6-Sol", ["low"], false),
            new CodexModel("gpt-6-luna", "GPT-6-Luna", ["low"], false),
            new CodexModel("gpt-5.6-luna", "GPT-5.6-Luna", ["low"], false),
            new CodexModel("codex-auto-review", "Codex Auto Review", ["medium"], false),
        ]);
        try
        {
            var choices = ModelCatalog.ChoicesFor("gpt-6-astra").Where(choice => choice.Group == ModelCatalog.CodexGroup).ToList();

            // La version en vigueur de la session reste proposée, les autres anciennes versions non.
            Assert.Equal(["gpt-6.3-astra", "gpt-6-astra", "gpt-6.2-sol", "gpt-6-luna", "codex-auto-review"],
                choices.Select(choice => choice.Value));

            // Le défaut reste proposé et marqué, même ancien.
            ModelCatalog.SetDefault("gpt-6-sol");
            var withDefault = ModelCatalog.ChoicesFor("gpt-6.3-astra");
            Assert.Equal("gpt-6-sol", Assert.Single(withDefault, choice => choice.IsDefault).Value);

            // La liste complète garde les anciennes versions : fournisseur et efforts les connaissent toujours.
            Assert.Equal(SessionProvider.Codex, ModelCatalog.ProviderOf("gpt-6.2-astra"));
            Assert.Equal(["low", "high"], ModelCatalog.EffortsFor("gpt-6-astra").Select(effort => effort.Value));
        }
        finally
        {
            ModelCatalog.SetCodex([]);
            ModelCatalog.SetDefault("");
        }
    }

    [Fact]
    public void SettingChoices_OfferEveryAgent_AndKeepAModelNotReadYet()
    {
        Assert.Equal(["", "fable", "opus", "sonnet", "haiku", "mistral-large-4-0", "zai-glm-5-3-flash"],
            ModelCatalog.SettingChoices("").Select(choice => choice.Value));
        var choices = ModelCatalog.SettingChoices("gpt-6-sol").Select(choice => choice.Value).ToList();
        Assert.Equal(("", "gpt-6-sol"), (choices[0], choices[^1]));
    }

    [Fact]
    public void Models_ListClaudeThenMistral_WithTheirProvider()
    {
        var models = ModelCatalog.Models;

        Assert.Equal(["", "fable", "opus", "sonnet", "haiku", "mistral-large-4-0", "zai-glm-5-3-flash"],
            models.Select(model => model.Value));
        Assert.Equal(["Claude", "Mistral"], models.Select(model => model.Group).Distinct());
        Assert.Equal(SessionProvider.Mistral, ModelCatalog.ProviderOf("mistral-large-4-0"));
        Assert.Equal(SessionProvider.Claude, ModelCatalog.ProviderOf("opus"));
        Assert.Equal(SessionProvider.Claude, ModelCatalog.ProviderOf(""));
        Assert.Equal("zai-glm-5-3-flash", ModelCatalog.SmallestMistral());
    }

    [Fact]
    public void Efforts_FollowTheModel_AndTheNearestLevelIsKept()
    {
        Assert.Equal(["low", "medium", "high"], ModelCatalog.EffortsFor("mistral-large-4-0").Select(effort => effort.Value));
        Assert.Equal(SessionCommands.Efforts, ModelCatalog.EffortsFor("sonnet"));

        Assert.Equal("high", ModelCatalog.NearestEffort("max", "mistral-large-4-0"));
        Assert.Equal("high", ModelCatalog.NearestEffort("xhigh", "mistral-large-4-0"));
        Assert.Equal("medium", ModelCatalog.NearestEffort("medium", "mistral-large-4-0"));
        Assert.Equal("low", ModelCatalog.NearestEffort("medium", "zai-glm-5-3-flash"));
        Assert.Equal("", ModelCatalog.NearestEffort("", "mistral-large-4-0"));
        Assert.Equal("max", ModelCatalog.NearestEffort("max", "opus"));
    }

    [Fact]
    public async Task ModelOfTheOtherProvider_AsksForASwitch_WithoutTypingIt()
    {
        var console = new RecordingConsole();
        var controls = new SessionControls(console, new SessionOptions { Model = "opus", Effort = "max" });
        string? requested = null;
        controls.ProviderSwitchRequested += (_, model) => requested = model;

        controls.Model = "sonnet";
        controls.Model = "mistral-large-4-0";
        await controls.Sending;

        Assert.Equal(["/model sonnet"], console.Quiet);
        Assert.Equal("mistral-large-4-0", requested);
        Assert.Equal(["low", "medium", "high"], controls.EffortChoices.Select(effort => effort.Value));
    }

    [Fact]
    public void FailedSwitch_BringsBackThePreviousModel()
    {
        var controls = new SessionControls(new RecordingConsole(), new SessionOptions { Model = "opus", Effort = "max" });

        controls.Model = "mistral-large-4-0";
        controls.SwitchDot = SessionState.Running;
        Assert.False(controls.CanCompact);
        Assert.Equal(SessionState.Running, controls.CompactionDot);
        controls.CancelSwitch();

        Assert.Equal("opus", controls.Model);
        Assert.Null(controls.ModelBeforeSwitch);
        Assert.Null(controls.CompactionDot);
        Assert.Contains(controls.EffortChoices, effort => effort.Value == "max");
    }

    [Fact]
    public void RequestedSwitch_KeepsTheChosenModel_WhenTheAgentReportsItsOwn()
    {
        var controls = new SessionControls(new RecordingConsole(), new SessionOptions { Model = "mistral-large-4-0", Effort = "high" })
        {
            Provider = SessionProvider.Mistral,
        };

        controls.Model = "opus";
        controls.Effort = "max";
        controls.SyncApplied(PermissionMode.Plan, "zai-glm-5-3-flash", "low");

        Assert.Equal("opus", controls.Model);
        Assert.Equal("max", controls.Effort);
        Assert.Equal(PermissionMode.Plan, controls.PermissionMode);
        Assert.Equal("zai-glm-5-3-flash", controls.ModelBeforeSwitch);
    }

    [Fact]
    public async Task ModelOfTheRunningAgent_AbandonsTheRequestedSwitch()
    {
        var console = new RecordingConsole();
        var controls = new SessionControls(console, new SessionOptions { Model = "opus" });

        controls.Model = "mistral-large-4-0";
        controls.SwitchDot = SessionState.Finished;
        controls.Model = "sonnet";
        await controls.Sending;

        Assert.Null(controls.ModelBeforeSwitch);
        Assert.Null(controls.CompactionDot);
        Assert.Equal(["/model sonnet"], console.Quiet);
        controls.SyncApplied(null, "haiku", null);
        Assert.Equal("haiku", controls.Model);
    }

    [Fact]
    public void SessionOpenedWithAMistralModel_HasTheMistralProvider()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Scierie", temp.Path);
        var session = store.AddSession(project, Assert.Single(project.Environments), "Demande");
        store.SetSessionOptions(session, new SessionOptions { Model = "mistral-large-4-0", Effort = "high" });

        // Calcul fait par SessionManager.Start pour une session jamais lancée, sans lancer Vibe.
        var options = store.ChosenOptionsOf(session);

        Assert.Equal("mistral-large-4-0", options.Model);
        Assert.Equal(SessionProvider.Mistral, ModelCatalog.ProviderOf(options.Model));
    }

    [Fact]
    public void SameModelList_IsNotReplaced()
    {
        var controls = new SessionControls(new RecordingConsole(), new SessionOptions());
        var list = controls.ModelChoices;

        controls.RefreshModels();

        Assert.Same(list, controls.ModelChoices);
    }

    [Fact]
    public void StoppedSession_KeepsTheChoiceForItsNextLaunch()
    {
        var controls = SessionControls.Stopped(new SessionOptions { Model = "opus" });
        var switched = false;
        controls.ProviderSwitchRequested += (_, _) => switched = true;

        controls.Model = "mistral-large-4-0";
        controls.Model = null!;

        Assert.False(switched);
        Assert.Equal("mistral-large-4-0", controls.Options.Model);
    }

    [Fact]
    public void Next_message_of_a_stopped_session_goes_to_the_agent_of_the_model_chosen_for_its_relaunch()
    {
        var claude = SessionControls.Stopped(new SessionOptions());
        Assert.Equal(SessionProvider.Claude, claude.NextProvider);
        claude.Model = "mistral-large-4-0";
        Assert.Equal(SessionProvider.Mistral, claude.NextProvider);

        // Modèle par défaut ou inconnu : l'agent de la session.
        var mistral = SessionControls.Stopped(new SessionOptions(), SessionProvider.Mistral);
        Assert.Equal(SessionProvider.Mistral, mistral.NextProvider);
        mistral.Model = "sonnet";
        Assert.Equal(SessionProvider.Claude, mistral.NextProvider);
    }
}
