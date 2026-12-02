using System.Globalization;
using System.Windows.Controls;
using System.Windows.Markup;

namespace HAICtor.Theming;

/// <summary>
/// Icône de la police d'icônes (Segoe Fluent Icons) par son code hexadécimal : Icon="{theming:Glyph E713}".
/// Un nouvel élément à chaque usage, la couleur suit celle du texte de l'élément qui l'affiche.
/// </summary>
[MarkupExtensionReturnType(typeof(TextBlock))]
public sealed class GlyphExtension : MarkupExtension
{
    public GlyphExtension(string code) => Code = code;

    [ConstructorArgument("code")]
    public string Code { get; set; }

    public double Size { get; set; } = 14;

    public override object ProvideValue(IServiceProvider serviceProvider) => new TextBlock
    {
        FontFamily = UiFonts.Icon,
        FontSize = Size,
        Text = char.ConvertFromUtf32(int.Parse(Code, NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
    };
}
