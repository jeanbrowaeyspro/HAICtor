using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Providers.Codex;

/// <summary>
/// Sessions Codex créées hors de HAICtor (terminal, application ChatGPT) reprises dans l'arborescence : dans le projet du
/// même dossier, sinon dans "Non classées". À utiliser sur le fil de l'interface.
/// </summary>
public sealed class CodexThreadImport(WorkspaceStore store)
{
    /// <summary>
    /// Ajoute les fils que HAICtor ne connaît pas et donne aux autres le nom qu'ils ont pris dans Codex. L'archivage n'est lu
    /// qu'à l'arrivée d'un fil. Vrai si des sessions ont été ajoutées.
    /// </summary>
    public bool Apply(IReadOnlyList<CodexThread> threads, IReadOnlyList<CodexThread> archived)
    {
        var known = store.Sessions.SelectMany(session => session.CodexThreads().Select(id => (id, session)))
            .GroupBy(pair => pair.id).ToDictionary(group => group.Key, group => group.First().session);
        var ignored = store.IgnoredCodexThreads.ToHashSet();
        var added = false;
        foreach (var (thread, isArchived) in threads.Select(thread => (thread, false)).Concat(archived.Select(thread => (thread, true)))
                     .OrderBy(pair => pair.thread.CreatedAt))
        {
            if (known.TryGetValue(thread.Id, out var session))
            {
                if (session.CodexThreadId == thread.Id)
                    store.ApplyTitle(session, thread.Name);
                continue;
            }
            if (ignored.Contains(thread.Id) || thread.Directory.Length == 0)
                continue;
            var (project, environment) = ClaudeAppSync.PlaceFor(store, thread.Directory, thread.Name, _ => true);
            known[thread.Id] = store.ImportCodexThread(project, environment, thread, isArchived);
            added = true;
        }
        return added;
    }
}
