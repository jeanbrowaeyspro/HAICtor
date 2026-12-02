using System.Collections.ObjectModel;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Memory;

public enum MemoryNodeKind
{
    /// <summary>Regroupement des fichiers du dossier memory.</summary>
    Folder,
    File,
    Section,
}

/// <summary>
/// Nœud de l'arbre de la vue mémoire : dossier, fichier ou titre markdown. <see cref="Text"/> est le texte affiché
/// quand le nœud est sélectionné (fichier entier, ou section avec ses sous-sections).
/// </summary>
public sealed class MemoryNode : ObservableObject
{
    private bool _isExpanded;
    private bool _isSelected;

    public MemoryNode(MemoryNodeKind kind, string title, string text, string? filePath, string key, MemoryNode? parent = null)
    {
        Kind = kind;
        Title = title;
        Text = text;
        FilePath = filePath;
        Key = key;
        Parent = parent;
    }

    public MemoryNodeKind Kind { get; }

    public MemoryNode? Parent { get; }

    public string Title { get; }

    public string Text { get; }

    /// <summary>Fichier qui contient le nœud ; null pour le dossier memory.</summary>
    public string? FilePath { get; }

    /// <summary>Identifiant stable d'une lecture à l'autre : dépliage et sélection gardés après une relecture.</summary>
    public string Key { get; }

    public ObservableCollection<MemoryNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public IEnumerable<MemoryNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}
