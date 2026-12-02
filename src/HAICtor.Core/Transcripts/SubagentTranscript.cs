using System.Text.Json;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Échange d'un sous-agent reconstitué ligne à ligne à partir de son fichier
/// (&lt;id session&gt;\subagents\agent-&lt;id&gt;.jsonl) : consigne, textes, outils et résultat final.
/// Les lignes sont découpées par <see cref="TranscriptEntries"/> ; un résultat d'outil reçoit le nom de son outil.
/// </summary>
public sealed class SubagentTranscript
{
    /// <summary>Longueur affichée au plus pour un élément : les gros résultats d'outils (fichiers lus) sont coupés.</summary>
    public const int MaxTextLength = TranscriptEntries.MaxTextLength;

    /// <summary>Outil par lequel un sous-agent rend son compte rendu, à la place d'un dernier texte.</summary>
    private const string HandbackTool = "SubagentHandback";

    private readonly List<TranscriptEntry> _entries = [];
    private readonly Dictionary<string, string> _toolNames = [];
    private string? _lastText;
    private string? _handback;

    public IReadOnlyList<TranscriptEntry> Entries => _entries;

    /// <summary>Compte rendu rendu par le sous-agent, sinon son dernier texte ; null tant qu'il n'a rien écrit.</summary>
    public string? Result => _handback ?? _lastText;

    /// <summary>Repart de zéro (fichier réécrit).</summary>
    public void Reset()
    {
        _entries.Clear();
        _toolNames.Clear();
        _lastText = null;
        _handback = null;
    }

    /// <summary>Prend en compte une ligne ; rend le nombre d'éléments ajoutés.</summary>
    public int Apply(string line)
    {
        var before = _entries.Count;
        foreach (var entry in TranscriptEntries.Parse(line))
        {
            switch (entry.Kind)
            {
                case TranscriptEntryKind.Thinking:
                    continue;
                case TranscriptEntryKind.Text:
                    _lastText = entry.Text;
                    break;
                case TranscriptEntryKind.ToolUse:
                    if (entry.ToolUseId is { } id && entry.Title is { } name)
                        _toolNames[id] = name;
                    if (entry.Title == HandbackTool && Report(entry.Input) is { } report)
                        _handback = report;
                    break;
                case TranscriptEntryKind.ToolResult or TranscriptEntryKind.ToolError when entry.ToolUseId is { } resultId:
                    _entries.Add(entry with { Title = _toolNames.GetValueOrDefault(resultId) });
                    continue;
            }
            _entries.Add(entry);
        }
        return _entries.Count - before;
    }

    /// <summary>Compte rendu passé à l'outil de remise (paramètre message), complet.</summary>
    private static string? Report(string? input)
    {
        if (input is null)
            return null;
        using var document = TryParse(input);
        return document is null ? null : Text(document.RootElement, "message");
    }
}
