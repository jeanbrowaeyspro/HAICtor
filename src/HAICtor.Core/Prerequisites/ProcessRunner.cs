using System.Diagnostics;
using System.Text;

namespace HAICtor.Core.Prerequisites;

/// <summary>
/// Programme à lancer : chemin complet, arguments, PATH à lui transmettre, délai maximal.
/// <paramref name="IncludeErrors"/> : la sortie d'erreur est mêlée à la sortie (sinon elle est rendue à part).
/// <paramref name="Variables"/> : variables d'environnement ajoutées à celles de HAICtor.
/// <paramref name="WorkingDirectory"/> : dossier de travail, celui de HAICtor si null.
/// </summary>
public sealed record ProcessRequest(string FileName, string Arguments, TimeSpan Timeout, string? PathVariable = null, bool IncludeErrors = true,
    IReadOnlyDictionary<string, string>? Variables = null, string? WorkingDirectory = null);

/// <summary>
/// Résultat d'un programme : code de sortie (null si délai dépassé ou lancement impossible), sortie, et sortie
/// d'erreur quand elle n'est pas mêlée à la sortie.
/// </summary>
public sealed record ProcessResult(int? ExitCode, string Output, string Errors = "")
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>Message d'un échec : sortie d'erreur, sinon sortie, sinon code de sortie de <paramref name="tool"/> ("timeout" si le délai est dépassé).</summary>
    public string FailureMessage(string tool)
    {
        var message = (Errors.Trim().Length > 0 ? Errors : Output).Trim();
        return message.Length > 0 ? message : $"{tool}: {ExitCode?.ToString() ?? "timeout"}";
    }
}

/// <summary>Lancement de programmes en arrière-plan. Remplacé par un exécuteur factice dans les tests.</summary>
public interface IProcessRunner
{
    /// <summary>Lance le programme sans fenêtre ; chaque ligne de sortie est aussi transmise à <paramref name="onLine"/>.</summary>
    Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? onLine = null, CancellationToken cancellation = default);
}

/// <summary>Exécuteur réel : processus sans fenêtre, sorties redirigées, arrêté (avec ses enfants) au-delà du délai.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? onLine = null, CancellationToken cancellation = default)
    {
        var info = new ProcessStartInfo(request.FileName, request.Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (request.WorkingDirectory is not null)
            info.WorkingDirectory = request.WorkingDirectory;
        if (request.PathVariable is not null)
            info.Environment["PATH"] = request.PathVariable;
        foreach (var (name, value) in request.Variables ?? new Dictionary<string, string>())
            info.Environment[name] = value;

        var output = new StringBuilder();
        void Receive(string? line)
        {
            if (line is null)
                return;
            lock (output)
                output.AppendLine(line);
            onLine?.Invoke(line);
        }

        var errors = new StringBuilder();
        void ReceiveError(string? line)
        {
            if (request.IncludeErrors)
            {
                Receive(line);
                return;
            }
            if (line is not null)
                lock (output)
                    errors.AppendLine(line);
        }

        ProcessResult Result(int? exitCode)
        {
            lock (output)
                return new ProcessResult(exitCode, output.ToString(), errors.ToString());
        }

        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => Receive(e.Data);
        process.ErrorDataReceived += (_, e) => ReceiveError(e.Data);
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new ProcessResult(null, ex.Message);
        }
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(request.Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
            }
            return Result(null);
        }
        // Attend la fin des lectures asynchrones des sorties.
        process.WaitForExit();
        return Result(process.ExitCode);
    }
}
