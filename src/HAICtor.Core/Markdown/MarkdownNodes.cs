namespace HAICtor.Core.Markdown;

/// <summary>Bloc d'un texte Markdown (titre, paragraphe, code, liste, citation, trait, tableau).</summary>
public abstract record MarkdownBlock;

/// <summary>Bloc du premier niveau et ses lignes dans le texte, de 0, la dernière comprise.</summary>
public sealed record MarkdownSpan(MarkdownBlock Block, int FirstLine, int LastLine);

public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

/// <summary>Bloc de code entre ``` ; <see cref="Language"/> vide si non précisé.</summary>
public sealed record MarkdownCodeBlock(string Language, string Code) : MarkdownBlock;

/// <summary>Liste à puces ou numérotée ; <see cref="Start"/> est le premier numéro d'une liste numérotée.</summary>
public sealed record MarkdownList(bool Ordered, int Start, IReadOnlyList<MarkdownListItem> Items) : MarkdownBlock;

public sealed record MarkdownListItem(IReadOnlyList<MarkdownBlock> Blocks);

public sealed record MarkdownQuote(IReadOnlyList<MarkdownBlock> Blocks) : MarkdownBlock;

public sealed record MarkdownRule : MarkdownBlock;

public enum MarkdownAlignment
{
    Left,
    Center,
    Right,
}

/// <summary>Tableau : ligne d'en-tête, alignement de chaque colonne et lignes ; une cellule est une suite d'éléments en ligne.</summary>
public sealed record MarkdownTable(
    IReadOnlyList<IReadOnlyList<MarkdownInline>> Header,
    IReadOnlyList<MarkdownAlignment> Alignments,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows) : MarkdownBlock;

/// <summary>Élément en ligne d'un bloc (texte, code, mise en forme, lien, saut de ligne).</summary>
public abstract record MarkdownInline;

public sealed record MarkdownText(string Text) : MarkdownInline;

public sealed record MarkdownCode(string Code) : MarkdownInline;

public enum MarkdownStyle
{
    Italic,
    Bold,
    Strikethrough,
}

public sealed record MarkdownStyled(MarkdownStyle Style, IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record MarkdownLink(string Url, IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

/// <summary>Image ![texte](adresse) : texte de remplacement lu comme du Markdown, montré quand l'image ne l'est pas.</summary>
public sealed record MarkdownImage(string Url, IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record MarkdownLineBreak : MarkdownInline;
