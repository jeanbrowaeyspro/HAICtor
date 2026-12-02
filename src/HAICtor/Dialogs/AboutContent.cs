using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Localization;

namespace HAICtor.Dialogs;

/// <summary>Contenu de la fenêtre À propos : seul endroit où paraît le nom complet de l'application.</summary>
public static class AboutContent
{
    public const string FullName = "Home Artificial Intelligence Cockpit";

    private const int IconSize = 64;
    private static readonly Uri IconUri = new("pack://application:,,,/HAICtor;component/Ressources/HAICtor.ico");

    public static string Version
    {
        get
        {
            var assembly = typeof(AboutContent).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return (informational ?? assembly.GetName().Version?.ToString() ?? "").Split('+')[0];
        }
    }

    /// <summary>Image de l'icône de HAICtor, à la taille la plus proche de 64 px parmi celles du .ico.</summary>
    public static ImageSource LoadIcon()
    {
        var decoder = new IconBitmapDecoder(IconUri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return decoder.Frames.OrderBy(f => Math.Abs(f.PixelWidth - IconSize)).First();
    }

    public static StackPanel CreatePanel()
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "HAICtor", FontSize = 28, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = FullName, FontSize = 15, Margin = new Thickness(0, 2, 0, 0) });
        // Le "tor" de HAICtor.
        text.Children.Add(new TextBlock { Text = Localizer.Instance["(very rigorously organized)"], FontSize = 15, Margin = new Thickness(0, 0, 0, 12) });
        var version = new TextBlock { Text = Localizer.Instance.Format("Version {0}", Version) };
        version.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
        text.Children.Add(version);
        if (ClaudeCodeVersion.Shared.Installed is { } claudeCode)
        {
            var claude = new TextBlock { Text = Localizer.Instance.Format("Claude Code {0}", claudeCode), TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
            if (ClaudeCodeVersion.Shared.IsNewerThanValidated)
                claude.Text += "\n" + Localizer.Instance.Format("Newer than the version validated for HAICtor ({0})", ClaudeCodeFormat.ValidatedVersion);
            claude.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
            text.Children.Add(claude);
        }

        var panel = new StackPanel { Orientation = Orientation.Horizontal, MinWidth = 320 };
        panel.Children.Add(new Image
        {
            Source = LoadIcon(),
            Width = IconSize,
            Height = IconSize,
            Margin = new Thickness(0, 0, 20, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(text);
        return panel;
    }

    public static HaictorDialog CreateDialog() =>
        new(Localizer.Instance["About HAICtor"], CreatePanel(), [DialogButton.Ok]);
}
