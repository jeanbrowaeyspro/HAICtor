using System.Collections.ObjectModel;
using HAICtor.Core.Diff;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers.Common.Plugins;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Providers.Common;

/// <summary>État d'un agent dans les Paramètres ; le bouton de remise en place n'est proposé que si le renvoi n'est pas complet.</summary>
public sealed record AgentLinkRow(AgentLink Agent, LinkState State)
{
    public string Text => $"{Agent.Name} : {Localizer.Instance[State switch
    {
        LinkState.InPlace => "link in place",
        LinkState.Absent => "link absent",
        _ => "link modified by hand",
    }]}";

    public bool CanRepair => State != LinkState.InPlace;
}

/// <summary>
/// Source commune dans les Paramètres : activation par une session qui propose le découpage puis validation, état de
/// chaque agent présent, désactivation. Les méthodes s'appellent depuis le fil de l'interface.
/// </summary>
public sealed class CommonSourceViewModel : ObservableObject, IDisposable
{
    private readonly CommonSourceManager _manager;
    private readonly IDialogs _dialogs;
    private readonly Action<string, string> _openSession;
    private readonly Action _changed;
    private FolderWatcher? _watcher;
    private string _statusText = "";
    private ProposalCheck? _check;

    /// <param name="openSession">Ouvre une session dans un dossier avec un premier message.</param>
    /// <param name="changed">Appelé après une activation, une désactivation ou une remise en place : la synchronisation suit.</param>
    /// <param name="plugins">Plugins et mémoire de la source, null pour ne pas les proposer.</param>
    public CommonSourceViewModel(CommonSourceManager manager, IDialogs dialogs, Action<string, string> openSession, Action changed,
        CommonPluginsViewModel? plugins = null)
    {
        _manager = manager;
        _dialogs = dialogs;
        _openSession = openSession;
        _changed = changed;
        Plugins = plugins;
        Reload();
    }

    /// <summary>Plugins et mémoire partagés, proposés une fois la source active.</summary>
    public CommonPluginsViewModel? Plugins { get; }

    public bool IsEnabled => _manager.IsEnabled;

    /// <summary>Ni active ni en attente d'une proposition.</summary>
    public bool CanEnable => !IsEnabled && !HasProposal;

    public bool HasProposal => _manager.Proposal is not null;

    /// <summary>L'agent a rendu une proposition que rien ne bloque.</summary>
    public bool CanValidate => _check is { Problems.Count: 0 };

    public bool HasRemarks => Remarks.Count > 0;

    public ObservableCollection<AgentLinkRow> Agents { get; } = [];

