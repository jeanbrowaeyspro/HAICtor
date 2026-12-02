using HAICtor.Core.Activity;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;

namespace HAICtor.Tests;

/// <summary>Terminal factice : garde ce qui lui est envoyé.</summary>
internal sealed class RecordingConsole : ISessionConsole
{
    public List<(string Text, bool Submit)> Sent { get; } = [];

    public Task SendTextAsync(string text, bool submit)
    {
        Sent.Add((text, submit));
        return Task.CompletedTask;
    }

    /// <summary>Commandes envoyées sans passer pour un message (aussi dans <see cref="Sent"/>).</summary>
    public List<string> Quiet { get; } = [];

    public Task SendQuietCommandAsync(string command)
    {
        Quiet.Add(command);
        return SendTextAsync(command, submit: true);
    }
}

/// <summary>Réponses aux demandes d'autorisation factices : gardées dans l'ordre.</summary>
internal sealed class RecordingResponder : IPermissionResponder
{
    public List<(string Id, PermissionChoice? Choice)> Calls { get; } = [];

    /// <summary>Réponses complètes, dans l'ordre (questions, plan).</summary>
    public List<PermissionAnswer> Answers { get; } = [];

    public void Answer(RelayPermission request, PermissionAnswer answer)
    {
        Calls.Add((request.Id, answer.Choice));
        Answers.Add(answer);
    }

    public void Release(RelayPermission request) => Calls.Add((request.Id, null));

    /// <summary>Pauses demandées (vrai) ou retirées (faux), dans l'ordre.</summary>
    public List<bool> Pauses { get; } = [];

    public void Pause(bool requested) => Pauses.Add(requested);
}
