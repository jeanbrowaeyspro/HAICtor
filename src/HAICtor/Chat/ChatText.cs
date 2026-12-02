namespace HAICtor.Chat;

/// <summary>
/// Tailles du texte du fil du chat, toutes tirées de <see cref="Size"/> : messages de l'utilisateur, réponses de
/// Claude (listes, code en ligne, blocs de code), lignes de Claude Code.
/// </summary>
public static class ChatText
{
    /// <summary>Taille de base du texte du chat.</summary>
    public const double Size = 16;

    /// <summary>Interligne du texte, en proportion de sa taille.</summary>
    public const double LineSpacing = 1.5;

    /// <summary>Interligne du code, en proportion de sa taille.</summary>
    public const double CodeLineSpacing = 1.35;

    /// <summary>Taille du code en proportion du texte qui l'entoure.</summary>
    public const double CodeScale = 0.9;

    public const double LineHeight = Size * LineSpacing;

    /// <summary>Hauteur d'un résumé replié : deux lignes de texte.</summary>
    public const double SummaryPreviewHeight = 2 * LineHeight;

    public const double CodeSize = Size * CodeScale;

    public const double CodeLineHeight = CodeSize * CodeLineSpacing;

    /// <summary>Texte discret du fil (renvoi vers les commandes).</summary>
    public const double SmallSize = Size * 0.8;
}
