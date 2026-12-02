using System.Text;

namespace HAICtor.Terminal.Emulation;

/// <summary>
/// Une ligne du terminal. Les lignes de l'historique sont raccourcies (cellules vides de fin retirées) pour économiser la mémoire :
/// toute cellule au-delà de <see cref="Length"/> est vide.
/// </summary>
public sealed class TerminalLine
{
    private Cell[] _cells;

    public TerminalLine(int columns)
    {
        _cells = new Cell[columns];
    }

    private TerminalLine(Cell[] cells, bool isWrapped)
    {
        _cells = cells;
        IsWrapped = isWrapped;
    }

    /// <summary>La ligne continue sur la suivante (retour à la ligne automatique).</summary>
    public bool IsWrapped { get; set; }

    public int Length => _cells.Length;

    public Cell this[int column]
    {
        get => column < _cells.Length ? _cells[column] : default;
        set => _cells[column] = value;
    }

    internal Span<Cell> Cells => _cells;

    /// <summary>Remplit les colonnes [start, end[ avec la cellule donnée.</summary>
    public void Fill(int start, int end, Cell cell)
    {
        start = Math.Clamp(start, 0, _cells.Length);
        end = Math.Clamp(end, start, _cells.Length);
        _cells.AsSpan(start, end - start).Fill(cell);
    }

    /// <summary>Vide toute la ligne.</summary>
    public void Reset(Cell blank)
    {
        Fill(0, _cells.Length, blank);
        IsWrapped = false;
    }

    /// <summary>Change la largeur de la ligne, en conservant le début.</summary>
    public void Resize(int columns)
    {
        if (columns != _cells.Length)
        {
            Array.Resize(ref _cells, columns);
        }
    }

    /// <summary>Copie sans les cellules vides de fin, pour l'historique.</summary>
    public TerminalLine CloneTrimmed()
    {
        var length = _cells.Length;
        while (length > 0 && _cells[length - 1].IsEmpty)
        {
            length--;
        }

        return new TerminalLine(_cells.AsSpan(0, length).ToArray(), IsWrapped);
    }

    /// <summary>Texte des colonnes [start, end[ (caractères doubles comptés une fois).</summary>
    public void AppendText(StringBuilder builder, int start, int end)
    {
        for (var column = Math.Max(0, start); column < end; column++)
        {
            var cell = this[column];
            if ((cell.Flags & CellFlags.WideContinuation) != 0)
            {
                continue;
            }

            if (cell.CodePoint == 0)
            {
                builder.Append(' ');
            }
            else
            {
                builder.AppendCodePoint(cell.CodePoint);
            }
        }
    }
}