    /// <summary>Ce qui bloque la proposition, puis les lignes perdues et en double.</summary>
    public ObservableCollection<string> Remarks { get; } = [];

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    /// <summary>Au démarrage de HAICtor : renvois remis à jour, puis règles de la source surveillées.</summary>
    public void Start()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!IsEnabled)
            return;
        _manager.Refresh();
        _watcher = FolderWatcher.TryCreate(_manager.Source.Directory, TimeSpan.FromSeconds(1), null, _manager.Refresh,
            path => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Relit l'état des agents et de la proposition.</summary>
    public void Reload()
    {
        Guard(() =>
        {
            Agents.Clear();
            Remarks.Clear();
            _check = null;
            if (IsEnabled)
                foreach (var agent in _manager.PresentAgents)
                    Agents.Add(new AgentLinkRow(agent, agent.Check()));
            StatusText = "";
            if (!IsEnabled && _manager.Proposal is { } proposal)
                Show(proposal);
        });
        foreach (var name in new[] { nameof(IsEnabled), nameof(CanEnable), nameof(HasProposal), nameof(CanValidate), nameof(HasRemarks) })
            OnPropertyChanged(name);
    }

    private void Show(SplitProposal proposal)
    {
        if (!proposal.IsReady)
        {
            StatusText = Localizer.Instance["The agent is preparing the proposal: answer it in its session, then refresh."];
            return;
        }
        _check = _manager.Check(proposal);
        foreach (var problem in _check.Problems)
            Remarks.Add(problem);
        foreach (var line in _check.MissingLines)
            Remarks.Add(Localizer.Instance.Format("Not found in the proposal: {0}", line));
        foreach (var line in _check.DuplicatedLines)
            Remarks.Add(Localizer.Instance.Format("Written several times: {0}", line));
        StatusText = _check.Problems.Count > 0
            ? Localizer.Instance["The proposal cannot be applied."]
            : Localizer.Instance.Format("Proposal ready. Lines not found: {0}. Repeated lines: {1}. Read the files before you apply it.",
                _check.MissingLines.Count, _check.DuplicatedLines.Count);
    }

    /// <summary>Source déjà reçue d'un autre poste : renvois posés après accord. Sinon, une session propose le découpage.</summary>
    public void Enable()
    {
        if (!CanEnable)
            return;
        Guard(() =>
        {
            if (_manager.CanEnableWithoutProposal)
            {
                if (Confirm("HAICtor.md is already on this computer. Add the links to it in the files of each agent? The current files are kept and restored if you deactivate the common source."))
                    Finish(() => _manager.Enable(null), "Common source activated.");
                return;
            }
            if (!Confirm("A session is going to propose how to split your instructions between a common part and a part for each agent. Nothing changes before you apply its proposal."))
                return;
            var proposal = _manager.PrepareProposal();
            _openSession(proposal.Folder, Localizer.Instance.Format(SplitProposal.Prompt,
                string.Join(", ", _manager.PresentAgents.Select(agent => agent.Id))));
            Reload();
        });
    }

    public void Validate()
    {
        if (_manager.Proposal is not { } proposal)
            return;
        // Relu à l'instant : l'agent ou l'utilisateur a pu changer un fichier depuis l'affichage.
        Reload();
        if (CanValidate && Confirm("Replace the instruction files of the agents with the proposal? The current files are kept and restored if you deactivate the common source. Your other computers must have this version of HAICtor before their next synchronization."))
            Finish(() => _manager.Enable(proposal), "Common source activated.");
    }

    public void Discard()
    {
        if (Confirm("Discard this proposal?"))
            Finish(_manager.DiscardProposal, "");
    }

    /// <summary>Dossier de la proposition, à relire avant de la valider.</summary>
    public string? ProposalFolder => _manager.Proposal?.Folder;

    public void Repair(AgentLinkRow row)
    {
        if (Confirm("Put the link of this agent back in place? Its current files are copied first."))
            Finish(() => _manager.Repair(row.Agent), "Link in place.");
    }

    public async Task DisableAsync()
    {
        if (!Confirm("Deactivate the common source? The original files of each agent are restored as they were. HAICtor.md and the rules stay on this computer, but changes made to them since the activation are not carried over to the agents."))
            return;
        if (Plugins is not null && !await Plugins.WithdrawAsync())
            StatusText = Plugins.StatusText;
        else
            Finish(_manager.Disable, "Common source deactivated, original files restored.");
    }

    private bool Confirm(string message) =>
        _dialogs.Confirm(Localizer.Instance["Common source of the agents"], Localizer.Instance[message]);

    private void Finish(Action operation, string done) => Finish(() =>
    {
        operation();
        return null;
    }, done);

    /// <param name="operation">Rend le dossier des copies faites, null s'il n'y en a pas.</param>
    private void Finish(Func<string?> operation, string done) => Guard(() =>
    {
        var backup = operation();
        Start();
        Reload();
        var text = done.Length > 0 ? Localizer.Instance[done] : "";
        StatusText = backup is null ? text : text + " " + Localizer.Instance.Format("Replaced files were saved in {0}", backup);
        _changed();
    });

    /// <summary>Fichier illisible ou verrouillé : le message s'affiche, l'opération a été annulée.</summary>
    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is CommonSourceException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = Localizer.Instance.Format("The operation failed: {0}", exception.Message);
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        Plugins?.Dispose();
    }
}
