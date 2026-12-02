using System.Runtime.CompilerServices;

namespace HAICtor.Core.Diagnostics;

public static class TaskLogging
{
    /// <summary>
    /// Lance une tâche sans l'attendre : son échec est écrit dans le journal dès qu'il se produit, au nom de l'appelant.
    /// Une annulation n'est pas une erreur.
    /// </summary>
    public static void Forget(this Task task, [CallerFilePath] string file = "", [CallerMemberName] string member = "") =>
        task.ContinueWith(done => Log.Error("Tâche de fond en échec", Unwrap(done.Exception!), file, member),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static Exception Unwrap(AggregateException exception) =>
        exception.InnerExceptions.Count == 1 ? exception.InnerExceptions[0] : exception;
}
