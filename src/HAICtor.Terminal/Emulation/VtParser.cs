using System.Text;

namespace HAICtor.Terminal.Emulation;

/// <summary>Actions produites par l'analyseur de séquences VT.</summary>
internal interface IVtHandler
{
    void Print(int codePoint);

    void Execute(char control);

    void EscDispatch(char final, char intermediate);

    void CsiDispatch(char final, char privateMarker, char intermediate, VtParams parameters);

    void OscDispatch(string data);
}

/// <summary>Paramètres d'une séquence CSI. Valeur absente : -1. Un paramètre précédé de ':' est un sous-paramètre.</summary>
internal sealed class VtParams
{
    private const int Max = 32;
    private const int MaxValue = 65535;
    private readonly int[] _values = new int[Max];
    private readonly bool[] _sub = new bool[Max];

    public int Count { get; private set; }

    public int Get(int index, int defaultValue) => index < Count && _values[index] >= 0 ? _values[index] : defaultValue;

    /// <summary>Paramètre de répétition ou de déplacement : 0 ou absent vaut 1.</summary>
    public int GetCount(int index) => Math.Max(1, Get(index, 1));

    public bool IsSub(int index) => index < Count && _sub[index];

    internal void Clear() => Count = 0;

    internal void AddDigit(int digit)
    {
        if (Count == 0)
        {
            Start(false);
        }

        ref var value = ref _values[Count - 1];
        value = Math.Min(MaxValue, (Math.Max(value, 0) * 10) + digit);
    }

    internal void Separate(bool sub)
    {
        if (Count == 0)
        {
            Start(false);
        }

        Start(sub);
    }

    private void Start(bool sub)
    {
        if (Count == Max)
        {
            return;
        }

        _values[Count] = -1;
        _sub[Count] = sub;
        Count++;
    }
}

/// <summary>
/// Analyseur de flux VT / ANSI (machine d'états de type DEC) : texte, caractères de contrôle, ESC, CSI, OSC.
/// Les chaînes DCS, SOS, PM et APC sont ignorées.
/// </summary>
internal sealed class VtParser(IVtHandler handler)
{
    private const int MaxOscLength = 8192;

    private readonly VtParams _params = new();
    private readonly StringBuilder _osc = new();
    private State _state = State.Ground;
    private char _privateMarker;
    private char _intermediate;
    private char _highSurrogate;

    private enum State
    {
        Ground,
        Escape,
        EscapeIntermediate,
        Csi,
        CsiIgnore,
        Osc,
        IgnoreString,
    }

    public void Feed(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (_highSurrogate != 0)
            {
                var high = _highSurrogate;
                _highSurrogate = '\0';
                if (char.IsLowSurrogate(c))
                {
                    Process(char.ConvertToUtf32(high, c));
                    continue;
                }

                Process(0xFFFD);
            }

            if (char.IsHighSurrogate(c))
            {
                _highSurrogate = c;
            }
            else
            {
                Process(c);
            }
        }
    }

    private void Process(int c)
    {
        if (c is 0x18 or 0x1A)
        {
            _state = State.Ground;
            return;
        }

        if (c == 0x1B)
        {
            if (_state == State.Osc)
            {
                DispatchOsc();
            }

            _intermediate = '\0';
            _state = State.Escape;
            return;
        }

        switch (_state)
        {
            case State.Ground:
                if (c < 0x20)
                {
                    handler.Execute((char)c);
                }
                else if (c != 0x7F)
                {
                    handler.Print(c);
                }

                break;

            case State.Escape:
                ProcessEscape(c);
                break;

            case State.EscapeIntermediate:
                if (c < 0x20)
                {
                    handler.Execute((char)c);
                }
                else if (c <= 0x2F)
                {
                    _intermediate = (char)c;
                }
                else if (c <= 0x7E)
                {
                    handler.EscDispatch((char)c, _intermediate);
                    _state = State.Ground;
                }

                break;

            case State.Csi:
                ProcessCsi(c);
                break;

            case State.CsiIgnore:
                if (c < 0x20)
                {
                    handler.Execute((char)c);
                }
                else if (c is >= 0x40 and <= 0x7E)
                {
                    _state = State.Ground;
                }

                break;

            case State.Osc:
                if (c == 0x07)
                {
                    DispatchOsc();
                    _state = State.Ground;
                }
                else if (c >= 0x20 && _osc.Length < MaxOscLength)
                {
                    _osc.AppendCodePoint(c);
                }

                break;

            case State.IgnoreString:
                break;
        }
    }

    private void ProcessEscape(int c)
    {
        if (c < 0x20)
        {
            handler.Execute((char)c);
        }
        else if (c <= 0x2F)
        {
            _intermediate = (char)c;
            _state = State.EscapeIntermediate;
        }
        else if (c == '[')
        {
            _params.Clear();
            _privateMarker = '\0';
            _intermediate = '\0';
            _state = State.Csi;
        }
        else if (c == ']')
        {
            _osc.Clear();
            _state = State.Osc;
        }
        else if (c is 'P' or 'X' or '^' or '_')
        {
            _state = State.IgnoreString;
        }
        else if (c <= 0x7E)
        {
            handler.EscDispatch((char)c, '\0');
            _state = State.Ground;
        }
        else
        {
            _state = State.Ground;
        }
    }

    private void ProcessCsi(int c)
    {
        if (c < 0x20)
        {
            handler.Execute((char)c);
        }
        else if (c is >= '0' and <= '9')
        {
            _params.AddDigit(c - '0');
        }
        else if (c is ';' or ':')
        {
            _params.Separate(c == ':');
        }
        else if (c is >= 0x3C and <= 0x3F)
        {
            if (_params.Count == 0 && _privateMarker == '\0' && _intermediate == '\0')
            {
                _privateMarker = (char)c;
            }
            else
            {
                _state = State.CsiIgnore;
            }
        }
        else if (c <= 0x2F)
        {
            _intermediate = (char)c;
        }
        else if (c <= 0x7E)
        {
            handler.CsiDispatch((char)c, _privateMarker, _intermediate, _params);
            _state = State.Ground;
        }
    }

    private void DispatchOsc()
    {
        handler.OscDispatch(_osc.ToString());
        _osc.Clear();
    }
}
