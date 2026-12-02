namespace HAICtor.Terminal.Emulation;

/// <summary>Historique des lignes sorties de l'écran, à capacité fixe (les plus anciennes sont oubliées).</summary>
internal sealed class ScrollbackBuffer(int capacity)
{
    private readonly TerminalLine?[] _lines = new TerminalLine?[Math.Max(1, capacity)];
    private int _start;

    public int Count { get; private set; }

    /// <summary>Nombre total de lignes oubliées depuis le début, pour garder des positions stables.</summary>
    public long DroppedCount { get; private set; }

    public TerminalLine this[int index] => _lines[(_start + index) % _lines.Length]!;

    public void Add(TerminalLine line)
    {
        if (Count < _lines.Length)
        {
            _lines[(_start + Count) % _lines.Length] = line;
            Count++;
            return;
        }

        _lines[_start] = line;
        _start = (_start + 1) % _lines.Length;
        DroppedCount++;
    }

    public void Clear()
    {
        Array.Clear(_lines);
        DroppedCount += Count;
        _start = 0;
        Count = 0;
    }
}
