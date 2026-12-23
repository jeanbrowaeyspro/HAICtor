using HAICtor.Core.Requests;

namespace HAICtor.Tests;

/// <summary>Options de pilotage de HAICtor.exe, traduites en demande du canal des sessions.</summary>
public sealed class PilotCommandTests
{
    [Fact]
    public void Version_option_is_detected()
    {
        Assert.True(PilotCommands.IsVersion(["--version"]));
        Assert.True(PilotCommands.IsVersion(["--VERSION"]));
        Assert.False(PilotCommands.IsVersion(["--sessions"]));
        Assert.False(PilotCommands.IsVersion([]));
    }

    [Fact]
    public void Sessions_and_dashboard_options_are_parsed()
    {
        Assert.Equal(new PilotCommand("ListSessions", null, null, null), PilotCommands.Parse(["--sessions"]));
        Assert.Equal(new PilotCommand("ShowDashboard", null, null, null), PilotCommands.Parse(["--tableau-de-bord"]));
        Assert.Equal(new PilotCommand("Synchronize", null, null, null), PilotCommands.Parse(["--sync"]));
    }

    [Fact]
    public void Show_option_takes_an_id_or_a_title()
    {
        var id = Guid.NewGuid();
        Assert.Equal(new PilotCommand("ShowSession", id, null, null),
            PilotCommands.Parse(["--afficher", id.ToString()]));
        Assert.Equal(new PilotCommand("ShowSession", null, "Tests du chariot", null),
            PilotCommands.Parse(["--afficher", "Tests du chariot"]));
    }

    [Fact]
    public void Last_message_option_takes_an_id_or_a_title()
    {
        var id = Guid.NewGuid();
        Assert.Equal(new PilotCommand("LastMessage", id, null, null),
            PilotCommands.Parse(["--dernier-message", id.ToString()]));
        Assert.Equal(new PilotCommand("LastMessage", null, "Tests du chariot", null),
            PilotCommands.Parse(["--dernier-message", "Tests du chariot"]));
    }

    [Fact]
    public void Prompt_option_takes_a_session_and_a_text()
    {
        var id = Guid.NewGuid();
        Assert.Equal(new PilotCommand("SendPrompt", id, null, "Continue"),
            PilotCommands.Parse(["--prompt", id.ToString(), "Continue"]));
        Assert.Equal(new PilotCommand("SendPrompt", null, "Tests du chariot", "Continue"),
            PilotCommands.Parse(["--prompt", "Tests du chariot", "Continue"]));
    }

    [Fact]
    public void Missing_values_give_an_empty_refused_request()
    {
        Assert.Equal(new PilotCommand("ShowSession", null, "", null), PilotCommands.Parse(["--afficher"]));
        Assert.Equal(new PilotCommand("SendPrompt", null, "session", ""), PilotCommands.Parse(["--prompt", "session"]));
        var request = PilotCommands.RequestOf(PilotCommands.Parse(["--afficher"])!);
        Assert.False(request.ContainsKey("sessionId"));
        Assert.False(request.ContainsKey("title"));
    }

    [Fact]
    public void Ordinary_arguments_are_not_a_pilot_command()
    {
        Assert.Null(PilotCommands.Parse([]));
        Assert.Null(PilotCommands.Parse(["--dossier", @"C:\Projet"]));
    }

    [Fact]
    public void Request_carries_the_action_the_origin_and_the_session()
    {
        var id = Guid.NewGuid();
        var request = PilotCommands.RequestOf(new PilotCommand("SendPrompt", id, null, "Continue"));
        Assert.Equal("SendPrompt", request["action"]);
        Assert.Equal(PilotCommands.Origin, request["origin"]);
        Assert.Equal(id.ToString(), request["sessionId"]);
        Assert.Equal("Continue", request["prompt"]);
        Assert.False(request.ContainsKey("title"));

        var byTitle = PilotCommands.RequestOf(new PilotCommand("ShowSession", null, "Tests du chariot", null));
        Assert.Equal("Tests du chariot", byTitle["title"]);
        Assert.False(byTitle.ContainsKey("sessionId"));
    }
}
