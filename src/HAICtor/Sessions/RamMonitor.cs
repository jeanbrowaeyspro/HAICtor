using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Mémoire vive affichée à droite de la barre d'état (toutes les 3 s) : total de HAICtor, de ses sessions Claude et
/// Mistral et de tous les processus de Claude, et part de la session affichée.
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

    /// <summary>Programmes suivis hors de HAICtor : nom du processus et famille.</summary>
    private static readonly (string Name, RamKind Kind)[] OutsidePrograms =
        [("claude", RamKind.Claude), ("vibe", RamKind.Vibe), ("vibe-acp", RamKind.Vibe), ("codex", RamKind.Codex)];

    /// <summary>
    /// Relevé détaillé : sessions de HAICtor (terminaux compris), HAICtor lui-même avec ses sous-processus, puis chaque
    /// processus claude, vibe ou codex qui n'en fait pas partie (application Claude, sessions lancées ailleurs), avec ses
    /// sous-processus (Python lancé par vibe.exe, serveurs MCP).
    /// </summary>
    public RamReport Snapshot()
    {
        var shown = _sessions.ShownSession;
        List<RamRow> rows = [];
        long? shownBytes = null;
        HashSet<int> excluded = [];
        foreach (var running in _sessions.Running)
        {
            var bytes = running.MemoryBytes;
            if (running == shown)
                shownBytes = bytes;
            var ids = running.ProcessIds;
            excluded.UnionWith(ids);
            rows.Add(new RamRow(RamKind.Session, running.Session.Name, ids.Count, bytes, running == shown));
        }

        var children = ChildrenMap();
        using var self = Process.GetCurrentProcess();
        excluded.Add(self.Id);
        var (haictor, haictorCount) = AddTree(Read(self), self.Id, children, excluded);
        rows.Add(new RamRow(RamKind.Haictor, "HAICtor", haictorCount, haictor, false));

        foreach (var (name, kind) in OutsidePrograms)
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (!excluded.Add(process.Id))
                        continue;
                    var (bytes, count) = AddTree(Read(process), process.Id, children, excluded);
                    rows.Add(new RamRow(kind, $"{Description(process, name)} ({process.Id})", count, bytes, false));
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

    /// <summary>Nom affiché par le Gestionnaire des tâches ("Claude", "Claude Code"), nom du processus à défaut.</summary>
    private static string Description(Process process, string fallback)
    {
        try
        {
            return process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } text ? text : fallback;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return fallback;
        }
    }

    /// <summary>
    /// Mémoire d'un processus (<paramref name="bytes"/>) et de ses descendants pas encore comptés, qui sont alors
    /// marqués comptés ; rend la mémoire et le nombre de processus.
    /// </summary>
    private static (long Bytes, int Count) AddTree(long bytes, int root, Dictionary<int, List<int>> children, HashSet<int> counted)
    {
        var count = 1;
        foreach (var id in Descendants(root, children))
        {
            if (!counted.Add(id))
                continue;
            if (ReadById(id) is { } more)
            {
                bytes += more;
                count++;
            }
        }
        return (bytes, count);
    }

    /// <summary>Enfants de chaque processus (instantané des processus Windows).</summary>
    private static Dictionary<int, List<int>> ChildrenMap()
    {
        Dictionary<int, List<int>> children = [];
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == InvalidHandle)
            return children;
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
        return children;
    }

    /// <summary>Identifiants de tous les descendants d'un processus.</summary>
    private static List<int> Descendants(int root, Dictionary<int, List<int>> children)
    {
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
public enum RamKind { Haictor, Session, Claude, Vibe, Codex }

/// <summary>Une ligne du relevé : sa famille, son nom, le nombre de processus et la mémoire (octets).</summary>
public sealed record RamRow(RamKind Kind, string Name, int Processes, long Bytes, bool IsShown);

/// <summary>
/// Relevé de mémoire : heure, lignes triées de la plus gourmande à la moins gourmande, part de la session affichée,
/// mémoire physique du PC (totale et utilisée, 0 si inconnue).
/// </summary>
public sealed record RamReport(DateTime Time, IReadOnlyList<RamRow> Rows, long? ShownBytes, long PcTotalBytes, long PcUsedBytes)
{
    /// <summary>Familles suivies hors de HAICtor, dans l'ordre du graphique, avec leur libellé (clé de traduction).</summary>
    public static readonly (RamKind Kind, string Label)[] OutsideFamilies =
        [(RamKind.Claude, "Claude outside HAICtor"), (RamKind.Vibe, "Vibe outside HAICtor"), (RamKind.Codex, "Codex outside HAICtor")];

    /// <summary>HAICtor, ses sessions et tous les processus de Claude, de Vibe et de Codex.</summary>
    public long TotalBytes => Rows.Sum(row => row.Bytes);

    /// <summary>HAICtor et ses sessions, vus comme un tout.</summary>
    public IEnumerable<RamRow> HaictorRows => Rows.Where(row => row.Kind is RamKind.Haictor or RamKind.Session);

    public long HaictorGroupBytes => HaictorRows.Sum(row => row.Bytes);

    /// <summary>Processus d'une famille lancés hors de HAICtor.</summary>
    public IEnumerable<RamRow> RowsOf(RamKind kind) => Rows.Where(row => row.Kind == kind);

    public long BytesOf(RamKind kind) => RowsOf(kind).Sum(row => row.Bytes);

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
