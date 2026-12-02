using System.Collections.ObjectModel;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat.Input;

/// <summary>Liste déroulante de la saisie : propositions filtrées, proposition choisie au clavier, ouverte ou non.</summary>
public sealed class CompletionList : ObservableObject
{
    private int _selectedIndex = -1;

    public ObservableCollection<CompletionItem> Items { get; } = [];

    /// <summary>Affichée tant qu'elle a des propositions.</summary>
    public bool IsOpen => Items.Count > 0;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set => SetField(ref _selectedIndex, value);
    }

    public CompletionItem? Selected => SelectedIndex >= 0 && SelectedIndex < Items.Count ? Items[SelectedIndex] : null;

    /// <summary>Remplace les propositions, la première choisie ; une liste vide ferme.</summary>
    public void Show(IReadOnlyList<CompletionItem> items)
    {
        var wasOpen = IsOpen;
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);
        SelectedIndex = items.Count > 0 ? 0 : -1;
        if (wasOpen != IsOpen)
            OnPropertyChanged(nameof(IsOpen));
    }

    public void Close() => Show([]);

    /// <summary>Choix de la proposition voisine, en boucle d'un bout à l'autre.</summary>
    public void Move(int delta)
    {
        if (Items.Count > 0)
            SelectedIndex = ((SelectedIndex + delta) % Items.Count + Items.Count) % Items.Count;
    }
}
