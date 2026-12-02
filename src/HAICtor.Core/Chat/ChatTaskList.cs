using System.Collections.ObjectModel;
using System.Windows.Input;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Carte de la liste des tâches de Claude (TodoWrite, TaskCreate / TaskUpdate) sous le fil du chat : dernière version
/// seulement, mise à jour à chaque lecture du .jsonl. Repliée sur le nombre de tâches terminées, la liste se déplie
/// au clic ; la carte s'efface quand toutes les tâches sont terminées.
/// </summary>
public sealed class ChatTaskList : ObservableObject
{
    private bool _isExpanded;

    public ChatTaskList()
    {
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }

    public ObservableCollection<TranscriptTask> Tasks { get; } = [];

    public int Done => Tasks.Count(task => task.Status == TranscriptTaskStatus.Completed);

    public int Total => Tasks.Count;

    /// <summary>Au moins une tâche reste à faire ou en cours.</summary>
    public bool IsVisible => Done < Total;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public ICommand ToggleCommand { get; }

    /// <summary>Nouvelle version de la liste ; rien ne bouge si elle est identique à celle affichée.</summary>
    public void Update(IReadOnlyList<TranscriptTask> tasks)
    {
        if (tasks.SequenceEqual(Tasks))
            return;
        Tasks.Clear();
        foreach (var task in tasks)
            Tasks.Add(task);
        OnPropertyChanged(nameof(Done));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(IsVisible));
    }
}
