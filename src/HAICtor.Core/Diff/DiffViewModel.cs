using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Diff;

/// <summary>
/// Onglet "Modifications" d'une session : modifications non commitées de son dossier de travail, relues à la demande
/// et quand le dossier change (seulement lorsque l'onglet affiche cette session), commentaires ligne par ligne
/// envoyés ensemble à Claude. Créé et utilisé sur le fil de l'interface.
/// </summary>
public sealed class DiffViewModel : ObservableObject, IShownModel, IDisposable
{
    public static readonly TimeSpan DefaultWatchDelay = TimeSpan.FromSeconds(1);

    private readonly Func<string, Task> _sendText;
    private readonly GitChangesReader _reader;
    private readonly TimeSpan _watchDelay;
    private readonly SynchronizationContext? _context;
    private readonly DiffCommentStore _comments = new();
    private FolderWatcher? _watcher;
    private DiffFileItem? _selectedFile;
    private ChangesState _state = ChangesState.Loading;
    private string _errorMessage = "";
    private bool _isBusy;
    private bool _isShown;
    private bool _stale = true;
    private bool _refreshPending;
    private bool _disposed;

    /// <param name="sendText">Tape le texte dans le terminal de la session et le valide.</param>
    public DiffViewModel(string workingDirectory, Func<string, Task> sendText, GitChangesReader? reader = null, TimeSpan? watchDelay = null)
    {
        WorkingDirectory = workingDirectory;
        _sendText = sendText;
        _reader = reader ?? GitChangesReader.CreateDefault();
        _watchDelay = watchDelay ?? DefaultWatchDelay;
        _context = SynchronizationContext.Current;
        _comments.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(CommentCount));
            OnPropertyChanged(nameof(CanSend));
        };
        RefreshCommand = new RelayCommand(() => RefreshAsync().Forget());
        SendCommentsCommand = new RelayCommand(() => SendCommentsAsync().Forget());
    }

    public string WorkingDirectory { get; }

    public ObservableCollection<DiffFileItem> Files { get; } = [];

    public DiffFileItem? SelectedFile
    {
        get => _selectedFile;
        set => SetField(ref _selectedFile, value);
    }

    public ChangesState State
    {
        get => _state;
        private set
        {
            if (SetField(ref _state, value))
                OnPropertyChanged(nameof(HasFiles));
        }
    }

    /// <summary>Il y a des fichiers modifiés à afficher.</summary>
    public bool HasFiles => State == ChangesState.Changed;

    /// <summary>Message de git quand la lecture a échoué.</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetField(ref _errorMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public int CommentCount => _comments.Count;

    public bool CanSend => _comments.Count > 0;

    public ICommand RefreshCommand { get; }

    public ICommand SendCommentsCommand { get; }

    /// <summary>
    /// L'onglet affiche cette session : la surveillance du dossier déclenche alors une relecture. Une session cachée
    /// note seulement que son diff est à relire, ce qui est fait dès qu'elle est de nouveau affichée.
    /// </summary>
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

    /// <summary>Relit les modifications ; une demande faite pendant une lecture en relance une à la fin.</summary>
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
                var result = await ReadAsync();
                if (_disposed)
                    return;
                Apply(result);
            }
            while (_refreshPending);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Tape tous les commentaires dans le terminal de la session ("chemin:ligne commentaire"), puis les efface.</summary>
    public async Task SendCommentsAsync()
    {
        if (_comments.Count == 0)
            return;
        await _sendText(_comments.Format());
        _comments.Clear();
        foreach (var file in Files)
            file.RefreshComments();
    }

    public void Dispose()
    {
        _disposed = true;
        _watcher?.Dispose();
        _watcher = null;
    }

    private async Task<ChangesResult> ReadAsync()
    {
        try
        {
            return await _reader.ReadAsync(WorkingDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            return ChangesResult.Of(ChangesState.Failed, ex.Message);
        }
    }

    /// <summary>
    /// Nouvelle liste : un fichier dont le diff n'a pas changé garde son élément (et la saisie en cours sur ses
    /// lignes), la liste n'est pas touchée si rien n'a changé.
    /// </summary>
    private void Apply(ChangesResult result)
    {
        var selected = SelectedFile?.Path;
        var previous = new Dictionary<string, DiffFileItem>();
        foreach (var file in Files)
            previous.TryAdd(file.Path, file);
        var items = result.Files
            .Select(file => previous.TryGetValue(file.Path, out var old) && old.File.SameAs(file) ? old : new DiffFileItem(file, _comments))
            .ToList();
        if (!items.SequenceEqual(Files))
        {
            Files.Clear();
            foreach (var item in items)
                Files.Add(item);
        }
        ErrorMessage = result.Message;
        State = result.State;
        SelectedFile = Files.FirstOrDefault(f => f.Path == selected) ?? Files.FirstOrDefault();
    }

    /// <summary>Surveillance du dossier, créée au premier affichage (ou à la relecture qui suit la création du dossier).</summary>
    private void EnsureWatcher()
    {
        if (_watcher is not null || !Directory.Exists(WorkingDirectory))
            return;
        try
        {
            _watcher = new FolderWatcher(WorkingDirectory, _watchDelay);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return;
        }
        _watcher.Changed += (_, _) =>
        {
            if (_context is null)
                OnFolderChanged();
            else
                _context.Post(_ => OnFolderChanged(), null);
        };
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
