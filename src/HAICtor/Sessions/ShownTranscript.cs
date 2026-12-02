using HAICtor.Core.Transcripts;

namespace HAICtor.Sessions;

/// <summary>État lu dans le fichier .jsonl de la session affichée (null tant qu'il n'est pas lu), et chemin de ce fichier.</summary>
internal sealed record ShownTranscript(TranscriptSnapshot? Snapshot, string? Path)
{
    /// <summary>Fichier suivi par une session active, null pour une session qui ne tourne pas.</summary>
    public static ShownTranscript? Of(ActiveSession? active) =>
        active is null ? null : new ShownTranscript(active.LastTranscript, active.Transcript?.TranscriptPath);
}
