using HAICtor.Core.Localization;
using HAICtor.Core.Sync;
using Microsoft.VisualBasic.FileIO;

namespace HAICtor.Core.Chat.QuickActions;

/// <summary>Emplacement d'une commande : personnelle, projet, ou plugin modifiable.</summary>
public sealed record CommandLocation(CustomCommandOrigin Origin, PluginTarget? Plugin = null)
{
    public static CommandLocation Personal { get; } = new(CustomCommandOrigin.Personal);

    public static CommandLocation Project { get; } = new(CustomCommandOrigin.Project);

    public string Label => Origin switch
    {
        CustomCommandOrigin.Personal => Localizer.Instance["Personal"],
        CustomCommandOrigin.Project => Localizer.Instance["This project"],
        _ => Localizer.Instance.Format("Plugin {0}", Plugin!.Plugin),
    };

    /// <summary>Phrase qui explique l'emplacement sous son choix.</summary>
    public string Help => Origin switch
    {
        CustomCommandOrigin.Personal => Localizer.Instance["On this computer, for every project. Copied by the synchronization if it is on."],
        CustomCommandOrigin.Project => Localizer.Instance["In the folder of this project, for every session opened in this folder."],
        _ => Localizer.Instance.Format(
            "In the GitHub repository of the plugin, published at once: shared with everyone who installs it. Called as /{0}:name.", Plugin!.Plugin),
    };

    /// <summary>Appel d'une commande de ce nom à cet emplacement.</summary>
    public string InvocationOf(string name) => "/" + (Plugin is null ? "" : Plugin.Plugin + ":") + name;

    public override string ToString() => Label;
}

