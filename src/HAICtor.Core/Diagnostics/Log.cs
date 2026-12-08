using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;

namespace HAICtor.Core.Diagnostics;

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// Journal horodaté : un fichier par jour (<c>&lt;préfixe&gt;-AAAAMMJJ.log</c>), fichiers plus anciens que la durée de
/// conservation supprimés. Chaque ligne donne l'heure à la milliseconde, le niveau, le fil, la source (fichier et
/// méthode appelants), le message et l'exception complète. Les lignes sont mises en file et écrites par une tâche de
/// fond : l'appelant (fil de l'IHM compris) n'attend jamais le disque. Le journal en service est <see cref="Current"/>,
/// absent par défaut (tests) : les méthodes statiques n'écrivent alors rien.
/// </summary>
public sealed class Log : IDisposable
{
    public const int DefaultRetentionDays = 14;

    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(2);

    private readonly Channel<(DateTime At, string Text)> _queue =
        Channel.CreateUnbounded<(DateTime, string)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly string _directory;
    private readonly string _prefix;
    private readonly int _retentionDays;
    private readonly Task _writer;
    private DateTime _purgedDay;

    public Log(string directory, string prefix = "haictor", int retentionDays = DefaultRetentionDays)
    {
        _directory = directory;
        _prefix = prefix;
        _retentionDays = retentionDays;
        _writer = Task.Run(WriteLoopAsync);
    }

    /// <summary>Dossier des fichiers du journal.</summary>
    public string Folder => _directory;

    /// <summary>Fichier du journal du jour.</summary>
    public string TodayFile => FileFor(DateTime.Now);

    /// <summary>Journal en service, posé au démarrage de l'application.</summary>
    public static Log? Current { get; set; }

    public static void Info(string message, [CallerFilePath] string file = "", [CallerMemberName] string member = "") =>
        Current?.Write(LogLevel.Info, Source(file, member), message, null);

    public static void Warning(string message, Exception? exception = null,
        [CallerFilePath] string file = "", [CallerMemberName] string member = "") =>
        Current?.Write(LogLevel.Warning, Source(file, member), message, exception);

    public static void Error(string message, Exception? exception = null,
        [CallerFilePath] string file = "", [CallerMemberName] string member = "") =>
        Current?.Write(LogLevel.Error, Source(file, member), message, exception);

    /// <summary>
    /// Mesure d'une phase : <c>using (Log.Time("Démarrage"))</c> écrit le début, puis la fin et la durée en ms à la
    /// libération, y compris quand la phase se termine sur une exception.
    /// </summary>
    public static IDisposable Time(string phase, [CallerFilePath] string file = "", [CallerMemberName] string member = "") =>
        new Phase(phase, Source(file, member));

    /// <summary>Écrit les lignes encore en file (2 s au plus) puis arrête le journal.</summary>
    public void Dispose()
    {
        if (_queue.Writer.TryComplete())
            _writer.Wait(DisposeWait);
    }

    private void Write(LogLevel level, string source, string message, Exception? exception)
    {
        var at = DateTime.Now;
        var text = new StringBuilder()
            .Append(at.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(level.ToString().ToUpperInvariant().PadRight(7))
            .Append(" [").Append(Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture)).Append("] ")
            .Append(source).Append(" : ").Append(message);
        if (exception is not null)
            text.AppendLine().Append(exception);
        _queue.Writer.TryWrite((at, text.AppendLine().ToString()));
    }

    private async Task WriteLoopAsync()
    {
        var batch = new List<(DateTime At, string Text)>();
        while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (_queue.Reader.TryRead(out var line))
                batch.Add(line);
            foreach (var day in batch.GroupBy(line => line.At.Date))
                Append(day.Key, day.Select(line => line.Text));
            batch.Clear();
        }
    }

    /// <summary>Ajoute les lignes au fichier du jour, ouvert le temps de l'écriture (partagé avec une autre instance).</summary>
    private void Append(DateTime day, IEnumerable<string> lines)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            if (day != _purgedDay)
                Purge(day);
            using var stream = new FileStream(FileFor(day), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            foreach (var line in lines)
                writer.Write(line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Journal inaccessible : les lignes sont perdues, l'application continue.
        }
    }

    private string FileFor(DateTime day) => Path.Combine(_directory, $"{_prefix}-{day:yyyyMMdd}.log");

    private void Purge(DateTime day)
    {
        _purgedDay = day;
        var limit = day.AddDays(-_retentionDays);
        foreach (var file in new DirectoryInfo(_directory).EnumerateFiles($"{_prefix}-*.log"))
        {
            if (file.LastWriteTime >= limit)
                continue;
            try
            {
                file.Delete();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Fichier ouvert ailleurs : repris à la prochaine purge.
            }
        }
    }

    private static string Source(string file, string member) => $"{Path.GetFileNameWithoutExtension(file)}.{member}";

    private sealed class Phase : IDisposable
    {
        private readonly string _name;
        private readonly string _source;
        private readonly long _start = Stopwatch.GetTimestamp();

        public Phase(string name, string source)
        {
            _name = name;
            _source = source;
            Current?.Write(LogLevel.Info, source, $"{name} : début", null);
        }

        public void Dispose()
        {
            var elapsed = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
            Current?.Write(LogLevel.Info, _source,
                $"{_name} : fin ({elapsed.ToString("0", CultureInfo.InvariantCulture)} ms)", null);
        }
    }
}
