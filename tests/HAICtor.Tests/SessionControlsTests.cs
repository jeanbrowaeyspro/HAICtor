using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;

namespace HAICtor.Tests;

/// <summary>Choix de la barre de session et envois à Claude Code, sur un terminal factice.</summary>
public sealed class SessionControlsTests
{
    private const string ShiftTab = "\e[Z";

    private static (SessionControls Controls, RecordingConsole Console, List<SessionOptions> Saved) Create(SessionOptions? options = null)
    {
        var console = new RecordingConsole();
        var controls = new SessionControls(console, options ?? new SessionOptions()) { KeyDelay = TimeSpan.Zero };
        var saved = new List<SessionOptions>();
        controls.OptionsChanged += (_, _) => saved.Add(controls.Options);
        return (controls, console, saved);
    }

    [Theory]
    [InlineData(PermissionMode.Manual, PermissionMode.AcceptEdits, 1)]
    [InlineData(PermissionMode.Manual, PermissionMode.Auto, 3)]
    [InlineData(PermissionMode.Plan, PermissionMode.Manual, 2)]
    [InlineData(PermissionMode.Auto, PermissionMode.AcceptEdits, 2)]
    [InlineData(PermissionMode.Plan, PermissionMode.Plan, 0)]
    public void CycleSteps_FollowShiftTabOrder(PermissionMode from, PermissionMode to, int steps) =>
        Assert.Equal(steps, PermissionModes.CycleSteps(from, to));

    [Fact]
    public void PermissionModeNames_MatchClaudeCode()
    {
        Assert.Equal(["manual", "acceptEdits", "plan", "auto"], Enum.GetValues<PermissionMode>().Select(PermissionModes.CliName));
        Assert.Equal(PermissionMode.Manual, PermissionModes.Parse("default"));
        Assert.Equal(PermissionMode.AcceptEdits, PermissionModes.Parse("acceptEdits"));
        Assert.Null(PermissionModes.Parse("bypassPermissions"));
        Assert.Null(PermissionModes.Parse(null));
    }

    [Fact]
    public async Task PermissionMode_IsReachedWithShiftTab()
    {
        var (controls, console, saved) = Create(new SessionOptions { PermissionMode = PermissionMode.AcceptEdits });

        controls.PermissionMode = PermissionMode.Manual;
        controls.PermissionMode = PermissionMode.Plan;
        await controls.Sending;

        // AcceptEdits -> Manual : 3 appuis (plan, auto, manual), puis Manual -> Plan : 2 appuis.
        Assert.Equal(Enumerable.Repeat((ShiftTab, false), 5), console.Sent);
        Assert.Equal([PermissionMode.Manual, PermissionMode.Plan], saved.Select(o => o.PermissionMode));
    }

    [Fact]
    public async Task ModelEffortAndCompact_AreTypedAsCommands()
    {
        var (controls, console, saved) = Create(new SessionOptions { Effort = "high" });

        controls.Model = "opus[1m]";
        controls.Model = "opus[1m]";
        controls.Effort = "";
        controls.Model = "";
        controls.CompactCommand.Execute(null);
        await controls.Sending;

        Assert.Equal([("/model opus[1m]", true), ("/effort auto", true), ("/model default", true), ("/compact", true)], console.Sent);
        Assert.Equal(["/model opus[1m]", "/effort auto", "/model default"], console.Quiet);
        Assert.Equal(new SessionOptions(), saved[^1]);
        Assert.Equal(3, saved.Count);
    }

    [Fact]
    public async Task ModeReadInTranscript_IsAdoptedOnceWithoutSending()
    {
        var (controls, console, saved) = Create();
        var first = DateTimeOffset.UtcNow;

        // Maj+Tab tapé dans le terminal : le mode lu est adopté, rien n'est envoyé.
        controls.SyncPermissionMode("auto", first);
        Assert.Equal(PermissionMode.Auto, controls.PermissionMode);
        Assert.Empty(console.Sent);

        // Choix fait ensuite dans HAICtor : la même ligne relue ne le défait pas.
        controls.PermissionMode = PermissionMode.AcceptEdits;
        controls.SyncPermissionMode("auto", first);
        Assert.Equal(PermissionMode.AcceptEdits, controls.PermissionMode);
        await controls.Sending;
        Assert.Equal(Enumerable.Repeat((ShiftTab, false), 2), console.Sent);

        // Mode non proposé par HAICtor : ignoré.
        controls.SyncPermissionMode("bypassPermissions", first.AddSeconds(1));
        Assert.Equal(PermissionMode.AcceptEdits, controls.PermissionMode);
        Assert.Equal([PermissionMode.Auto, PermissionMode.AcceptEdits], saved.Select(o => o.PermissionMode));
    }

    [Fact]
    public void Bar_FollowsShownSessionAndTranslatesContext()
    {
        using var bar = new SessionBarViewModel();
        Assert.False(bar.IsVisible);
        Assert.Equal("", bar.ContextText);

        var (controls, _, _) = Create();
        bar.Current = controls;
        var changes = new List<string?>();
        bar.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        controls.ContextPercent = 42.4;

        Assert.True(bar.IsVisible);
        Assert.Equal("Context 42%", bar.ContextText);
        Assert.Contains(nameof(SessionBarViewModel.ContextText), changes);
        try
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            Assert.Equal("Contexte 42 %", bar.ContextText);
        }
        finally
        {
            Localizer.Instance.SetLanguage(LanguageChoice.English);
        }

        bar.Current = null;
        changes.Clear();
        controls.ContextPercent = 50;
        Assert.Empty(changes);
        Assert.False(bar.IsVisible);
    }
}
