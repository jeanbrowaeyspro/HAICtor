using System.Collections.ObjectModel;
using System.Text;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Prerequisites;

public enum PrerequisiteState
{
    Checking,
    Missing,

    /// <summary>Programme introuvable alors que d'autres de l'outil sont là : à réinstaller.</summary>
    Incomplete,

    /// <summary>Présent, dernière version inconnue.</summary>
    Installed,
    UpToDate,
    UpdateAvailable,
    Installing,
}

/// <summary>Ligne de l'écran des prérequis : état, version installée, dernière version, case à cocher.</summary>
public sealed class PrerequisiteItem(PrerequisiteDefinition definition) : ObservableObject
{
    private PrerequisiteState _state = PrerequisiteState.Checking;
    private string? _installedVersion;
    private string? _latestVersion;
    private bool _checkingLatest;
    private UpdateMethod _updateMethod;
    private bool _isSelected;

    public PrerequisiteDefinition Definition { get; } = definition;

    public string Name => Definition.Name;

    public string Role => Definition.Role(Localizer.Instance.IsFrench);

    public PrerequisiteState State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(CanSelect));
                OnPropertyChanged(nameof(InstalledVersionText));
            }
        }
    }

    public string StateText => Localizer.Instance[State switch
    {
        PrerequisiteState.Missing => "Missing",
        PrerequisiteState.Incomplete => "Incomplete installation",
        PrerequisiteState.Installed => "Installed",
        PrerequisiteState.UpToDate => "Up to date",
        PrerequisiteState.UpdateAvailable when UpdateMethod == UpdateMethod.None => "Update outside HAICtor",
        PrerequisiteState.UpdateAvailable => "Update available",
        PrerequisiteState.Installing => "Installing...",
        _ => "Checking...",
    }];

    public string? InstalledVersion
    {
        get => _installedVersion;
        set
        {
            if (SetField(ref _installedVersion, value))
                OnPropertyChanged(nameof(InstalledVersionText));
        }
    }

    /// <summary>Programme trouvé à la détection (sert à la commande de mise à jour s'il n'est pas dans le PATH).</summary>
    public string? Executable { get; set; }

    public string InstalledVersionText => State switch
    {
        PrerequisiteState.Checking => "...",
        PrerequisiteState.Missing => "-",
        _ => InstalledVersion ?? Localizer.Instance["unknown"],
    };

    public string? LatestVersion
    {
        get => _latestVersion;
        set
        {
            if (SetField(ref _latestVersion, value))
                OnPropertyChanged(nameof(LatestVersionText));
        }
    }

    public bool CheckingLatest
    {
        get => _checkingLatest;
        set
        {
            if (SetField(ref _checkingLatest, value))
                OnPropertyChanged(nameof(LatestVersionText));
        }
    }

    public string LatestVersionText => CheckingLatest ? "..." : LatestVersion ?? Localizer.Instance["unknown"];

    public UpdateMethod UpdateMethod
    {
        get => _updateMethod;
        set
        {
            if (SetField(ref _updateMethod, value))
            {
                OnPropertyChanged(nameof(CanSelect));
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    /// <summary>Case active : absent ou incomplet (installation), ou mise à jour possible par winget ou par la commande de l'outil.</summary>
    public bool CanSelect => State is PrerequisiteState.Missing or PrerequisiteState.Incomplete
                             || (State == PrerequisiteState.UpdateAvailable && UpdateMethod != UpdateMethod.None);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }
}

/// <summary>
/// Écran des prérequis : détection de chaque outil et de sa dernière version en arrière-plan, puis
/// installation (winget install) ou mise à jour (winget upgrade, ou commande de l'outil) des éléments
/// cochés, un à la fois, avec la sortie affichée, et nouvelle détection à la fin.
/// </summary>
public sealed class PrerequisitesViewModel : ObservableObject
{
    private const int MaxOutputLength = 200_000;

    private readonly IProcessRunner _runner;
    private readonly ExecutableLocator _locator;
    private readonly PrerequisiteDetector _detector;
    private readonly Func<SessionProvider, Task<UpdateClearance>>? _freeAgent;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly StringBuilder _output = new();
    private bool _isBusy;
    private bool _isInstalling;
    private string _progressText = "";
    private int _installDone;
    private int _installTotal;
    private double? _currentFraction;

    /// <param name="freeAgent">Libère un agent (sessions arrêtées) avant son installation ou sa mise à jour, ou la refuse.</param>
    public PrerequisitesViewModel(
        IReadOnlyList<PrerequisiteDefinition> definitions,
        IProcessRunner runner,
        ExecutableLocator locator,
        Func<string, CancellationToken, Task<string?>>? fetchText = null,
        Func<SessionProvider, Task<UpdateClearance>>? freeAgent = null)
    {
        _freeAgent = freeAgent;
        _runner = runner;
        _locator = locator;
        _detector = new PrerequisiteDetector(runner, locator, fetchText);
        Items = new ObservableCollection<PrerequisiteItem>(definitions.Select(d => new PrerequisiteItem(d)));
    }

    /// <summary>Modèle de l'application : liste livrée (Ressources\prerequisites.json), vrais processus, PATH du registre.</summary>
    public static PrerequisitesViewModel CreateDefault(Func<SessionProvider, Task<UpdateClearance>>? freeAgent = null) =>
        new(PrerequisiteCatalog.Load(PrerequisiteCatalog.DefaultPath), ExternalTools.Shared.Runner, ExternalTools.Shared.Locator,
            freeAgent: freeAgent);

    public ObservableCollection<PrerequisiteItem> Items { get; }

    public bool IsEmpty => Items.Count == 0;

    public bool HasMissing => Items.Any(i => i.State == PrerequisiteState.Missing && IsNeeded(i));

    /// <summary>Prérequis non facultatif ; un agent ne l'est plus dès qu'un autre est installé.</summary>
    private bool IsNeeded(PrerequisiteItem item) => !item.Definition.Optional
        && !(item.Definition.Agent && Items.Any(other => other != item && other.Definition.Agent && IsPresent(other)));

    private static bool IsPresent(PrerequisiteItem item) =>
        item.State is PrerequisiteState.Installed or PrerequisiteState.UpToDate or PrerequisiteState.UpdateAvailable;

    /// <summary>Outils à mettre à jour ou à réparer.</summary>
    public int UpdateCount => Items.Count(i => i.State is PrerequisiteState.UpdateAvailable or PrerequisiteState.Incomplete);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !IsBusy;

    /// <summary>Coché d'office s'il peut l'être, sauf un prérequis facultatif absent.</summary>
    private static void Preselect(PrerequisiteItem item) =>
        item.IsSelected = item.CanSelect && !(item.Definition.Optional && item.State == PrerequisiteState.Missing);

    /// <summary>Installation ou mise à jour en cours (elle continue si la fenêtre est fermée).</summary>
    public bool IsInstalling
    {
        get => _isInstalling;
        private set => SetField(ref _isInstalling, value);
    }

    /// <summary>
    /// Titre de la fenêtre : "Prérequis", suivi pendant une installation du pourcentage global ("Prérequis - 42 %")
    /// ou, sans pourcentage connu, du rang de l'élément en cours ("Prérequis - 2/4").
    /// </summary>
    public string WindowTitle => IsInstalling && _installTotal > 0
        ? $"{Localizer.Instance["Prerequisites"]} - {InstallProgress.TitleSuffix(_installDone, _installTotal, _currentFraction)}"
        : Localizer.Instance["Prerequisites"];

    /// <summary>Bilan de la dernière installation : réussie, ou noms des éléments en échec.</summary>
    public string InstallSummary { get; private set; } = "";

    public bool InstallSucceeded { get; private set; }

    /// <summary>Fin d'une installation (bilan dans <see cref="InstallSummary"/>).</summary>
    public event EventHandler? InstallFinished;

    /// <summary>Étape en cours (ou dernière ligne de progression de winget).</summary>
    public string ProgressText
    {
        get => _progressText;
        private set => SetField(ref _progressText, value);
    }

    /// <summary>Sortie des installations.</summary>
    public string Output => _output.ToString();

    /// <summary>
    /// Détecte tous les prérequis en parallèle, puis (si demandé) leur dernière version.
    /// Coche ceux qui manquent et ceux qui ont une mise à jour installable.
    /// </summary>
    public async Task DetectAsync(bool checkLatest = true)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try
        {
            await DetectAllAsync(checkLatest);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DetectAllAsync(bool checkLatest)
    {
        ProgressText = Localizer.Instance["Checking the prerequisites..."];
        foreach (var item in Items)
        {
            item.State = PrerequisiteState.Checking;
            item.CheckingLatest = checkLatest;
            if (!checkLatest)
                item.LatestVersion = null;
        }
        await Task.WhenAll(Items.Select(i => DetectAsync(i, checkLatest)));
        // Une fois tous les agents connus : celui qui manque n'est pas coché si un autre est installé.
        foreach (var item in Items.Where(i => i.State == PrerequisiteState.Missing && !IsNeeded(i)))
            item.IsSelected = false;
        ProgressText = "";
        OnPropertyChanged(nameof(HasMissing));
        OnPropertyChanged(nameof(UpdateCount));
    }

    private async Task DetectAsync(PrerequisiteItem item, bool checkLatest)
    {
        var local = await _detector.DetectAsync(item.Definition);
        item.InstalledVersion = local.Version;
        item.Executable = local.Executable;
        item.UpdateMethod = UpdateMethod.None;
        item.State = local.Present ? PrerequisiteState.Installed
            : local.Incomplete ? PrerequisiteState.Incomplete
            : PrerequisiteState.Missing;
        Preselect(item);
        if (!checkLatest)
            return;

        var latest = await _detector.CheckLatestAsync(item.Definition, local);
        item.LatestVersion = latest.Latest;
        item.UpdateMethod = latest.Method;
        item.CheckingLatest = false;
        if (local.Present && latest.Latest is not null)
            item.State = latest.UpdateAvailable ? PrerequisiteState.UpdateAvailable : PrerequisiteState.UpToDate;
        Preselect(item);
    }

    /// <summary>Installe ou met à jour les éléments cochés un par un, puis détecte de nouveau.</summary>
    public async Task InstallSelectedAsync()
    {
        var selected = Items.Where(i => i.IsSelected && i.CanSelect).ToList();
        if (IsBusy || selected.Count == 0)
            return;
        IsBusy = true;
        IsInstalling = true;
        var failed = new List<string>();
        _installTotal = selected.Count;
        try
        {
            var winget = WingetCommand.Locate(_locator);
            for (_installDone = 0; _installDone < selected.Count; _installDone++)
            {
                var item = selected[_installDone];
                SetCurrentFraction(null);
                if (Request(item, winget) is { } request)
                {
                    if (!await RunAsync(item, request))
                        failed.Add(item.Name);
                    continue;
                }
                failed.Add(item.Name);
                if (item.UpdateMethod == UpdateMethod.OwnCommand)
                    AppendLine(Localizer.Instance.Format("{0}: the update command was not found.", item.Name));
                else if (!string.IsNullOrWhiteSpace(item.Definition.InstallCommand))
                    AppendLine(Localizer.Instance.Format("{0}: the install command was not found.", item.Name));
                else
                    AppendLine(Localizer.Instance["winget was not found. Install \"App Installer\" from the Microsoft Store, then try again."]);
            }
            await DetectAllAsync(checkLatest: true);
        }
        finally
        {
            ProgressText = "";
            _installTotal = 0;
            IsInstalling = false;
            IsBusy = false;
            OnPropertyChanged(nameof(WindowTitle));
        }
        InstallSucceeded = failed.Count == 0;
        InstallSummary = InstallSucceeded
            ? Localizer.Instance["The prerequisites are installed or updated."]
            : Localizer.Instance.Format("Installation failed: {0}.", string.Join(", ", failed));
        InstallFinished?.Invoke(this, EventArgs.Empty);
    }

    private void SetCurrentFraction(double? fraction)
    {
        _currentFraction = fraction;
        OnPropertyChanged(nameof(WindowTitle));
    }

    /// <summary>Commande d'installation (absent ou incomplet) ou de mise à jour (winget ou commande de l'outil). Null si impossible.</summary>
    internal ProcessRequest? Request(PrerequisiteItem item, string? winget)
    {
        var id = item.Definition.WingetId;
        if (item.State == PrerequisiteState.UpdateAvailable && item.UpdateMethod == UpdateMethod.OwnCommand)
            return CommandRequest(item.Definition.UpdateCommand, item.Executable);
        if (item.State != PrerequisiteState.UpdateAvailable && !string.IsNullOrWhiteSpace(item.Definition.InstallCommand))
            return CommandRequest(item.Definition.InstallCommand, null);
        if (winget is null)
            return null;
        var wingetArguments = item.State == PrerequisiteState.UpdateAvailable
            ? WingetCommand.UpgradeArguments(id)
            : WingetCommand.InstallArguments(id);
        return _locator.Request(winget, wingetArguments, WingetCommand.InstallTimeout);
    }

    /// <summary>Commande propre à l'outil, null si son programme est introuvable.</summary>
    private ProcessRequest? CommandRequest(string? command, string? toolExecutable) =>
        _locator.ResolveCommand(command, toolExecutable) is var (file, arguments)
            ? _locator.Request(file, arguments, WingetCommand.InstallTimeout)
            : null;

    /// <summary>
    /// Lance l'installation ou la mise à jour d'un élément, une fois son programme libéré ; vrai si elle a réussi.
    /// </summary>
    private async Task<bool> RunAsync(PrerequisiteItem item, ProcessRequest request)
    {
        var update = item.State == PrerequisiteState.UpdateAvailable;
        item.State = PrerequisiteState.Installing;
        ProgressText = Localizer.Instance.Format(update ? "Updating {0}..." : "Installing {0}...", item.Name);
        AppendLine(ProgressText);
        using var clearance = item.Definition.UsedBySessionsOf is { } provider && _freeAgent is not null ? await _freeAgent(provider) : null;
        if (clearance?.Refusal is { } refusal)
        {
            AppendLine($"{item.Name}: {refusal}");
            AppendLine("");
            return false;
        }
        var index = _installDone;
        var result = await _runner.RunAsync(request, line => OnOutputLine(line, index));
        AppendLine(result.ExitCode switch
        {
            0 => Localizer.Instance.Format("{0}: finished.", item.Name),
            null => Localizer.Instance.Format("{0}: stopped (time limit exceeded or the program could not start).", item.Name),
            int code => Localizer.Instance.Format("{0}: failed (code 0x{1:X8}).", item.Name, code),
        });
        AppendLine("");
        return result.ExitCode == 0;
    }

    /// <summary>Ligne de sortie de l'élément de rang <paramref name="index"/> (une ligne tardive ne touche pas au suivant).</summary>
    private void OnOutputLine(string raw, int index) => _context.Run(() =>
    {
        switch (ClassifyLine(raw))
        {
            case (LineKind.Progress, var text):
                ProgressText = text;
                if (index == _installDone && InstallProgress.ParseFraction(text) is { } fraction)
                    SetCurrentFraction(fraction);
                break;
            case (LineKind.Text, var text):
                AppendLine(text);
                break;
        }
    });

    public enum LineKind
    {
        Ignored,
        Progress,
        Text,
    }

    /// <summary>
    /// Tri d'une ligne de winget : seul le dernier segment après un retour chariot compte, l'indicateur
    /// d'activité (- \ | /) est ignoré, une barre de progression remplace l'étape en cours.
    /// </summary>
    public static (LineKind Kind, string Text) ClassifyLine(string raw)
    {
        var text = raw.Split('\r').LastOrDefault(s => s.Trim().Length > 0)?.Trim() ?? "";
        if (text.Length == 0 || text.All(c => c is '-' or '\\' or '|' or '/' or ' '))
            return (LineKind.Ignored, "");
        if (text.Contains('█') || text.Contains('▒'))
            return (LineKind.Progress, text);
        return (LineKind.Text, text);
    }

    private void AppendLine(string line)
    {
        _output.AppendLine(line);
        if (_output.Length > MaxOutputLength)
            _output.Remove(0, _output.Length - MaxOutputLength);
        OnPropertyChanged(nameof(Output));
    }
}

