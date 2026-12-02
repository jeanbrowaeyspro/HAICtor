using HAICtor.Core.Activity;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Conversations d'avant les compactages de la session, en tête du fil et en lecture seule : la plus récente affichée
/// d'emblée, les plus anciennes une à une par la ligne "Show the previous conversation" (<see cref="ChatEarlierItem"/>).
/// </summary>
public sealed partial class ChatViewModel
{
    /// <summary>Lectures des conversations pas encore affichées, de la plus récente à la plus ancienne.</summary>
    private List<Func<IReadOnlyList<TranscriptEntry>>> _earlier = [];

    /// <summary>Éléments en tête du fil qui n'appartiennent pas à la conversation en cours (ligne d'affichage comprise).</summary>
    private int _earlierCount;

    /// <summary>Change à chaque remplacement des conversations d'avant : une lecture en cours d'avant est écartée.</summary>
    private int _earlierGeneration;

    private ChatEarlierItem? _earlierLine;

    /// <summary>
    /// Conversations d'avant les compactages (lectures du .jsonl, la plus récente en premier) : la plus récente est
    /// lue hors du fil de l'interface et placée en tête du fil, les autres attendent la ligne d'affichage.
    /// </summary>
    public Task SetEarlierAsync(IReadOnlyList<Func<IReadOnlyList<TranscriptEntry>>> conversations)
    {
        ClearEarlier();
        _earlier = [.. conversations];
        return ShowEarlierAsync();
    }

    /// <summary>
    /// Bascule après un compactage : le fil lu du chat d'avant, ses propres conversations d'avant comprises, passe tel
    /// quel en tête de ce fil, sans relecture ; les conversations qu'il n'affichait pas encore restent à afficher.
    /// </summary>
    public void TakeEarlierFrom(ChatViewModel previous)
    {
        ClearEarlier();
        var items = previous.Items.Take(previous.ReadCount).Where(item => item is not ChatEarlierItem).ToList();
        foreach (var prompt in items.OfType<ChatPromptItem>())
            prompt.DisableRewind();
        _earlier = [.. previous._earlier];
        InsertEarlier(items);
    }

    /// <summary>
    /// Conversation suivante lue hors du fil de l'interface et ajoutée au-dessus des autres ; une conversation
    /// introuvable ou vide est sautée.
    /// </summary>
    public async Task ShowEarlierAsync()
    {
        if (_earlierLine is { IsLoading: true })
            return;
        var generation = _earlierGeneration;
        while (_earlier.Count > 0)
        {
            var read = _earlier[0];
            _earlierLine?.IsLoading = true;
            IReadOnlyList<TranscriptEntry> entries;
            try
            {
                entries = await Task.Run(read);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning("Conversation d'avant un compactage illisible", exception);
                entries = [];
            }
            if (generation != _earlierGeneration)
                return;
            _earlierLine?.IsLoading = false;
            _earlier.RemoveAt(0);
            var items = ReadOnlyItems(entries);
            InsertEarlier(items);
            if (items.Count > 0)
                return;
        }
    }

    /// <summary>Éléments ajoutés sous la ligne d'affichage, au-dessus des conversations déjà affichées.</summary>
    private void InsertEarlier(IReadOnlyList<ChatItem> items)
    {
        var at = _earlierLine is null ? 0 : 1;
        for (var i = 0; i < items.Count; i++)
            Items.Insert(at + i, items[i]);
        _earlierCount += items.Count;
        if (_earlier.Count > 0 && _earlierLine is null)
        {
            _earlierLine = new ChatEarlierItem(new RelayCommand(() => ShowEarlierAsync().Forget()));
            Items.Insert(0, _earlierLine);
            _earlierCount++;
        }
        else if (_earlier.Count == 0 && _earlierLine is not null)
        {
            Items.Remove(_earlierLine);
            _earlierLine = null;
            _earlierCount--;
        }
    }

    private void ClearEarlier()
    {
        _earlierGeneration++;
        for (; _earlierCount > 0; _earlierCount--)
            Items.RemoveAt(0);
        _earlierLine = null;
        _earlier = [];
    }

    /// <summary>Éléments du fil tirés des lignes d'une conversation, comme dans un chat, sans retour en arrière possible.</summary>
    private static List<ChatItem> ReadOnlyItems(IReadOnlyList<TranscriptEntry> entries)
    {
        if (entries.Count == 0)
            return [];
        using var chat = new ChatViewModel(ReadOnlyConsole.Instance, ReadOnlyConsole.Instance);
        chat.Apply(entries, restarted: false);
        var items = chat.Items.Take(chat.ReadCount).ToList();
        foreach (var prompt in items.OfType<ChatPromptItem>())
            prompt.DisableRewind();
        return items;
    }

    /// <summary>Console d'une conversation terminée : rien n'y part.</summary>
    private sealed class ReadOnlyConsole : ISessionConsole, IPermissionResponder
    {
        public static ReadOnlyConsole Instance { get; } = new();

        public Task SendTextAsync(string text, bool submit) => Task.CompletedTask;

        public void Answer(RelayPermission request, PermissionAnswer answer)
        {
        }

        public void Release(RelayPermission request)
        {
        }

        public void Pause(bool requested)
        {
        }
    }
}
