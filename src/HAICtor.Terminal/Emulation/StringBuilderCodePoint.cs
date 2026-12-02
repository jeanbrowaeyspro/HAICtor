using System.Text;

namespace HAICtor.Terminal.Emulation;

internal static class StringBuilderCodePoint
{
    /// <summary>Ajoute un point de code : un seul caractère hors plans supplémentaires, sans chaîne intermédiaire.</summary>
    public static StringBuilder AppendCodePoint(this StringBuilder builder, int codePoint) =>
        codePoint <= char.MaxValue ? builder.Append((char)codePoint) : builder.Append(char.ConvertFromUtf32(codePoint));
}
