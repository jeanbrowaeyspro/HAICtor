using System.Windows.Media;

namespace HAICtor.Theming;

/// <summary>Polices de l'interface : icônes de Windows et chasse fixe. Le XAML les prend dans CommonResources.xaml.</summary>
public static class UiFonts
{
    public static FontFamily Icon { get; } = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static FontFamily Monospace { get; } = new("Cascadia Mono, Consolas");
}
