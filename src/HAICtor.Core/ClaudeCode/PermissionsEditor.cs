using System.Text.Json;
using HAICtor.Core.Localization;
using HAICtor.Core.Relay;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.ClaudeCode;

/// <summary>Listes de permissions d'un fichier de réglages, en texte modifiable (une règle par ligne).</summary>
public sealed class PermissionFileEditor : ObservableObject
{
    private readonly string[] _texts;
    private readonly string[] _initial;

    public PermissionFileEditor(string title, string path)
    {
        Title = title;
        Path = path;
        var lists = PermissionLists.Read(path);
        _initial = Enumerable.Range(0, PermissionLists.Keys.Count).Select(index => string.Join("\n", lists[index])).ToArray();
        _texts = (string[])_initial.Clone();
    }

    public string Title { get; }

    public string Path { get; }

    public string Allow { get => _texts[0]; set => Set(0, value); }

    public string Ask { get => _texts[1]; set => Set(1, value); }

    public string Deny { get => _texts[2]; set => Set(2, value); }

    public string Directories { get => _texts[3]; set => Set(3, value); }

    public bool IsChanged => !_texts.SequenceEqual(_initial);

    /// <summary>Listes saisies : lignes sans espaces autour, sans ligne vide ni doublon.</summary>
    public PermissionLists Lists
    {
        get
        {
            var lists = _texts.Select(text => (IReadOnlyList<string>)text.Split('\n').Select(line => line.Trim())
                .Where(line => line.Length > 0).Distinct(StringComparer.Ordinal).ToList()).ToArray();
            return new PermissionLists(lists[0], lists[1], lists[2], lists[3]);
        }
    }

    private void Set(int index, string value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        value = value.Replace("\r\n", "\n");
        if (_texts[index] == value)
            return;
        _texts[index] = value;
        OnPropertyChanged(name);
    }

    /// <summary>Ajoute la règle à la fin de la liste <paramref name="index"/>.</summary>
    internal void Append(int index, string rule) =>
        Set(index, _texts[index].Length == 0 ? rule : _texts[index].TrimEnd('\n') + "\n" + rule, PropertyNameOf(index));

    private static string PropertyNameOf(int index) => index switch
    {
        0 => nameof(Allow),
        1 => nameof(Ask),
        2 => nameof(Deny),
        _ => nameof(Directories),
    };

    /// <summary>Écrit le fichier s'il a été modifié.</summary>
    internal void Save()
    {
        if (IsChanged)
            Lists.Write(Path);
    }
}

/// <summary>
/// Permissions de Claude Code pour un projet : fichiers de réglages de l'utilisateur, du projet (partagé) et local au
/// poste, modifiés ensemble. Une règle proposée par une demande d'autorisation s'ajoute aux règles autorisées du
/// fichier local.
/// </summary>
public sealed class PermissionsEditor
{
    private const int AllowList = 0;
    private const int DenyList = 2;

    public PermissionsEditor(string configDirectory, string? projectDirectory)
    {
        var text = Localizer.Instance;
        string[] titles = [text["User settings"], text["Project settings (shared)"], text["Local settings (this computer)"]];
        Files = ClaudeSettings.Files(configDirectory, projectDirectory)
            .Select((path, index) => new PermissionFileEditor(titles[index], path)).ToList();
        SelectedIndex = Files.Count - 1;
    }

    public IReadOnlyList<PermissionFileEditor> Files { get; }

    /// <summary>Fichier montré à l'ouverture : le local, celui des règles proposées.</summary>
    public int SelectedIndex { get; set; }

    /// <summary>Ajoute la règle aux autorisées du fichier local, sauf si une liste d'un des fichiers la contient déjà.</summary>
    public void Propose(string rule)
    {
        if (!Files.Any(file => Enumerable.Range(AllowList, DenyList + 1).Any(index => file.Lists[index].Contains(rule))))
            Files[^1].Append(AllowList, rule);
    }

    /// <summary>Écrit les fichiers modifiés.</summary>
    /// <exception cref="IOException">Écriture impossible.</exception>
    /// <exception cref="InvalidDataException">Un fichier existant n'est pas du JSON : il n'est pas écrasé.</exception>
    public void Save()
    {
        foreach (var file in Files)
            file.Save();
    }

    /// <summary>Réponse à la demande d'après les règles : refus s'il est refusé quelque part, sinon autorisé, sinon null.</summary>
    public PermissionChoice? DecisionFor(string rule)
    {
        if (Files.Any(file => file.Lists.Deny.Contains(rule)))
            return PermissionChoice.Deny;
        return Files.Any(file => file.Lists.Allow.Contains(rule)) ? PermissionChoice.Allow : null;
    }

    /// <summary>
    /// Ouvre l'éditeur (avec la règle proposée s'il y en a une), écrit les fichiers à la validation. Réponse à donner
    /// à la demande d'après la règle, null si l'utilisateur annule, si rien ne la tranche ou si l'écriture échoue.
    /// </summary>
    public static PermissionChoice? Edit(IDialogs dialogs, string configDirectory, string? projectDirectory, string? rule)
    {
        var editor = new PermissionsEditor(configDirectory, projectDirectory);
        if (rule is not null)
            editor.Propose(rule);
        else if (projectDirectory is not null)
            editor.SelectedIndex = 1;
        var title = Localizer.Instance["Claude Code permissions"];
        if (!dialogs.EditPermissions(title, editor))
            return null;
        try
        {
            editor.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            dialogs.ShowError(title, Localizer.Instance.Format("The permissions could not be saved:\n{0}", exception.Message));
            return null;
        }
        return rule is null ? null : editor.DecisionFor(rule);
    }

    /// <summary>
    /// Première règle proposée par Claude Code dans une demande d'autorisation (suggestions addRules) : outil, et
    /// entre parenthèses son contenu s'il en a un. Null sans suggestion de règle.
    /// </summary>
    public static string? SuggestedRule(string? suggestionsJson)
    {
        if (suggestionsJson is null)
            return null;
        using var document = Json.JsonText.TryParse(suggestionsJson);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Array } suggestions)
            return null;
        foreach (var suggestion in suggestions.EnumerateArray())
            if (suggestion.ValueKind == JsonValueKind.Object && suggestion.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
                foreach (var rule in rules.EnumerateArray())
                    if (rule.ValueKind == JsonValueKind.Object && StringOf(rule, "toolName") is { Length: > 0 } name)
                        return StringOf(rule, "ruleContent") is { Length: > 0 } text
                            ? $"{name}({text})"
                            : name;
        return null;
    }

    private static string? StringOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
