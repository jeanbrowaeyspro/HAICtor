using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>
/// Point de jonction : un dossier d'un agent qui montre un dossier de la source, sans copie ni droit d'administrateur
/// (un lien symbolique en demanderait un).
/// </summary>
public static class FolderLink
{
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint SetReparsePoint = 0x000900A4;
    private const uint MountPointTag = 0xA0000003;

    /// <summary>Dossier montré par un lien (jonction ou lien symbolique), null si ce n'est pas un lien ou s'il n'existe pas.</summary>
    public static string? TargetOf(string path)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Un fichier, un dossier ou un lien porte ce chemin, même si la cible du lien n'existe plus.</summary>
    public static bool IsTaken(string path) => TargetOf(path) is not null || Path.Exists(path);

    public static void Create(string path, string target)
    {
        target = Path.GetFullPath(target);
        Directory.CreateDirectory(path);
        try
        {
            using var handle = CreateFile(path, GenericWrite, 0, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
            var data = Data(target);
            if (handle.IsInvalid || !DeviceIoControl(handle, SetReparsePoint, data, data.Length, 0, 0, out _, 0))
                throw new IOException(new Win32Exception().Message + " (" + path + ")");
        }
        catch
        {
            Directory.Delete(path, recursive: false);
            throw;
        }
    }

    /// <summary>Retire un lien sans toucher à sa cible. Un vrai dossier n'est jamais supprimé.</summary>
    public static void Remove(string path)
    {
        if (TargetOf(path) is not null)
            Directory.Delete(path, recursive: false);
    }

    /// <summary>REPARSE_DATA_BUFFER d'un point de montage : en-tête, positions, chemin interne puis chemin affiché.</summary>
    private static byte[] Data(string target)
    {
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(MountPointTag);
        writer.Write((ushort)(8 + substitute.Length + 2 + print.Length + 2));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)substitute.Length);
        writer.Write((ushort)(substitute.Length + 2));
        writer.Write((ushort)print.Length);
        writer.Write(substitute);
        writer.Write((ushort)0);
        writer.Write(print);
        writer.Write((ushort)0);
        return stream.ToArray();
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, nint output, int outputSize,
        out int returned, nint overlapped);
}
