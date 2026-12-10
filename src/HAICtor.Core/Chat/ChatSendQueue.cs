using System.Collections.ObjectModel;
using HAICtor.Core.Compaction;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Sessions;
using HAICtor.Core.Threading;
using HAICtor.Core.Transcripts;
using static HAICtor.Core.Chat.ChatViewModel;

namespace HAICtor.Core.Chat;

/// <summary>
/// File d'envoi d'un chat : bulle provisoire de chaque message envoyé, en fin de fil (<paramref name="items"/>) dans
/// l'ordre d'envoi, jusqu'à ce que Claude Code l'écrive dans le .jsonl. Chaque bulle a son délai d'attente
/// (<see cref="ReceiptDelay"/>), arrêté par <see cref="Dispose"/>.
/// </summary>
/// <param name="isRunning">L'agent travaille : un message envoyé part dans sa file d'attente.</param>
internal sealed class ChatSendQueue(ObservableCollection<ChatItem> items, ISessionConsole console, TimeProvider clock,
    Func<bool> isRunning) : IDisposable
{
    /// <summary>Avance admise de l'heure d'une ligne du .jsonl sur l'heure d'envoi du message qu'elle reprend.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(5);

    /// <summary>Attente entre deux touches envoyées à Claude Code, le temps qu'il prenne la première.</summary>
    private static readonly TimeSpan KeyDelay = TimeSpan.FromMilliseconds(150);

    private readonly List<PendingPrompt> _pending = [];

    /// <summary>Retrait en cours d'un message de la file de Claude Code (<see cref="RequeueAsync"/>).</summary>
    private Task _requeue = Task.CompletedTask;

    /// <summary>Nombre de bulles provisoires, en fin de fil.</summary>
    public int Count => _pending.Count;

    /// <summary>Messages envoyés que Claude Code n'a pas encore écrits, dans l'ordre d'envoi.</summary>
    public IEnumerable<string> Messages => _pending.Select(pending => pending.Message);

    /// <summary>État d'une bulle qui part : en file d'attente si l'agent travaille.</summary>
    public string SendStatus => isRunning() ? QueuedStatus : SendingStatus;

    /// <summary>
    /// Bulle provisoire en fin de fil. Aucune pour une commande (/, !) ni pour le texte de reprise d'un compactage :
    /// Claude Code ne les écrit pas comme un message de l'utilisateur.
    /// </summary>
    public PendingPrompt? Add(string message, string status)
    {
        var trimmed = message.TrimStart();
        if (trimmed.StartsWith('/') || trimmed.StartsWith('!') || BackgroundCompaction.IsResumePrompt(trimmed))
            return null;
        var pending = new PendingPrompt(new ChatPromptItem(clock.GetUtcNow(), message, status, OnAction, OnRemove), message);
        _pending.Add(pending);
        items.Add(pending.Item);
        return pending;
    }

    /// <summary>Bulle provisoire du message, s'il en a une.</summary>
    public PendingPrompt? Find(string message) => _pending.Find(pending => pending.Message == message);

    /// <summary>Bulle provisoire du message retirée du fil, s'il en a une.</summary>
    public void Remove(string message)
    {
        if (_pending.FindIndex(pending => pending.Message == message) is var index and >= 0)
            RemoveAt(index);
    }

    /// <summary>Toutes les bulles provisoires quittent le fil : Claude Code n'écrira plus ces messages.</summary>
    public void Clear()
    {
        while (_pending.Count > 0)
            RemoveAt(0);
    }

    /// <summary>Bulles remises en fin de fil, après qu'il a été vidé pour être relu depuis le début.</summary>
    public void AppendItems()
    {
        foreach (var pending in _pending)
            items.Add(pending.Item);
    }

    private void RemoveAt(int index)
    {
        _pending[index].Deadline?.Dispose();
        items.Remove(_pending[index].Item);
        _pending.RemoveAt(index);
    }

    /// <summary>
    /// Première bulle provisoire du texte d'une ligne du .jsonl, envoyée avant la ligne (à la relecture complète, un
    /// message identique plus ancien ne la prend pas), parmi celles que <paramref name="match"/> retient. Le texte lu a
    /// pu être encadré de balises &lt;pasted_content&gt;, changer de sauts de ligne ou d'espaces, ou être coupé
    /// (<see cref="TranscriptEntries.Shorten"/>). Il peut aussi finir par le message : renvoyé à la suite d'un texte
    /// resté dans la saisie de Claude Code, il part avec lui. -1 si aucune.
    /// </summary>
    private int FindPending(TranscriptEntry entry, Func<PendingPrompt, bool>? match = null)
    {
        var shortened = entry.Text.EndsWith(TranscriptEntries.ShortenedSuffix, StringComparison.Ordinal);
        var key = Key(shortened ? entry.Text[..^TranscriptEntries.ShortenedSuffix.Length] : entry.Text);
        return _pending.FindIndex(pending => entry.Time >= pending.Item.Time - ClockTolerance
            && (shortened ? pending.Key.StartsWith(key, StringComparison.Ordinal) : Ends(key, pending.Key))
            && match?.Invoke(pending) != false);
    }

    /// <summary><paramref name="key"/> est <paramref name="message"/>, ou finit par lui après une espace.</summary>
    private static bool Ends(string key, string message) =>
        key == message || (key.EndsWith(message, StringComparison.Ordinal) && key[^(message.Length + 1)] == ' ');

    /// <summary>Message lu dans le .jsonl : sa bulle provisoire quitte le fil.</summary>
    public void Confirm(TranscriptEntry entry)
    {
        if (FindPending(entry) is var index and >= 0)
            RemoveAt(index);
    }

    /// <summary>
    /// Message pris dans la file d'attente de Claude Code, ou qui en sort sans partir : remis dans sa saisie (Échap,
    /// flèche haut), la bulle n'attend plus que sa croix ; abandonné, elle propose de le renvoyer.
    /// </summary>
    public void ApplyQueue(TranscriptEntry entry)
    {
        var enqueued = entry.Title == TranscriptEntries.EnqueuedOperation;
        if (FindPending(entry, pending => pending.InQueue != enqueued) is not (var index and >= 0))
            return;
        var pending = _pending[index];
        pending.InQueue = enqueued;
        if (enqueued)
            pending.ShowQueued();
        else if (entry.Title == TranscriptEntries.ReturnedOperation)
            pending.Show(ReturnedStatus, removable: true);
        else
            pending.ShowNotSent();
    }

    /// <summary>Texte comparable d'un message : sans balises de collage, espaces et sauts de ligne réduits à une espace.</summary>
    private static string Key(string message) => ChatMessage.SingleLine(TranscriptEntries.Unpasted(message));

    /// <summary>
    /// Bulle provisoire d'un message envoyé : <see cref="InQueue"/> tant que Claude Code le garde dans sa file
    /// d'attente ; <see cref="Deadline"/> réveille la bulle qui attend trop (<see cref="ReceiptDelay"/>).
    /// </summary>
    public sealed class PendingPrompt(ChatPromptItem item, string message)
    {
        public ChatPromptItem Item { get; } = item;

        public string Message { get; } = message;

        public string Key { get; } = ChatSendQueue.Key(message);

        public bool InQueue { get; set; }

        public ITimer? Deadline { get; set; }

        /// <summary>État de la bulle, son bouton et sa croix ; le délai d'attente s'arrête.</summary>
        public void Show(string status, string? action = null, bool removable = false)
        {
            Deadline?.Dispose();
            Deadline = null;
            Item.Status = status;
            Item.Action = action;
            Item.CanRemove = removable;
        }

        /// <summary>En file d'attente de Claude Code : bouton "Envoyer maintenant" et croix.</summary>
        public void ShowQueued() => Show(QueuedStatus, SendNowAction, removable: true);

        /// <summary>Message que Claude Code n'a pas : bouton "Renvoyer" et croix.</summary>
        public void ShowNotSent() => Show(NotSentStatus, SendAgainAction, removable: true);
    }

    /// <summary>
    /// Bouton d'une bulle provisoire. En file d'attente : Échap interrompt Claude, qui enchaîne aussitôt sur la file
    /// (le message n'est pas retapé, il n'y a donc pas de doublon). Non reçu ou abandonné : le message repart.
    /// </summary>
    private void OnAction(ChatPromptItem item)
    {
        if (PendingOf(item) is not (var index and >= 0))
            return;
        var pending = _pending[index];
        if (!pending.InQueue)
        {
            SubmitAsync(pending.Message, pending).Forget();
            return;
        }
        Await(pending, SendingStatus);
        console.SendTextAsync(Escape, submit: false).Forget();
    }

    /// <summary>
    /// Croix d'une bulle provisoire : la bulle quitte le fil. Message dans la file de Claude Code : il en est retiré
    /// (<see cref="RequeueAsync"/>), sauf pendant le retrait d'un autre.
    /// </summary>
    private void OnRemove(ChatPromptItem item)
    {
        if (PendingOf(item) is not (var index and >= 0))
            return;
        var pending = _pending[index];
        if (pending.InQueue && !_requeue.IsCompleted)
            return;
        RemoveAt(index);
        if (!pending.InQueue)
            return;
        var others = _pending.Where(other => other.InQueue).ToList();
        foreach (var other in others)
        {
            other.InQueue = false;
            other.Show(SendingStatus);
        }
        _requeue = RequeueAsync(others);
    }

    /// <summary>
    /// Message retiré de la file de Claude Code, qui n'en retire pas un seul : la flèche haut lui fait rendre toute sa
    /// file à la saisie, Ctrl+L la vide, puis les autres messages de la file repartent dans l'ordre.
    /// </summary>
    private async Task RequeueAsync(List<PendingPrompt> others)
    {
        await console.SendTextAsync(TerminalKeys.Up, submit: false);
        await Task.Delay(KeyDelay, clock);
        await console.SendTextAsync(MessageRewind.ClearInput, submit: false);
        foreach (var other in others.Where(_pending.Contains))
            await SubmitAsync(other.Message, other);
    }

    private int PendingOf(ChatPromptItem item) => _pending.FindIndex(pending => pending.Item == item);

    /// <summary>Message tapé dans Claude Code puis validé ; sa bulle provisoire attend qu'il l'écrive (<see cref="Await"/>).</summary>
    public async Task SubmitAsync(string text, PendingPrompt? pending)
    {
        if (pending is not null)
            Await(pending, SendStatus);
        await console.SendTextAsync(text, submit: true);
    }

    /// <summary>
    /// Bulle affichée sous <paramref name="status"/> en attendant que Claude Code écrive le message
    /// (<see cref="ReceiptDelay"/>). Rien de lu : la bulle propose de le renvoyer ; toujours en file : de l'envoyer tout
    /// de suite.
    /// </summary>
    private void Await(PendingPrompt pending, string status)
    {
        pending.Show(status);
        pending.Deadline = clock.CreateUiTimer(() => Expire(pending), ReceiptDelay, Timeout.InfiniteTimeSpan);
    }

    private void Expire(PendingPrompt pending)
    {
        if (!_pending.Contains(pending) || pending.Deadline is null)
            return;
        if (pending.InQueue)
            pending.ShowQueued();
        else
            pending.ShowNotSent();
    }

    /// <summary>Délais d'attente arrêtés : les bulles restent telles quelles.</summary>
    public void Dispose()
    {
        foreach (var pending in _pending)
        {
            pending.Deadline?.Dispose();
            pending.Deadline = null;
        }
    }
}
