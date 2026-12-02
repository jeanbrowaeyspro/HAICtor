using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows.Input;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Diff;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Preview;

/// <summary>Fichier de la liste de l'onglet "Fichiers" : chemin relatif (séparateur /), sorte d'aperçu, modifié ou non.</summary>
public sealed class PreviewFileItem(string relativePath, bool isChanged) : ObservableObject
{
    private bool _isChanged = isChanged;

    public string RelativePath { get; } = relativePath;

    public string Name => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];

    public string Folder => RelativePath.LastIndexOf('/') is var slash and > 0 ? RelativePath[..slash] : "";

    public PreviewKind Kind { get; } = PreviewKinds.Of(relativePath);

    /// <summary>Fichier modifié ou ajouté et pas encore commité.</summary>
    public bool IsChanged
    {
        get => _isChanged;
        set => SetField(ref _isChanged, value);
    }
}

/// <summary>Contenu lu d'un fichier pour son aperçu.</summary>
public sealed record FilePreview(string Path, string Title, PreviewKind Kind)
{
    /// <summary>Texte d'un fichier Markdown ou texte.</summary>
    public string Text { get; init; } = "";

    public CsvTable? Table { get; init; }

    /// <summary>Modifications non commitées d'un fichier Markdown ; null : aucune, ou fichier nouveau.</summary>
    public MarkdownChanges? Changes { get; init; }

    /// <summary>Message à la place de l'aperçu (fichier absent, trop gros, illisible) ; vide sinon.</summary>
    public string Message { get; init; } = "";

    /// <summary>Le texte lu a été coupé à <see cref="FilesViewModel.MaxTextLength"/>.</summary>
    public bool IsTruncated { get; init; }

    /// <summary>Date d'écriture du fichier lu, pour ne relire qu'un fichier qui a changé.</summary>
    public DateTime Stamp { get; init; }
}

/// <summary>
/// Onglet "Fichiers" : fichiers du projet de la session (ceux de git, ou un parcours du dossier), filtrés par une
/// saisie, les fichiers modifiés et non commités en premier ; aperçu du fichier choisi (Markdown avec ses
/// modifications, CSV, image, PDF, HTML, texte). L'aperçu se relit quand le fichier change, tant que l'onglet est
/// affiché. Créé et utilisé sur le fil de l'interface.
/// </summary>
public sealed class FilesViewModel : ObservableObject, IShownModel, IDisposable
{
    public static readonly TimeSpan DefaultWatchDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>Fichiers montrés au plus dans la liste ; les autres se trouvent par le filtre.</summary>
    public const int MaxListed = 400;

    /// <summary>Texte lu au plus (Markdown, CSV, texte) ; au-delà, il est coupé.</summary>
    public const int MaxTextLength = 2_000_000;

    private readonly ProjectFileIndex _index;
    private readonly GitChangesReader _reader;
    private readonly Action<string> _openFile;
    private readonly TimeSpan _watchDelay;
    private readonly SynchronizationContext? _context;
    private IReadOnlyList<string> _allFiles = [];
    private Dictionary<string, FileDiff> _changes = new(StringComparer.OrdinalIgnoreCase);
    private FolderWatcher? _watcher;
    private PreviewFileItem? _selectedFile;
    private FilePreview? _preview;
    private string _filter = "";
    private bool _showChanges = true;
    private bool _isShown;
    private bool _stale = true;
    private bool _isBusy;
    private bool _refreshPending;
    private int _moreCount;
    private int _loadVersion;
    private bool _disposed;

    /// <param name="openFile">Ouvre un fichier dans son logiciel.</param>
    public FilesViewModel(string workingDirectory, Action<string> openFile, ProjectFileIndex? index = null,
        GitChangesReader? reader = null, TimeSpan? watchDelay = null)
    {
        WorkingDirectory = workingDirectory;
        _openFile = openFile;
        _index = index ?? ProjectFileIndex.Shared;
        _reader = reader ?? GitChangesReader.CreateDefault();
        _watchDelay = watchDelay ?? DefaultWatchDelay;
        _context = SynchronizationContext.Current;
        RefreshCommand = new RelayCommand(() => RefreshAsync().Forget());
        OpenExternalCommand = new RelayCommand(() =>
        {
            if (Preview is { } preview && File.Exists(preview.Path))
                _openFile(preview.Path);
        });
    }

    public string WorkingDirectory { get; }

    public ObservableCollection<PreviewFileItem> Files { get; } = [];

