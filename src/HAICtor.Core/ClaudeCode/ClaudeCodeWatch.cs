using System.Text;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.ClaudeCode;

/// <summary>État d'une famille de fonctions : raisons pour lesquelles elle est dégradée, aucune si elle va bien.</summary>
public sealed record FamilyStatus(FunctionFamily Family, IReadOnlyList<string> Reasons)
{
    public bool IsDegraded => Reasons.Count > 0;
}

/// <summary>
/// Alerte de changement de Claude Code, réservée à qui a coché le réglage : rassemble les écarts de format signalés à
/// <see cref="FormatDrift"/>, le contrôle de santé au démarrage (<see cref="ClaudeCodeHealthCheck"/>) et l'absence de
/// Claude Code, et les range par famille de fonctions de HAICtor. Le bandeau est affiché tant qu'une famille est dégradée,
/// fermable, et rouvert par tout nouvel écart.
/// </summary>
public sealed class ClaudeCodeWatch : ObservableObject, IDisposable
{
    private readonly FormatDrift _drift;
    private readonly ClaudeCodeVersion _version;
    private readonly Func<bool> _enabled;
    private readonly Func<Task<IReadOnlyList<HealthIssue>>> _check;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private IReadOnlyList<HealthIssue> _issues = [];
    private IReadOnlyList<FamilyStatus> _families = [];
    private bool _dismissed;
    private bool _isChecking;
    private bool _checked;

    /// <param name="enabled">Réglage "Prévenir quand Claude Code change", lu à chaque fois.</param>
    /// <param name="check">Contrôle de santé, lancé au démarrage et par le bouton "Relancer le contrôle".</param>
    public ClaudeCodeWatch(FormatDrift drift, ClaudeCodeVersion version, Func<bool> enabled, Func<Task<IReadOnlyList<HealthIssue>>> check)
    {
        _drift = drift;
        _version = version;
        _enabled = enabled;
        _check = check;
        _drift.Reported += OnDriftReported;
        Refresh();
    }

    /// <summary>Une famille par fonction de HAICtor, avec son état.</summary>
    public IReadOnlyList<FamilyStatus> Families => _families;

    /// <summary>Claude Code est introuvable ou ne répond pas à "--version" : toutes les familles sont dégradées.</summary>
    public bool IsMissing => _version.IsMissing;

    public int DegradedCount => _families.Count(family => family.IsDegraded);

    /// <summary>Le contrôle de santé est en cours.</summary>
    public bool IsChecking
    {
        get => _isChecking;
        private set => SetField(ref _isChecking, value);
    }

    /// <summary>Bandeau affiché : réglage coché, au moins une famille dégradée, bandeau pas fermé.</summary>
    public bool IsBannerVisible => _enabled() && !_dismissed && DegradedCount > 0;

    /// <summary>Texte du bandeau : Claude Code absent, ou les familles dégradées.</summary>
    public string BannerText => IsMissing
        ? Localizer.Instance["Claude Code not found or not responding"]
        : Localizer.Instance.Format("Claude Code {0}: some HAICtor functions may no longer work ({1})", _version.Installed ?? "?",
            string.Join(", ", _families.Where(family => family.IsDegraded).Select(family => Localizer.Instance[FunctionFamilies.Label(family.Family)])));

    /// <summary>Recalcule l'état des familles et ce que le bandeau affiche.</summary>
    public void Refresh()
    {
        var missing = IsMissing;
        _families = [.. Enum.GetValues<FunctionFamily>().Select(family => new FamilyStatus(family, Reasons(family, missing)))];
        OnPropertyChanged(nameof(Families));
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(DegradedCount));
        OnPropertyChanged(nameof(BannerText));
        OnPropertyChanged(nameof(IsBannerVisible));
    }

    private List<string> Reasons(FunctionFamily family, bool missing)
    {
        var reasons = new List<string>();
        if (missing)
            reasons.Add(Localizer.Instance["Claude Code not found or not responding"]);
        reasons.AddRange(_issues.Where(issue => issue.Family == family).Select(issue => issue.Text));
        reasons.AddRange(_drift.Entries.Where(entry => entry.Family == family).Select(entry => entry.Text));
        return reasons;
    }

    /// <summary>Ferme le bandeau jusqu'au prochain démarrage, ou jusqu'à un nouvel écart.</summary>
    public void Dismiss()
    {
        _dismissed = true;
        OnPropertyChanged(nameof(IsBannerVisible));
    }

    /// <summary>
    /// Lance le contrôle de santé, sauf si le réglage est décoché. À appeler une fois la version de Claude Code lue
    /// (l'absence de Claude Code s'en déduit), puis par le bouton "Relancer le contrôle".
    /// </summary>
    public async Task RunCheckAsync()
    {
        if (!_enabled())
        {
            _context.Run(Refresh);
            return;
        }
        if (IsChecking)
            return;
        IsChecking = true;
        try
        {
            var issues = await _check().ConfigureAwait(false);
            _context.Run(() =>
            {
                _issues = issues;
                _checked = true;
                Refresh();
            });
        }
        catch (Exception exception)
        {
            Log.Warning("Contrôle de santé de Claude Code en échec", exception);
        }
        finally
        {
            _context.Run(() => IsChecking = false);
        }
    }

    /// <summary>Le réglage vient de changer : le bandeau suit, et le contrôle se lance s'il n'a pas encore eu lieu.</summary>
    public async Task OnSettingChangedAsync()
    {
        _dismissed = false;
        Refresh();
        if (_enabled() && !_checked)
            await RunCheckAsync();
    }

    private void OnDriftReported(object? sender, DriftEntry entry) =>
        _context.Post(() =>
        {
            _dismissed = false;
            Refresh();
        });

    /// <summary>
    /// Rapport à coller dans une session : versions, familles dégradées et textes non reconnus. Jamais de contenu
    /// privé : les écarts n'en portent pas.
    /// </summary>
    public string BuildReport()
    {
        var localizer = Localizer.Instance;
        var report = new StringBuilder();
        report.AppendLine(localizer["Claude Code report for HAICtor"]);
        report.AppendLine(localizer.Format("Installed version: {0}", _version.Installed ?? localizer["not found"]));
        report.AppendLine(localizer.Format("Version validated for HAICtor: {0}", ClaudeCodeFormat.ValidatedVersion));
        var degraded = _families.Where(family => family.IsDegraded).ToList();
        report.AppendLine(localizer[degraded.Count == 0 ? "No degraded function." : "Degraded functions:"]);
        foreach (var family in degraded)
        {
            report.AppendLine($"- {localizer[FunctionFamilies.Label(family.Family)]}");
            foreach (var reason in family.Reasons)
                report.AppendLine($"  {reason}");
        }
        return report.ToString();
    }

    public void Dispose() => _drift.Reported -= OnDriftReported;
}
