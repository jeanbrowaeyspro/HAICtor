namespace HAICtor.Core.Updates;

/// <summary>
/// Demande passée à la copie de HAICtor qui mène la mise à jour (ligne de commande <c>--update-restart</c>) : attendre
/// la fin de l'ancien HAICtor, lancer l'installeur, puis relancer HAICtor.
/// </summary>
/// <param name="Installer">Installeur téléchargé.</param>
/// <param name="Version">Version installée, pour l'affichage.</param>
/// <param name="ProcessId">Processus de l'ancien HAICtor, dont la fin est attendue.</param>
/// <param name="Application">HAICtor.exe installé, relancé après l'installation.</param>
public sealed record UpdateRestartRequest(string Installer, string Version, int ProcessId, string Application)
{
    public const string Switch = "--update-restart";

    /// <summary>Arguments de la ligne de commande, dans l'ordre lu par <see cref="TryParse"/>.</summary>
    public IReadOnlyList<string> ToArguments() => [Switch, Installer, Version, ProcessId.ToString(), Application];

    /// <summary>Demande lue dans la ligne de commande, null si ce n'en est pas une.</summary>
    public static UpdateRestartRequest? TryParse(IReadOnlyList<string> args)
    {
        if (args.Count != 5 || args[0] != Switch || !int.TryParse(args[3], out var processId))
            return null;
        return new UpdateRestartRequest(args[1], args[2], processId, args[4]);
    }
}
