using HAICtor.Core.Model;

namespace HAICtor.Core.ViewModels;

/// <summary>
/// Mémoire consommée et remplissage du contexte des sessions actives, affichés après leur état dans l'arbre
/// (<paramref name="nodesOf"/> : noeuds d'une session) et sur leur carte du tableau de bord.
/// </summary>
internal sealed class SessionResources(Func<Session, IEnumerable<SessionNode>> nodesOf, DashboardViewModel dashboard)
{
    private readonly Dictionary<Guid, long> _memory = [];
    private readonly Dictionary<Guid, double> _context = [];

    public long? MemoryOf(Session session) => _memory.TryGetValue(session.Id, out var bytes) ? bytes : null;

    public double? ContextOf(Session session) => _context.TryGetValue(session.Id, out var percent) ? percent : null;

    public void UpdateMemory(Session session, long bytes)
    {
        _memory[session.Id] = bytes;
        foreach (var node in nodesOf(session))
            node.MemoryBytes = bytes;
        dashboard.UpdateResources(session.Id, bytes, ContextOf(session));
    }

    public void UpdateContext(Session session, double? percent)
    {
        if (percent is { } value)
            _context[session.Id] = value;
        else
            _context.Remove(session.Id);
        foreach (var node in nodesOf(session))
            node.ContextPercent = percent;
        dashboard.UpdateResources(session.Id, MemoryOf(session), percent);
    }

    /// <summary>Session terminée : ni mémoire ni contexte.</summary>
    public void Forget(Session session)
    {
        _memory.Remove(session.Id);
        _context.Remove(session.Id);
    }

    /// <summary>Mémoire et contexte connus de la session, recopiés sur son noeud.</summary>
    public void Show(SessionNode node)
    {
        node.MemoryBytes = MemoryOf(node.Session);
        node.ContextPercent = ContextOf(node.Session);
    }
}