    /// <summary>Fichiers qui répondent au filtre mais ne sont pas montrés (au-delà de <see cref="MaxListed"/>).</summary>
    public int MoreCount
    {
        get => _moreCount;
        private set
        {
            if (SetField(ref _moreCount, value))
                OnPropertyChanged(nameof(HasMore));
        }
    }

    public bool HasMore => MoreCount > 0;

    /// <summary>Mots cherchés dans le chemin, tous présents, sans tenir compte de la casse.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetField(ref _filter, value ?? ""))
                ApplyFilter();
        }
    }

    public PreviewFileItem? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetField(ref _selectedFile, value) && value is not null)
                LoadAsync(Path.Combine(WorkingDirectory, value.RelativePath.Replace('/', Path.DirectorySeparatorChar))).Forget();
        }
    }

    /// <summary>Aperçu affiché ; null : aucun fichier choisi.</summary>
    public FilePreview? Preview
    {
        get => _preview;
        private set
        {
            if (!SetField(ref _preview, value))
                return;
            OnPropertyChanged(nameof(HasPreview));
            OnPropertyChanged(nameof(ChangesSummary));
            OnPropertyChanged(nameof(HasChanges));
        }
    }

    public bool HasPreview => Preview is not null;

    /// <summary>Le fichier Markdown affiché a des modifications non commitées.</summary>
    public bool HasChanges => Preview?.Changes is not null;

    /// <summary>Lignes ajoutées et supprimées du fichier affiché, "+12 -3" ; vide sans modification.</summary>
    public string ChangesSummary => Preview?.Changes is { } changes ? $"+{changes.AddedCount} -{changes.RemovedCount}" : "";

    /// <summary>Les modifications non commitées sont marquées dans l'aperçu Markdown.</summary>
    public bool ShowChanges
    {
        get => _showChanges;
        set => SetField(ref _showChanges, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public ICommand RefreshCommand { get; }

    /// <summary>Ouvre le fichier affiché dans son logiciel.</summary>
    public ICommand OpenExternalCommand { get; }

    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (!SetField(ref _isShown, value) || !value || !_stale)
                return;
            RefreshAsync().Forget();
        }
    }

    /// <summary>
    /// Affiche un fichier venu d'ailleurs (fichier envoyé par Claude, lien) : choisi dans la liste s'il est dans le
    /// dossier de la session, sinon montré seul.
    /// </summary>
    public void Open(string path)
    {
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(WorkingDirectory, full).Replace('\\', '/');
        if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            SelectedFile = null;
            LoadAsync(full).Forget();
            return;
        }
        var item = Files.FirstOrDefault(file => file.RelativePath.Equals(relative, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            item = new PreviewFileItem(relative, _changes.ContainsKey(relative));
            Files.Insert(0, item);
        }
        if (ReferenceEquals(item, SelectedFile))
            LoadAsync(full).Forget();
        else
            SelectedFile = item;
    }

    /// <summary>Relit la liste des fichiers, leurs modifications et l'aperçu affiché s'il a changé.</summary>
    public async Task RefreshAsync()
    {
        if (_disposed)
            return;
        if (IsBusy)
        {
            _refreshPending = true;
            return;
        }
        IsBusy = true;
        try
        {
            EnsureWatcher();
            do
            {
                _refreshPending = false;
                _stale = false;
                var files = await _index.GetAsync(WorkingDirectory);
                var changes = await ReadChangesAsync();
                if (_disposed)
                    return;
                _allFiles = files.Where(item => item.Kind == CompletionKind.File).Select(item => item.Name).ToList();
                _changes = changes;
                ApplyFilter();
                if (Preview is { } preview && (Stamp(preview.Path) != preview.Stamp || Preview.Kind == PreviewKind.Markdown))
                    await LoadAsync(preview.Path, keepIfSame: true);
            }
            while (_refreshPending);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _watcher?.Dispose();
        _watcher = null;
    }

    private void ApplyFilter()
    {
        var words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matching = _allFiles
            .Where(path => words.All(word => path.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Concat(_changes.Keys.Where(path => !_allFiles.Contains(path, StringComparer.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(WorkingDirectory, path))
                && words.All(word => path.Contains(word, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(path => _changes.ContainsKey(path))
            .ThenByDescending(path => PreviewKinds.IsRich(path))
            .ToList();
        var selected = SelectedFile?.RelativePath;
        var shown = matching.Take(MaxListed).ToList();
        if (selected is not null && !shown.Contains(selected, StringComparer.OrdinalIgnoreCase))
            shown.Insert(0, selected);
        var previous = Files.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
        Files.Clear();
        foreach (var path in shown)
        {
            var item = previous.TryGetValue(path, out var kept) ? kept : new PreviewFileItem(path, false);
            item.IsChanged = _changes.ContainsKey(path);
            Files.Add(item);
        }
        MoreCount = Math.Max(0, matching.Count - MaxListed);
        if (selected is not null)
            _selectedFile = Files.FirstOrDefault(file => file.RelativePath.Equals(selected, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(SelectedFile));
    }

    private async Task<Dictionary<string, FileDiff>> ReadChangesAsync()
    {
        try
        {
            var result = await _reader.ReadAsync(WorkingDirectory);
            return result.Files.Where(file => file.Change != FileChangeKind.Deleted)
                .GroupBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            return new Dictionary<string, FileDiff>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Lit le fichier pour son aperçu ; une lecture plus récente l'emporte sur une lecture plus ancienne.</summary>
    private async Task LoadAsync(string path, bool keepIfSame = false)
    {
        var version = ++_loadVersion;
        var relative = Path.GetRelativePath(WorkingDirectory, path).Replace('\\', '/');
        var diff = _changes.GetValueOrDefault(relative);
        var preview = await Task.Run(() => Read(path, diff));
        if (_disposed || version != _loadVersion)
            return;
        if (keepIfSame && Preview is { } current && SameContent(current, preview))
            return;
        Preview = preview;
    }

    private static bool SameContent(FilePreview a, FilePreview b) =>
        a.Path == b.Path && a.Stamp == b.Stamp && a.Message == b.Message
        && (a.Changes is null) == (b.Changes is null)
        && (a.Changes is null || (a.Changes.AddedCount == b.Changes!.AddedCount && a.Changes.RemovedCount == b.Changes.RemovedCount
            && a.Changes.Added.SetEquals(b.Changes.Added)));

    internal static FilePreview Read(string path, FileDiff? diff)
    {
        var title = Path.GetFileName(path);
        var kind = PreviewKinds.Of(path);
        if (!File.Exists(path))
            return new FilePreview(path, title, kind) { Message = "The file no longer exists." };
        var stamp = Stamp(path);
        if (kind is PreviewKind.Image or PreviewKind.Pdf or PreviewKind.Html or PreviewKind.None)
            return new FilePreview(path, title, kind) { Stamp = stamp, Message = kind == PreviewKind.None ? "No preview for this file." : "" };
        try
        {
            var (text, truncated, binary) = ReadText(path);
            if (binary)
                return new FilePreview(path, title, PreviewKind.None) { Stamp = stamp, Message = "No preview for this file." };
            return kind switch
            {
                PreviewKind.Csv => new FilePreview(path, title, kind)
                {
                    Stamp = stamp,
                    Table = CsvTable.Parse(text, Path.GetExtension(path).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : null),
                    IsTruncated = truncated,
                },
                PreviewKind.Markdown => new FilePreview(path, title, kind)
                {
                    Stamp = stamp,
                    Text = text,
                    Changes = MarkdownChanges.From(diff),
                    IsTruncated = truncated,
                },
                _ => new FilePreview(path, title, kind) { Stamp = stamp, Text = text, IsTruncated = truncated },
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FilePreview(path, title, kind) { Stamp = stamp, Message = ex.Message };
        }
    }

    /// <summary>Texte du fichier (UTF-8 ou BOM), coupé à <see cref="MaxTextLength"/> ; binaire s'il contient un caractère nul.</summary>
    private static (string Text, bool Truncated, bool Binary) ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[MaxTextLength + 1];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        var text = new string(buffer, 0, Math.Min(count, MaxTextLength));
        return (text, count > MaxTextLength, text.AsSpan(0, Math.Min(text.Length, 8000)).Contains('\0'));
    }

    private static DateTime Stamp(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private void EnsureWatcher()
    {
        if (_watcher is not null || !Directory.Exists(WorkingDirectory))
            return;
        FolderWatcher watcher;
        try
        {
            watcher = new FolderWatcher(WorkingDirectory, _watchDelay,
                accepts: path => !path.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return;
        }
        watcher.Changed += (_, _) =>
        {
            if (_context is null)
                OnFolderChanged();
            else
                _context.Post(_ => OnFolderChanged(), null);
        };
        _watcher = watcher;
    }

    private void OnFolderChanged()
    {
        if (_disposed)
            return;
        if (IsShown)
            RefreshAsync().Forget();
        else
            _stale = true;
    }
}
