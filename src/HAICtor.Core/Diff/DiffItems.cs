using System.Windows.Input;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Diff;

/// <summary>Fichier de la liste des modifications, avec ses lignes créées à la première consultation.</summary>
public sealed class DiffFileItem(FileDiff file, DiffCommentStore comments)
{
    private IReadOnlyList<DiffLineItem>? _lines;

    public FileDiff File { get; } = file;

    public string Path => File.Path;

    public string FileName => Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>Dossier du fichier (vide à la racine), ou ancien chemin d'un fichier renommé.</summary>
    public string Detail => File.OldPath is { } old ? $"{old} →" : Path.LastIndexOf('/') is var slash and > 0 ? Path[..slash] : "";

    /// <summary>Lettre de la modification, comme git status : M, A, D, R, U (non suivi).</summary>
    public string ChangeCode => File.Change switch
    {
        FileChangeKind.Added => "A",
        FileChangeKind.Deleted => "D",
        FileChangeKind.Renamed => "R",
        FileChangeKind.Untracked => "U",
        _ => "M",
    };

    public FileChangeKind Change => File.Change;

    public string AddedText => File.AddedCount > 0 ? $"+{File.AddedCount}" : "";

    public string RemovedText => File.RemovedCount > 0 ? $"-{File.RemovedCount}" : "";

    public DiffBody Body => File.Body;

    public IReadOnlyList<DiffLineItem> Lines =>
        _lines ??= File.Lines.Select(line => new DiffLineItem(line, DiffCommentKey.Of(Path, line), comments)).ToList();

    /// <summary>Commentaires effacés ou remplacés : les lignes déjà créées relisent le leur.</summary>
    internal void RefreshComments()
    {
        if (_lines is null)
            return;
        foreach (var line in _lines)
            line.RefreshComment();
    }
}

/// <summary>Ligne du diff affichée : numéros, signe, texte, et commentaire saisi en cliquant dessus.</summary>
public sealed class DiffLineItem : ObservableObject
{
    private readonly DiffCommentStore _comments;
    private bool _isEditing;
    private string _text;

    public DiffLineItem(DiffLine line, DiffCommentKey? key, DiffCommentStore comments)
    {
        Line = line;
        Key = key;
        _comments = comments;
        _text = key is null ? "" : comments.Get(key);
        EditCommand = new RelayCommand(() => IsEditing = CanComment);
    }

    public DiffLine Line { get; }

    public DiffCommentKey? Key { get; }

    public DiffLineKind Kind => Line.Kind;

    public string Text => Line.Text;

    public string OldNumber => Line.OldNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";

    public string NewNumber => Line.NewNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";

    public string Sign => Line.Kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "-",
        _ => "",
    };

    public bool CanComment => Key is not null;

    /// <summary>Texte saisi, tel quel ; le commentaire enregistré est retiré quand le texte est vide.</summary>
    public string Comment
    {
        get => _text;
        set
        {
            if (Key is null || value == _text)
                return;
            _text = value;
            _comments.Set(Key, value);
            NotifyComment();
        }
    }

    public bool HasComment => !string.IsNullOrWhiteSpace(_text);

    /// <summary>Zone de commentaire ouverte par un clic sur la ligne.</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (SetField(ref _isEditing, value))
                OnPropertyChanged(nameof(ShowsComment));
        }
    }

    /// <summary>La zone de commentaire est visible : en cours de saisie, ou commentaire déjà écrit.</summary>
    public bool ShowsComment => IsEditing || HasComment;

    public ICommand EditCommand { get; }

    internal void RefreshComment()
    {
        _text = Key is null ? "" : _comments.Get(Key);
        NotifyComment();
    }

    private void NotifyComment()
    {
        OnPropertyChanged(nameof(Comment));
        OnPropertyChanged(nameof(HasComment));
        OnPropertyChanged(nameof(ShowsComment));
    }
}
