using System.Security.Cryptography;
using System.Text;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Providers.Common;

/// <summary>
/// Source commune des consignes : proposition de découpage, activation, contrôle et désactivation. Tout fichier d'agent
/// changé est d'abord copié : l'original pour la désactivation, une version modifiée à la main dans un dossier horodaté.
/// Une écriture qui échoue annule toute l'opération.
/// </summary>
public sealed class CommonSourceManager
{
    private readonly string _directory;
    private readonly Func<DateTime> _clock;
    private readonly CommonSourceState _state;
    private readonly Lock _lock = new();

    /// <param name="directory">Dossier de l'état, des propositions et des copies, propre au poste.</param>
    public CommonSourceManager(CommonSource source, IReadOnlyList<AgentLink> agents, string directory, Func<DateTime>? clock = null)
    {
        Source = source;
        Agents = agents;
        _directory = directory;
        _clock = clock ?? (() => DateTime.Now);
        _state = JsonFile.Load(StateFile, () => new CommonSourceState());
    }

    /// <summary>Agents de ce poste, dossiers de config déplacés par leur variable d'environnement compris.</summary>
    public static CommonSourceManager Create(AppPaths paths, string claudeDirectory)
    {
        string Home(string variable, string name) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } home
            ? home
            : Path.Combine(paths.UserProfile, name);
        var source = CommonSource.ForProfile(paths.UserProfile);
        return new CommonSourceManager(source,
            [
                new ClaudeLink(source, claudeDirectory),
                new CodexLink(source, Home("CODEX_HOME", ".codex")),
                new VibeLink(source, Home("VIBE_HOME", ".vibe")),
            ],
            paths.CommonSourceDirectory);
    }

    public CommonSource Source { get; }

    public IReadOnlyList<AgentLink> Agents { get; }

    public IEnumerable<AgentLink> PresentAgents => Agents.Where(agent => agent.IsPresent);

    public bool IsEnabled => _state.Enabled;

    private string StateFile => Path.Combine(_directory, "state.json");

    private string OriginalOf(ManagedFile file) => InFolder(Path.Combine(_directory, "originals", file.Agent), file.Path);

    private static string InFolder(string folder, string relative) =>
        Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Proposition en attente de validation, null s'il n'y en a pas.</summary>
    public SplitProposal? Proposal => _state.Proposal is { } folder && Directory.Exists(folder) ? new SplitProposal(folder) : null;

    /// <summary>
    /// Source déjà présente (reçue par la synchronisation) et aucun agent n'en répète une consigne : l'activation peut
    /// poser les renvois sans nouveau découpage.
    /// </summary>
    public bool CanEnableWithoutProposal => Source.Exists
        && !SplitProposal.Overlap(SourceTexts().Values, PresentAgents.SelectMany(agent => Instructions(CurrentTexts(agent))));

    /// <summary>Copie les fichiers de consignes du poste dans un nouveau dossier, où un agent écrira sa proposition.</summary>
    public SplitProposal PrepareProposal()
    {
        lock (_lock)
        {
            var proposal = new SplitProposal(Path.Combine(_directory, "proposals", _clock().ToString("yyyyMMdd_HHmmss")));
            foreach (var (id, texts) in Snapshot())
                foreach (var (relative, text) in texts)
                    WriteText(InFolder(Path.Combine(proposal.CurrentFolder, id), relative), text);
            Directory.CreateDirectory(proposal.ProposedFolder);
            _state.Proposal = proposal.Folder;
            Save();
            return proposal;
        }
    }

    public void DiscardProposal()
    {
        lock (_lock)
        {
            _state.Proposal = null;
            Save();
        }
    }

    /// <summary>Fichiers actuels : la source ("haictor") et chaque agent présent.</summary>
    private IEnumerable<(string Id, Dictionary<string, string> Texts)> Snapshot() =>
        [(SplitProposal.SourceId, SourceTexts()), .. PresentAgents.Select(agent => (agent.Id, CurrentTexts(agent)))];

    private Dictionary<string, string> SourceTexts()
    {
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Source.Exists)
            texts[CommonSource.InstructionsName] = File.ReadAllText(Source.InstructionsFile);
        foreach (var rule in Source.Rules())
            texts[Path.GetRelativePath(Source.Directory, rule).Replace('\\', '/')] = File.ReadAllText(rule);
        return texts;
    }

    private static Dictionary<string, string> CurrentTexts(AgentLink agent) => agent.Files()
        .Where(relative => File.Exists(agent.PathOf(relative)))
        .ToDictionary(relative => relative, relative => File.ReadAllText(agent.PathOf(relative)), StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Instructions(Dictionary<string, string> texts) =>
        texts.Where(e => AgentLink.HoldsInstructions(e.Key)).Select(e => e.Value);

    /// <summary>Contrôle de la proposition en attente : fichiers attendus, poste inchangé depuis la copie, lignes comparées.</summary>
    public ProposalCheck Check(SplitProposal proposal)
    {
        var problems = new List<string>();
        if (!proposal.IsReady)
            problems.Add(Localizer.Instance.Format("{0} is missing from the proposal.", CommonSource.InstructionsName));
        foreach (var id in proposal.ProposedIds())
        {
            var agent = PresentAgents.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            foreach (var relative in proposal.Proposed(id).Keys)
            {
                var accepted = id.Equals(SplitProposal.SourceId, StringComparison.OrdinalIgnoreCase)
                    ? IsSourceFile(relative)
                    : agent?.Accepts(relative) == true;
                if (!accepted)
                    problems.Add(Localizer.Instance.Format("Unexpected file in the proposal: {0}", id + "/" + relative));
            }
        }
        foreach (var (id, texts) in Snapshot())
        {
            var copied = proposal.Current(id);
            foreach (var relative in texts.Keys.Union(copied.Keys, StringComparer.OrdinalIgnoreCase))
                if (texts.GetValueOrDefault(relative) != copied.GetValueOrDefault(relative))
                    problems.Add(Localizer.Instance.Format("Modified since the proposal was requested, request it again: {0}", id + "/" + relative));
        }
        string[] ids = [SplitProposal.SourceId, .. PresentAgents.Select(agent => agent.Id)];
        var (missing, duplicated) = SplitProposal.Compare(
            ids.SelectMany(id => Instructions(proposal.Current(id))),
            ids.SelectMany(id => Instructions(proposal.Proposed(id))));
        return new ProposalCheck(problems, missing, duplicated);
    }

    private static bool IsSourceFile(string relative) =>
        relative.Equals(CommonSource.InstructionsName, StringComparison.OrdinalIgnoreCase)
        || relative.StartsWith(CommonSource.RulesName + "/", StringComparison.OrdinalIgnoreCase) && AgentLink.HoldsInstructions(relative);

    /// <summary>
    /// Active la source : la proposition validée par l'utilisateur remplace la source et les consignes des agents, ou,
    /// sans proposition, les renvois s'ajoutent aux fichiers actuels (<see cref="CanEnableWithoutProposal"/>).
    /// </summary>
    public void Enable(SplitProposal? proposal)
    {
        if (proposal is null ? !CanEnableWithoutProposal : Check(proposal).Problems.Count > 0)
            throw new CommonSourceException(Localizer.Instance["The common source cannot be activated without a complete proposal."]);
        lock (_lock)
        {
            Change(change =>
            {
                if (proposal is not null)
                    ReplaceSource(change, proposal.Proposed(SplitProposal.SourceId));
                Source.WriteScript();
                foreach (var agent in PresentAgents)
                {
                    var before = CurrentTexts(agent);
                    var after = new Dictionary<string, string>(before, StringComparer.OrdinalIgnoreCase);
                    if (proposal is not null)
                    {
                        // Consignes : la proposition est complète. Hooks : gardés s'ils n'y sont pas.
                        foreach (var relative in before.Keys.Where(AgentLink.HoldsInstructions))
                            after.Remove(relative);
                        foreach (var (relative, text) in proposal.Proposed(agent.Id))
                            after[relative] = text;
                    }
                    Apply(change, agent, before.Keys, after);
                }
                _state.Enabled = true;
                _state.Proposal = null;
            });
        }
    }

    /// <summary>Remet le renvoi d'un agent (absent, incomplet ou modifié) ; les fichiers actuels sont copiés. Rend le dossier des copies.</summary>
    public string? Repair(AgentLink agent)
    {
        lock (_lock)
        {
            return Change(change =>
            {
                Source.WriteScript();
                var before = CurrentTexts(agent);
                Apply(change, agent, before.Keys, new Dictionary<string, string>(before, StringComparer.OrdinalIgnoreCase));
            });
        }
    }

    /// <summary>
    /// Rétablit à l'identique les fichiers d'origine des agents. La source reste sur le poste. Rend le dossier où sont
    /// copiés les fichiers modifiés depuis l'activation, null s'il n'y en a pas.
    /// </summary>
    public string? Disable()
    {
        lock (_lock)
        {
            return Change(change =>
            {
                foreach (var file in _state.Files)
                {
                    if (Agents.FirstOrDefault(agent => agent.Id == file.Agent) is not { } agent)
                        continue;
                    var path = agent.PathOf(file.Path);
                    var current = ReadBytes(path);
                    if (current is not null && Hash(current) != file.WrittenHash)
                        change.Keep(file.Agent, file.Path, current);
                    change.Write(path, file.HadOriginal ? File.ReadAllBytes(OriginalOf(file)) : null);
                }
                _state.Files = [];
                _state.Enabled = false;
            });
        }
    }

    /// <summary>
    /// Source changée (règle ajoutée ou retirée, version de HAICtor) : script et fichier de renvoi des règles de Claude
    /// Code remis à jour. Un fichier de renvoi modifié ou supprimé à la main est laissé tel quel, son état le signale.
    /// </summary>
    public void Refresh()
    {
        try
        {
            lock (_lock)
            {
                if (!_state.Enabled)
                    return;
                Source.WriteScript();
                foreach (var claude in PresentAgents.OfType<ClaudeLink>())
                {
                    var current = claude.CurrentIndex();
                    var written = _state.Files.Find(f => IsFile(f, claude, ClaudeLink.IndexFile))?.WrittenHash;
                    if (claude.CanRefreshIndex(current) && !(current is null && written is not null) && current != claude.Index())
                        Change(change => Write(change, claude, ClaudeLink.IndexFile, claude.Index()));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Renvoi vers les règles communes non mis à jour", exception);
        }
    }

    private void ReplaceSource(ChangeLog change, Dictionary<string, string> proposed)
    {
        foreach (var (relative, text) in SourceTexts())
        {
            if (proposed.GetValueOrDefault(relative) == text)
                continue;
            var path = InFolder(Source.Directory, relative);
            change.Keep(SplitProposal.SourceId, relative, File.ReadAllBytes(path));
            change.Write(path, null);
        }
        foreach (var (relative, text) in proposed)
            change.Write(InFolder(Source.Directory, relative), Encoding.UTF8.GetBytes(text));
    }

    private void Apply(ChangeLog change, AgentLink agent, IEnumerable<string> before, Dictionary<string, string> after)
    {
        agent.Link(after);
        foreach (var relative in before.Union(after.Keys, StringComparer.OrdinalIgnoreCase).ToList())
            Write(change, agent, relative, after.GetValueOrDefault(relative));
    }

    /// <summary>Écrit ou retire (texte null) un fichier d'un agent, original gardé la première fois, version modifiée à la main copiée.</summary>
    private void Write(ChangeLog change, AgentLink agent, string relative, string? text)
    {
        var path = agent.PathOf(relative);
        var current = ReadBytes(path);
        if (current is not null && text is not null && File.ReadAllText(path) == text || current is null && text is null)
            return;
        var known = _state.Files.Find(f => IsFile(f, agent, relative));
        if (known is null)
        {
            if (current is not null)
                WriteBytes(OriginalOf(new ManagedFile(agent.Id, relative, true, null)), current);
        }
        else
        {
            if (current is not null && Hash(current) != known.WrittenHash)
                change.Keep(agent.Id, relative, current);
            _state.Files.Remove(known);
        }
        var bytes = text is null ? null : WithMark(text, current);
        change.Write(path, bytes);
        _state.Files.Add(new ManagedFile(agent.Id, known?.Path ?? relative, known?.HadOriginal ?? current is not null,
            bytes is null ? null : Hash(bytes)));
    }

    private static bool IsFile(ManagedFile file, AgentLink agent, string relative) =>
        file.Agent == agent.Id && file.Path.Equals(relative, StringComparison.OrdinalIgnoreCase);

    /// <summary>UTF-8, avec la marque d'ordre des octets si le fichier remplacé en avait une.</summary>
    private static byte[] WithMark(string text, byte[]? replaced)
    {
        var mark = Encoding.UTF8.Preamble;
        var bytes = Encoding.UTF8.GetBytes(text);
        return replaced is not null && replaced.AsSpan().StartsWith(mark) ? [.. mark, .. bytes] : bytes;
    }

    /// <summary>
    /// Exécute une opération puis enregistre l'état. En cas d'échec, fichiers et état reviennent à ce qu'ils étaient.
    /// Rend le dossier des copies faites, null s'il n'y en a pas.
    /// </summary>
    private string? Change(Action<ChangeLog> operation)
    {
        var (enabled, pending, files) = (_state.Enabled, _state.Proposal, _state.Files.ToList());
        var change = new ChangeLog(Path.Combine(_directory, "backups", _clock().ToString("yyyyMMdd_HHmmss")));
        try
        {
            operation(change);
            Save();
            return change.KeptFolder;
        }
        catch
        {
            (_state.Enabled, _state.Proposal, _state.Files) = (enabled, pending, files);
            change.Undo();
            throw;
        }
    }

    private void Save() => JsonFile.Save(StateFile, _state);

    private static byte[]? ReadBytes(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    private static void WriteText(string path, string text) => WriteBytes(path, Encoding.UTF8.GetBytes(text));

    private static void WriteBytes(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    /// <summary>Écritures d'une opération, annulables, et copies des versions modifiées à la main.</summary>
    private sealed class ChangeLog(string backupFolder)
    {
        private readonly Stack<(string Path, byte[]? Before)> _writes = new();

        public string? KeptFolder { get; private set; }

        public void Keep(string id, string relative, byte[] content)
        {
            WriteBytes(InFolder(Path.Combine(backupFolder, id), relative), content);
            KeptFolder = backupFolder;
        }

        /// <summary>Écrit le fichier, ou le retire si <paramref name="content"/> est null.</summary>
        public void Write(string path, byte[]? content)
        {
            _writes.Push((path, ReadBytes(path)));
            Set(path, content);
        }

        public void Undo()
        {
            while (_writes.TryPop(out var write))
            {
                try
                {
                    Set(write.Path, write.Before);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Log.Error($"Retour en arrière impossible : {write.Path}", exception);
                }
            }
        }

        private static void Set(string path, byte[]? content)
        {
            if (content is not null)
                WriteBytes(path, content);
            else if (File.Exists(path))
                File.Delete(path);
        }
    }
}
