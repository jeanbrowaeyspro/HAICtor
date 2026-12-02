using System.Runtime.InteropServices;

namespace HAICtor;

/// <summary>Appels Win32 de l'application (fenêtres).</summary>
internal static class NativeMethods
{
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);

    /// <summary>Compacte le tas managé puis rend à Windows la mémoire inutilisée (fenêtre réduite).</summary>
    internal static void TrimMemory()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowEnabled(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnableWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public Point MinPosition;
        public Point MaxPosition;
        public Rect NormalPosition;
    }

    internal const int ShowNormal = 1;
    internal const int ShowMaximized = 3;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowPlacement(IntPtr window, ref WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPlacement(IntPtr window, ref WindowPlacement placement);

    /// <summary>Aucun écran si le rectangle n'en touche aucun.</summary>
    private const uint MonitorDefaultToNull = 0;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);

    /// <summary>Vrai si le rectangle (pixels) touche un écran branché.</summary>
    internal static bool IsOnAScreen(Rect rect) => MonitorFromRect(ref rect, MonitorDefaultToNull) != IntPtr.Zero;

    /// <summary>Écran le plus proche si la fenêtre n'en touche aucun.</summary>
    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    /// <summary>Rectangle réel de la fenêtre en pixels, agrandie ou non.</summary>
    internal static Rect? WindowRect(IntPtr window) => GetWindowRect(window, out var rect) ? rect : null;

    /// <summary>Zone de travail (sans la barre des tâches), en pixels, de l'écran où se trouve la fenêtre.</summary>
    internal static Rect? WorkAreaOf(IntPtr window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(window, MonitorDefaultToNearest), ref info) ? info.Work : null;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x8;
    private const int TokenElevation = 20;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int length, out int returned);

    /// <summary>Élévation du bureau Windows (Explorateur) : null s'il est introuvable ou illisible.</summary>
    internal static bool? IsShellElevated()
    {
        var shell = GetShellWindow();
        if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out var processId) == 0)
            return null;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
            return null;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token))
                return null;
            try
            {
                return GetTokenInformation(token, TokenElevation, out var elevated, sizeof(int), out _) ? elevated != 0 : null;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>Tout processus peut passer une fenêtre au premier plan.</summary>
    internal const int AnyProcess = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AllowSetForegroundWindow(int processId);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    /// <summary>Barre de titre et bouton de la barre des tâches.</summary>
    private const uint FlashAll = 0x3;

    /// <summary>Jusqu'à ce que la fenêtre passe au premier plan.</summary>
    private const uint FlashUntilForeground = 0xC;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    /// <summary>Fait clignoter le bouton de la fenêtre dans la barre des tâches jusqu'à ce qu'elle passe au premier plan.</summary>
    internal static void FlashUntilActivated(IntPtr window)
    {
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = window,
            Flags = FlashAll | FlashUntilForeground,
        };
        FlashWindowEx(ref info);
    }

    private const byte CapsLockKey = 0x14;
    private const byte CapsLockScanCode = 0x3A;
    private const uint KeyUpEvent = 2;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scanCode, uint flags, UIntPtr extraInfo);

    /// <summary>Appui simulé sur Verr. Maj : rend à la touche l'état qu'elle avait avant un appui déjà reçu.</summary>
    internal static void PressCapsLock()
    {
        keybd_event(CapsLockKey, CapsLockScanCode, 0, UIntPtr.Zero);
        keybd_event(CapsLockKey, CapsLockScanCode, KeyUpEvent, UIntPtr.Zero);
    }
}
