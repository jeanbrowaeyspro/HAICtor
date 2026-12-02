using HAICtor.Core.Storage;
using Microsoft.VisualBasic.FileIO;

namespace HAICtor.Dialogs;

/// <summary>
/// Corbeille de Windows (opération de fichiers du shell) : seules les erreurs sont montrées par Windows, et une
/// annulation lève <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class WindowsRecycleBin : IRecycleBin
{
    public void SendToRecycleBin(string folder) =>
        FileSystem.DeleteDirectory(folder, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
}
