using System.Collections.ObjectModel;
using System.Windows.Input;
using HAICtor.Core.Diff;
using HAICtor.Core.Storage;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Memory;

/// <summary>
/// Vue mémoire : CLAUDE.md et fichiers de mémoire d'un projet (ou CLAUDE.md global de l'utilisateur) en arbre de
/// titres. Relue à la demande et quand un fichier .md change, seulement tant que la vue est affichée
/// (<see cref="IsShown"/>). Créée et utilisée sur le fil de l'interface.
/// </summary>
public sealed class MemoryViewModel : ObservableObject, IShownModel, IDisposable
{
    public static readonly TimeSpan DefaultWatchDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>Taille lue au plus par fichier : au-delà, le texte est coupé.</summary>
    public const int MaxFileLength = 1_000_000;

    private const string MemoryFolderKey = "memory:";

    private readonly MemoryScope _scope;
    private readonly Action<string> _openFile;
    private readonly TimeSpan _watchDelay;
    private readonly SynchronizationContext? _context;
    private readonly List<FolderWatcher> _watchers = [];
    private List<MemoryScope.WatchedFolder> _watchedFolders = [];
    private MemoryNode? _selected;
    private bool _isShown;
    private bool _disposed;

    /// <param name="openFile">Ouvre un fichier dans l'éditeur par défaut.</param>
    public MemoryViewModel(MemoryScope scope, Action<string> openFile, TimeSpan? watchDelay = null)
    {
        _scope = scope;
        _openFile = openFile;
        _watchDelay = watchDelay ?? DefaultWatchDelay;
        _context = SynchronizationContext.Current;
        RefreshCommand = new RelayCommand(Refresh);
        OpenCommand = new RelayCommand(OpenSelected);
    }

    /// <summary>Un nœud par fichier présent (les fichiers du dossier memory sous un nœud "Mémoire").</summary>
    public ObservableCollection<MemoryNode> Nodes { get; } = [];

    public bool HasNodes => Nodes.Count > 0;

    public MemoryNode? Selected
    {
        get => _selected;
        set
        {
            if (!SetField(ref _selected, value))
                return;
            if (value is not null)
            {
                value.IsSelected = true;
                // Un titre sélectionné se déplie, ses parents aussi : il est visible avec ses sous-titres.
                for (var node = value; node is not null; node = node.Parent)
                    node.IsExpanded = true;
            }
            OnPropertyChanged(nameof(CanOpen));
        }
    }

    /// <summary>Le nœud sélectionné appartient à un fichier.</summary>
    public bool CanOpen => _selected?.FilePath is not null;

    public ICommand RefreshCommand { get; }

    public ICommand OpenCommand { get; }

    /// <summary>
    /// La vue affiche ces fichiers : relecture immédiate et surveillance des dossiers. Cachée : plus de surveillance,
    /// la relecture suivante se fait au prochain affichage.
    /// </summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_disposed || !SetField(ref _isShown, value))
                return;
            if (value)
            {
                Refresh();
            }
            else
            {
                StopWatching();
            }
        }
    }

    /// <summary>Relit les fichiers ; dépliage et sélection sont gardés pour les nœuds qui existent encore.</summary>
    public void Refresh()
    {
        if (_disposed)
            return;
        if (_isShown)
            Watch();
        var expanded = Nodes.SelectMany(n => n.SelfAndDescendants()).Where(n => n.IsExpanded).Select(n => n.Key).ToHashSet();
        var selectedKey = _selected?.Key;

        Nodes.Clear();
        MemoryNode? memoryFolder = null;
        foreach (var file in _scope.ListFiles())
        {
            if (!file.InMemoryFolder)
            {
                Nodes.Add(ReadFile(file, null));
                continue;
            }
            if (memoryFolder is null)
            {
                memoryFolder = new MemoryNode(MemoryNodeKind.Folder, Localizer.Instance["Memory"], "", null, MemoryFolderKey);
                Nodes.Add(memoryFolder);
            }
            memoryFolder.Children.Add(ReadFile(file, memoryFolder));
        }

        MemoryNode? selected = null;
        foreach (var node in Nodes.SelectMany(n => n.SelfAndDescendants()))
        {
            node.IsExpanded = expanded.Contains(node.Key);
            if (node.Key == selectedKey)
                selected = node;
        }
        _selected = selected;
        if (selected is not null)
            selected.IsSelected = true;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(CanOpen));
        OnPropertyChanged(nameof(HasNodes));
    }

    /// <summary>Nœud d'un fichier et de ses titres ; un fichier illisible affiche la raison.</summary>
    private static MemoryNode ReadFile(MemoryFile file, MemoryNode? parent)
    {
        string text;
        try
        {
            using var stream = SharedFile.OpenRead(file.Path);
            using var reader = new StreamReader(stream);
            if (stream.Length <= MaxFileLength)
            {
                text = reader.ReadToEnd();
            }
            else
            {
                var buffer = new char[MaxFileLength];
                text = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new MemoryNode(MemoryNodeKind.File, file.Label,
                Localizer.Instance.Format("The file could not be read: {0}", exception.Message), file.Path, file.Path, parent);
        }

        var node = new MemoryNode(MemoryNodeKind.File, file.Label, text.TrimEnd(), file.Path, file.Path, parent);
        AddSections(node, MarkdownOutline.Parse(text), file.Path);
        return node;
    }

    private static void AddSections(MemoryNode parent, IReadOnlyList<MarkdownSection> sections, string path)
    {
        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            var node = new MemoryNode(MemoryNodeKind.Section, section.Title, section.Text, path, $"{parent.Key}\n{i}:{section.Title}", parent);
            AddSections(node, section.Children, path);
            parent.Children.Add(node);
        }
    }

    private void OpenSelected()
    {
        if (_selected?.FilePath is { } path && File.Exists(path))
            _openFile(path);
    }

    /// <summary>Surveillance des dossiers existants, revue à chaque relecture (un dossier a pu apparaître ou disparaître).</summary>
    private void Watch()
    {
        var existing = _scope.WatchedFolders.Where(f => Directory.Exists(f.Path)).ToList();
        if (_watchers.Count > 0 && existing.SequenceEqual(_watchedFolders))
            return;
        StopWatching();
        _watchedFolders = existing;
        foreach (var folder in existing)
        {
            try
            {
                var watcher = new FolderWatcher(folder.Path, _watchDelay, "*.md", folder.IncludeSubdirectories);
                watcher.Changed += OnFolderChanged;
                _watchers.Add(watcher);
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // Dossier disparu ou inaccessible : seul le bouton Actualiser relira.
            }
        }
    }

    private void StopWatching()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Changed -= OnFolderChanged;
            watcher.Dispose();
        }
        _watchers.Clear();
        _watchedFolders = [];
    }

    /// <summary>Fichier .md modifié (fil de fond) : relecture sur le fil de l'interface.</summary>
    private void OnFolderChanged(object? sender, EventArgs e)
    {
        if (_context is null)
        {
            Refresh();
            return;
        }
        _context.Post(_ =>
        {
            if (_isShown)
                Refresh();
        }, null);
    }

    public void Dispose()
    {
        _disposed = true;
        StopWatching();
    }
}
