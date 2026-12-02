using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using HAICtor.Core.Compaction;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;
using HAICtor.Terminal.Processes;
using CommandLine = HAICtor.Core.Sync.CommandLine;

namespace HAICtor.Sessions;

/// <summary>
/// Claude Code lancé sans fenêtre, demande éventuelle écrite sur l'entrée standard puis fermée, sorties lues en
/// UTF-8. Un script .cmd (installation par npm) passe par l'interpréteur de commandes. Tout l'arbre de processus est placé dans un Job Object : il est
/// tué à la fin du lancement, au dépassement du délai, à l'annulation et à la fermeture ou au plantage de HAICtor.
/// </summary>
internal sealed class BackgroundClaudeRunner(Func<string?>? findClaude = null, Func<JobObject>? createJob = null) : IBackgroundClaude
{
    private readonly Func<string?> _findClaude = findClaude ?? (() => ExternalTools.Shared.Claude);
    private readonly Func<JobObject> _createJob = createJob ?? (() => new JobObject());

    public async Task<BackgroundClaudeResult> RunAsync(BackgroundClaudeRequest request, CancellationToken cancellationToken)
    {
        if (_findClaude() is not { } executable)
            return new BackgroundClaudeResult(-1, "", Localizer.Instance["Claude Code was not found."]);

        using var job = _createJob();
        using var process = new Process { StartInfo = StartInfo(executable, request) };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return new BackgroundClaudeResult(-1, "", exception.Message);
        }
        try
        {
            job.AddProcess(process);
        }
        catch (Win32Exception exception)
        {
            process.Kill(entireProcessTree: true);
            return new BackgroundClaudeResult(-1, "", exception.Message);
        }
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await WriteInputAsync(process, request.Input);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            job.Terminate();
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(output, error);
            cancellationToken.ThrowIfCancellationRequested();
            return new BackgroundClaudeResult(-1, await output, await error, TimedOut: true);
        }
        return new BackgroundClaudeResult(process.ExitCode, await output, await error);
    }

    private static ProcessStartInfo StartInfo(string executable, BackgroundClaudeRequest request)
    {
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = request.WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        if (CommandLine.IsScript(executable))
        {
            info.FileName = CommandLine.Shell;
            info.Arguments = CommandLine.ScriptArguments(executable, request.Arguments);
        }
        else
        {
            info.FileName = executable;
            foreach (var argument in request.Arguments)
                info.ArgumentList.Add(argument);
        }
        info.Environment["PATH"] = ExecutableLocator.RegistryPath();
        foreach (var (name, value) in request.Environment)
            info.Environment[name] = value;
        return info;
    }

    /// <summary>Écrit la demande sur l'entrée standard puis la ferme ; un processus déjà sorti ne la lit plus.</summary>
    private static async Task WriteInputAsync(Process process, string? input)
    {
        try
        {
            if (input is not null)
                await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException exception)
        {
            Log.Warning("Claude Code en arrière-plan : entrée standard non écrite", exception);
        }
    }
}
