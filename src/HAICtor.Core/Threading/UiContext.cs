namespace HAICtor.Core.Threading;

/// <summary>Retour sur le fil de l'interface : le contexte de synchronisation capturé à la création d'un objet (null : pas d'interface, ex. tests).</summary>
public static class UiContext
{
    /// <summary>Exécute l'action sur le contexte, toujours en différé ; aussitôt sur le fil de l'appel s'il n'y a pas de contexte.</summary>
    public static void Post(this SynchronizationContext? context, Action action)
    {
        if (context is null)
            action();
        else
            context.Post(_ => action(), null);
    }

    /// <summary>Comme <see cref="Post"/>, mais aussitôt quand l'appel vient déjà du contexte.</summary>
    public static void Run(this SynchronizationContext? context, Action action)
    {
        if (context is null || SynchronizationContext.Current == context)
            action();
        else
            context.Post(_ => action(), null);
    }

    /// <summary>
    /// Minuterie de l'horloge dont chaque échéance revient au fil qui l'a lancée (celui de l'interface), directement si
    /// elle y est déjà.
    /// </summary>
    public static ITimer CreateUiTimer(this TimeProvider clock, Action action, TimeSpan dueTime, TimeSpan period)
    {
        var context = SynchronizationContext.Current;
        return clock.CreateTimer(_ => context.Run(action), null, dueTime, period);
    }
}