/// <summary>
/// Commandes personnalisées d'une session (dossier de config et de projet) : lecture, enregistrement, déplacement et
/// suppression dans les trois emplacements. Une écriture dans un plugin passe par son dépôt GitHub
/// (<see cref="PluginRepository"/>). Un fichier personnel ou de projet retiré part à la Corbeille.
/// </summary>
/// <param name="plugins">Dépôts des plugins, null sans GitHub CLI (aucun plugin modifiable).</param>
/// <param name="recycle">Envoi d'un fichier à la Corbeille, remplacé dans les tests.</param>
public sealed class CustomCommandManager(string configDirectory, string? projectDirectory, PluginRepository? plugins, Action<string>? recycle = null)
{
    private readonly Action<string> _recycle = recycle ?? (file =>
        FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing));

    /// <summary>Plugins modifiables, connus après <see cref="LoadTargetsAsync"/>.</summary>
    public IReadOnlyList<PluginTarget> Targets { get; private set; } = [];

    /// <summary>Le projet de la session peut recevoir une commande de projet.</summary>
    public bool CanUseProject => CustomCommands.FolderOf(CustomCommandOrigin.Project, configDirectory, projectDirectory) is not null;

    /// <summary>Emplacements possibles : personnel, projet si la session en a un, puis chaque plugin modifiable.</summary>
    public IReadOnlyList<CommandLocation> Locations =>
    [
        CommandLocation.Personal,
        .. CanUseProject ? [CommandLocation.Project] : Array.Empty<CommandLocation>(),
        .. Targets.Select(target => new CommandLocation(CustomCommandOrigin.Plugin, target)),
    ];

    /// <summary>Lit les plugins modifiables (droits gardés pour la session).</summary>
    public async Task LoadTargetsAsync(CancellationToken cancellation = default) =>
        Targets = plugins is null ? [] : await plugins.WritableAsync(configDirectory, projectDirectory, cancellation);

    /// <summary>Commandes des trois emplacements, celles des plugins modifiables marquées comme telles.</summary>
    public IReadOnlyList<CustomCommand> Read() => Mark(CustomCommands.Read(configDirectory, projectDirectory));

    /// <summary>Commandes marquées d'après les plugins modifiables connus.</summary>
    public IReadOnlyList<CustomCommand> Mark(IEnumerable<CustomCommand> commands) =>
        commands.Select(command => command.Origin == CustomCommandOrigin.Plugin ? command with { Writable = TargetOf(command) is not null } : command).ToList();

    /// <summary>Emplacement d'une commande, null pour un plugin en lecture seule.</summary>
    public CommandLocation? LocationOf(CustomCommand command) => command.Origin switch
    {
        CustomCommandOrigin.Personal => CommandLocation.Personal,
        CustomCommandOrigin.Project => CommandLocation.Project,
        _ => TargetOf(command) is { } target ? new CommandLocation(CustomCommandOrigin.Plugin, target) : null,
    };

    private PluginTarget? TargetOf(CustomCommand command) =>
        Targets.FirstOrDefault(target => target.Plugin == command.Plugin && target.Marketplace == command.Marketplace);

    /// <summary>
    /// Enregistre une commande nouvelle ou modifiée à <paramref name="location"/>. Une commande modifiée qui change
    /// d'emplacement est écrite à la destination puis retirée de son origine.
    /// </summary>
    public async Task<CommandResult> SaveAsync(CommandLocation location, string name, string description, string instructions, CustomCommand? editing)
    {
        var same = editing is not null && LocationOf(editing) == location;
        var result = await WriteAsync(location, name, description + "\n" + instructions, same ? editing : null, editing is null || !same ? "Command {0} added" : "Command {0} modified",
            (folder, replaced) => CustomCommands.Write(folder, name, description, instructions, editing?.File, replaced));
        return editing is null || same || !result.Succeeded
            ? Finish(result, null, location, name)
            : Finish(result, await RemoveAsync(editing), location, name, editing);
    }

    /// <summary>Déplace la commande telle quelle (en-tête et instructions) : écrite à la destination, puis retirée de son origine.</summary>
    public async Task<CommandResult> MoveAsync(CustomCommand command, CommandLocation destination)
    {
        string text;
        try
        {
            text = File.ReadAllText(command.File);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failed(ex.Message);
        }
        var result = await WriteAsync(destination, command.Name, text, null, "Command {0} added",
            (folder, _) => CustomCommands.Copy(command.File, folder, command.Name));
        return result.Succeeded ? Finish(result, await RemoveAsync(command), destination, command.Name, command) : result;
    }

    /// <summary>Supprime la commande : Corbeille, ou retrait du dépôt du plugin.</summary>
    public Task<CommandResult> DeleteAsync(CustomCommand command) => RemoveAsync(command);

    /// <summary>
    /// Écrit à <paramref name="location"/> par <paramref name="write"/> (dossier, fichier remplacé de la même commande
    /// dans ce dossier). <paramref name="replacing"/> : commande modifiée sur place.
    /// </summary>
    private async Task<CommandResult> WriteAsync(
        CommandLocation location, string name, string text, CustomCommand? replacing, string messageKey, Func<string, string?, string> write)
    {
        var tr = Localizer.Instance;
        if (location.Plugin is not { } target)
        {
            var folder = replacing is not null ? Path.GetDirectoryName(replacing.File) : CustomCommands.FolderOf(location.Origin, configDirectory, projectDirectory);
            return folder is null ? CommandResult.Failed(tr["This session has no project folder for a project command."]) : Apply(() => write(folder, replacing?.File));
        }
        if (plugins is null)
            return CommandResult.Failed(tr["The plugin repository could not be reached."]);
        if (SecretScanner.ContainsSecret(text))
            return CommandResult.Failed(tr["The command seems to contain a secret (key, token, password): it is not written into the plugin."]);
        string? apply = null;
        var result = await plugins.ChangeAsync(target, commands =>
        {
            var replaced = replacing is null ? null : InClone(replacing, commands);
            if (replacing is not null && !File.Exists(replaced))
                return tr["The command file is no longer in the plugin repository. Refresh the list."];
            var folder = replaced is null ? commands : Path.GetDirectoryName(replaced)!;
            var applied = Apply(() => write(folder, replaced));
            return applied.Succeeded ? null : apply = applied.Message;
        }, tr.Format(messageKey, location.InvocationOf(name)));
        return result.Succeeded || apply is null ? result : CommandResult.Failed(apply);
    }

    private static CommandResult Apply(Func<string> write)
    {
        try
        {
            write();
            return CommandResult.Ok;
        }
        catch (InvalidOperationException)
        {
            return CommandResult.Failed(Localizer.Instance["A command with this name already exists here."]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failed(Localizer.Instance["The command file could not be written."]);
        }
    }

    /// <summary>Retire la commande de son emplacement.</summary>
    private async Task<CommandResult> RemoveAsync(CustomCommand command)
    {
        var tr = Localizer.Instance;
        if (command.Origin != CustomCommandOrigin.Plugin)
        {
            try
            {
                _recycle(command.File);
                return CommandResult.Ok;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                return CommandResult.Failed(ex.Message);
            }
        }
        if (plugins is null || TargetOf(command) is not { } target)
            return CommandResult.Failed(tr["The plugin repository could not be reached."]);
        return await plugins.ChangeAsync(target, commands =>
        {
            var file = InClone(command, commands);
            if (!File.Exists(file))
                return tr["The command file is no longer in the plugin repository. Refresh the list."];
            File.Delete(file);
            return null;
        }, tr.Format("Command {0} deleted", command.Invocation));
    }

    /// <summary>Fichier d'une commande de plugin dans la copie de travail du dépôt.</summary>
    private string InClone(CustomCommand command, string commands) =>
        Path.Combine(commands, Path.GetRelativePath(Path.Combine(TargetOf(command)!.InstallFolder, "commands"), command.File));

    /// <summary>
    /// Message de fin : échec du retrait de l'origine, nouveau nom d'appel, rappel de /reload-plugins quand un plugin
    /// change, avertissement d'une mise à jour du plugin installé en échec.
    /// </summary>
    private static CommandResult Finish(CommandResult written, CommandResult? removed, CommandLocation destination, string name, CustomCommand? origin = null)
    {
        var tr = Localizer.Instance;
        if (!written.Succeeded)
            return written;
        if (removed is { Succeeded: false })
            return CommandResult.Failed(tr.Format("The command was written to {0} but could not be removed from its previous location: {1}",
                destination.Label, removed.Message ?? ""));
        var lines = new List<string>();
        var invocation = destination.InvocationOf(name);
        if (origin is not null && origin.Invocation != invocation)
            lines.Add(tr.Format("The command is now called {0}.", invocation));
        if (destination.Plugin is not null || origin?.Origin == CustomCommandOrigin.Plugin)
            lines.Add(tr["In a session already open, run /reload-plugins to use it."]);
        lines.AddRange(new[] { written.Message, removed?.Message }.OfType<string>());
        return new CommandResult(true, lines.Count > 0 ? string.Join("\n", lines.Distinct()) : null);
    }
}
