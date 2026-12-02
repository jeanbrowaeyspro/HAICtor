using System.Collections.ObjectModel;

namespace HAICtor.Core.ViewModels;

public static class CollectionSync
{
    /// <summary>Met la collection dans l'ordre voulu en ne touchant qu'aux éléments qui changent de place (l'interface garde sélection et défilement).</summary>
    public static void SyncTo<T>(this ObservableCollection<T> list, IReadOnlyList<T> wanted)
    {
        for (var index = list.Count - 1; index >= 0; index--)
            if (!wanted.Contains(list[index]))
                list.RemoveAt(index);
        for (var index = 0; index < wanted.Count; index++)
        {
            var at = list.IndexOf(wanted[index]);
            if (at < 0)
                list.Insert(index, wanted[index]);
            else if (at != index)
                list.Move(at, index);
        }
    }
}
