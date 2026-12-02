using System.ComponentModel;
using System.Runtime.InteropServices;
using HAICtor.Terminal.Native;

namespace HAICtor.Terminal.Processes;

/// <summary>Mémoire consommée par l'ensemble des processus d'une session.</summary>
/// <param name="ProcessCount">Nombre de processus vivants mesurés.</param>
/// <param name="PrivateBytes">Somme de la mémoire privée (octets).</param>
/// <param name="WorkingSetBytes">Somme de la mémoire physique utilisée (octets).</param>
public readonly record struct MemoryUsage(int ProcessCount, long PrivateBytes, long WorkingSetBytes);

/// <summary>
/// Job Object Windows qui contient tout l'arbre de processus d'une session.
/// Fermer le job (Dispose) tue tous ses processus, y compris si l'application s'arrête brutalement.
/// </summary>
public sealed class JobObject : IDisposable
{
    private readonly SafeJobHandle _handle;

    public JobObject()
    {
        _handle = NativeMethods.CreateJobObject(IntPtr.Zero, null);
        if (_handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        var info = new NativeMethods.JobObjectExtendedLimitInformationData
        {
            BasicLimitInformation = { LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose },
        };
        if (!NativeMethods.SetInformationJobObject(
                _handle,
                NativeMethods.JobObjectExtendedLimitInformation,
                ref info,
                Marshal.SizeOf<NativeMethods.JobObjectExtendedLimitInformationData>()))
        {
            var error = Marshal.GetLastWin32Error();
            _handle.Dispose();
            throw new Win32Exception(error);
        }
    }

    public bool IsDisposed => _handle.IsClosed;

    /// <summary>Place un processus (et ses futurs enfants) dans le job.</summary>
    public void AddProcess(IntPtr processHandle)
    {
        if (!NativeMethods.AssignProcessToJobObject(_handle, processHandle))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <summary>Place un processus .NET déjà lancé dans le job.</summary>
    public void AddProcess(System.Diagnostics.Process process) => AddProcess(process.Handle);

    /// <summary>Identifiants des processus encore présents dans le job.</summary>
    public IReadOnlyList<int> GetProcessIds()
    {
        if (_handle.IsClosed)
        {
            return [];
        }

        var capacity = 64;
        while (true)
        {
            var size = 8 + (capacity * IntPtr.Size);
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NativeMethods.QueryInformationJobObject(_handle, NativeMethods.JobObjectBasicProcessIdList, buffer, size, out _))
                {
                    var count = Marshal.ReadInt32(buffer, 4);
                    var ids = new int[count];
                    for (var i = 0; i < count; i++)
                    {
                        ids[i] = (int)Marshal.ReadIntPtr(buffer, 8 + (i * IntPtr.Size));
                    }

                    return ids;
                }

                const int errorMoreData = 234;
                var error = Marshal.GetLastWin32Error();
                if (error != errorMoreData)
                {
                    throw new Win32Exception(error);
                }

                capacity = Math.Max(capacity * 2, Marshal.ReadInt32(buffer, 0) + 8);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>Somme de la mémoire privée et du jeu de travail de tous les processus du job.</summary>
    public MemoryUsage GetMemoryUsage()
    {
        var count = 0;
        long privateBytes = 0;
        long workingSet = 0;
        foreach (var pid in GetProcessIds())
        {
            using var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, pid);
            if (process.IsInvalid
                || !NativeMethods.GetProcessMemoryInfo(process, out var counters, Marshal.SizeOf<NativeMethods.ProcessMemoryCountersEx>()))
            {
                continue;
            }

            count++;
            privateBytes += (long)counters.PrivateUsage;
            workingSet += (long)counters.WorkingSetSize;
        }

        return new MemoryUsage(count, privateBytes, workingSet);
    }

    /// <summary>
    /// Vide la mémoire physique de tous les processus du job : leurs pages partent dans le fichier d'échange et
    /// reviennent à la demande. Rend le nombre de processus vidés.
    /// </summary>
    public int TrimWorkingSet()
    {
        var count = 0;
        foreach (var pid in GetProcessIds())
        {
            using var process = NativeMethods.OpenProcess(
                NativeMethods.ProcessSetQuota | NativeMethods.ProcessQueryLimitedInformation, false, pid);
            if (!process.IsInvalid && NativeMethods.SetProcessWorkingSetSize(process, -1, -1))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Tue immédiatement tous les processus du job, sans fermer le job.</summary>
    public void Terminate(uint exitCode = 1)
    {
        if (!_handle.IsClosed)
        {
            NativeMethods.TerminateJobObject(_handle, exitCode);
        }
    }

    /// <summary>Ferme le job : Windows tue tous les processus qu'il contient.</summary>
    public void Dispose() => _handle.Dispose();
}
