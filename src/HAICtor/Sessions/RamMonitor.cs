using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Mémoire vive affichée à droite de la barre d'état (toutes les 3 s) : total de HAICtor et de tous les processus de
/// Claude Code et de Claude, et part de la session affichée.
/// </summary>
internal sealed class RamMonitor : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    private readonly SessionManager _sessions;
    private readonly UsageBarViewModel _bar;
    private readonly DispatcherTimer _timer;

    /// <summary>Relevés des 10 dernières minutes, gardés depuis le lancement de HAICtor pour le graphique du détail.</summary>
    public RamHistory History { get; } = new();

    public RamMonitor(SessionManager sessions, UsageBarViewModel bar, Dispatcher dispatcher)
    {
        _sessions = sessions;
        _bar = bar;
        _timer = new DispatcherTimer(Interval, DispatcherPriority.Background, (_, _) => Refresh(), dispatcher);
    }

    public void Start()
    {
        _timer.Start();
        Refresh();
    }

    public void Dispose() => _timer.Stop();

    private void Refresh()
    {
        var report = Snapshot();
        _bar.UpdateMemory(report.TotalBytes, report.ShownBytes);
        History.Add(report);
    }

    /// <summary>
    /// Relevé détaillé : sessions de HAICtor (terminaux compris), HAICtor lui-même avec ses sous-processus, puis chaque
    /// processus claude qui n'en fait pas partie (application Claude, sessions lancées ailleurs).
    /// </summary>
    public RamReport Snapshot()
    {
        var shown = _sessions.ShownSession;
        List<RamRow> rows = [];
        long? shownBytes = null;
        HashSet<int> excluded = [];
        foreach (var active in _sessions.Active.ToList())
        {
            var bytes = active.MemoryBytes;
            if (active == shown)
                shownBytes = bytes;
            var ids = active.Connection.Job.GetProcessIds();
            excluded.UnionWith(ids);
            rows.Add(new RamRow(RamKind.Session, active.Session.Name, ids.Count, bytes, active == shown));
        }

        using var self = Process.GetCurrentProcess();
        excluded.Add(self.Id);
        var haictor = Read(self);
        var haictorCount = 1;
        foreach (var id in Descendants(self.Id))
        {
            if (!excluded.Add(id))
                continue;
            if (ReadById(id) is { } bytes)
            {
                haictor += bytes;
                haictorCount++;
            }
        }
        rows.Add(new RamRow(RamKind.Haictor, "HAICtor", haictorCount, haictor, false));

        foreach (var process in Process.GetProcessesByName("claude"))
        {
            using (process)
            {
                if (excluded.Add(process.Id))
                    rows.Add(new RamRow(RamKind.Claude, $"{Description(process)} ({process.Id})", 1, Read(process), false));
            }
        }
        var (pcTotal, pcUsed) = PhysicalMemory();
        return new RamReport(DateTime.Now, rows.OrderByDescending(row => row.Bytes).ToList(), shownBytes, pcTotal, pcUsed);
    }

    /// <summary>Mémoire physique du PC : totale et utilisée (octets), 0 si Windows ne répond pas.</summary>
    private static (long Total, long Used) PhysicalMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status)
            ? ((long)status.TotalPhys, (long)(status.TotalPhys - status.AvailPhys))
            : (0, 0);
    }

    private static long? ReadById(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return Read(process);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Sous-processus déjà terminé.
            return null;
        }
    }

    /// <summary>Nom affiché par le Gestionnaire des tâches ("Claude", "Claude Code"), "claude" à défaut.</summary>
    private static string Description(Process process)
    {
        try
        {
            return process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } text ? text : "claude";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return "claude";
        }
    }

    /// <summary>Identifiants de tous les descendants d'un processus (instantané des processus Windows).</summary>
    private static List<int> Descendants(int root)
    {
        Dictionary<int, List<int>> children = [];
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == InvalidHandle)
            return [];
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (var ok = Process32First(snapshot, ref entry); ok; ok = Process32Next(snapshot, ref entry))
            {
                if (!children.TryGetValue((int)entry.ParentProcessId, out var list))
                    children[(int)entry.ParentProcessId] = list = [];
                list.Add((int)entry.ProcessId);
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        List<int> result = [];
        Queue<int> pending = new([root]);
        while (pending.Count > 0)
        {
            if (!children.TryGetValue(pending.Dequeue(), out var list))
                continue;
            foreach (var id in list.Where(id => id != root && !result.Contains(id)))
            {
                result.Add(id);
                pending.Enqueue(id);
            }
        }
        return result;
    }

    private const uint Th32csSnapProcess = 2;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    private static long Read(Process process)
    {
        try
        {
            return process.WorkingSet64;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }
}

/// <summary>Famille d'une ligne du relevé de mémoire.</summary>
public enum RamKind { Haictor, Session, Claude }

/// <summary>Une ligne du relevé : sa famille, son nom, le nombre de processus et la mémoire (octets).</summary>
public sealed record RamRow(RamKind Kind, string Name, int Processes, long Bytes, bool IsShown);

/// <summary>
/// Relevé de mémoire : heure, lignes triées de la plus gourmande à la moins gourmande, part de la session affichée,
/// mémoire physique du PC (totale et utilisée, 0 si inconnue).
/// </summary>
public sealed record RamReport(DateTime Time, IReadOnlyList<RamRow> Rows, long? ShownBytes, long PcTotalBytes, long PcUsedBytes)
{
    /// <summary>HAICtor et tous les processus de Claude Code et de Claude.</summary>
    public long TotalBytes => Rows.Sum(row => row.Bytes);

    /// <summary>HAICtor et ses sessions, vus comme un tout.</summary>
    public IEnumerable<RamRow> HaictorRows => Rows.Where(row => row.Kind != RamKind.Claude);

    /// <summary>Processus claude lancés hors de HAICtor.</summary>
    public IEnumerable<RamRow> ClaudeRows => Rows.Where(row => row.Kind == RamKind.Claude);

    public long HaictorGroupBytes => HaictorRows.Sum(row => row.Bytes);

    public long ClaudeBytes => ClaudeRows.Sum(row => row.Bytes);

    /// <summary>Reste de la mémoire utilisée du PC (jamais négatif : working sets et mémoire utilisée ne se mesurent pas pareil).</summary>
    public long OthersBytes => Math.Max(0, PcUsedBytes - TotalBytes);

    public long PcFreeBytes => Math.Max(0, PcTotalBytes - PcUsedBytes);
}

/// <summary>Derniers relevés de mémoire, du plus ancien au plus récent, 10 minutes au plus.</summary>
public sealed class RamHistory
{
    /// <summary>Durée gardée et montrée par le graphique.</summary>
    public static readonly TimeSpan Span = TimeSpan.FromMinutes(10);

    private readonly List<RamReport> _reports = [];

    public IReadOnlyList<RamReport> Reports => _reports;

    public RamReport? Latest => _reports.Count > 0 ? _reports[^1] : null;

    /// <summary>Nouveau relevé ajouté.</summary>
    public event EventHandler? Added;

    public void Add(RamReport report)
    {
        _reports.Add(report);
        _reports.RemoveAll(old => old.Time < report.Time - Span);
        Added?.Invoke(this, EventArgs.Empty);
    }
}
