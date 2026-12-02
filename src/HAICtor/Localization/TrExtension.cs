using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using HAICtor.Core.Localization;

namespace HAICtor.Localization;

/// <summary>
/// Texte traduit dans un XAML : {l:Tr 'New folder'}. Liaison sur la révision du traducteur,
/// donc mise à jour immédiate quand la langue change. La clé peut contenir tout caractère.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding(nameof(Localizer.Revision))
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay,
            Converter = TranslateConverter.Instance,
            ConverterParameter = Key,
        };
        return binding.ProvideValue(serviceProvider);
    }
}

/// <summary>
/// Texte traduit dont la clé vient des données : {l:TrData Status} lit la propriété Status du contexte de données
/// et la traduit, avec la même mise à jour au changement de langue que <see cref="TrExtension"/>.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrDataExtension : MarkupExtension
{
    public TrDataExtension(string path) => Path = path;

    [ConstructorArgument("path")]
    public string Path { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Converter = TranslateConverter.Instance };
        binding.Bindings.Add(new Binding(Path));
        binding.Bindings.Add(new Binding(nameof(Localizer.Revision)) { Source = Localizer.Instance });
        return binding.ProvideValue(serviceProvider);
    }
}

/// <summary>
/// Traduit une clé : en paramètre d'une liaison sur <see cref="Localizer.Revision"/> (<see cref="TrExtension"/>),
/// ou en première valeur d'une liaison multiple dont une autre valeur est la révision (clé venue des données).
/// </summary>
public sealed class TranslateConverter : IValueConverter, IMultiValueConverter
{
    public static readonly TranslateConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Localizer.Instance[(string)parameter];

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length > 0 && values[0] is string key ? Localizer.Instance[key] : DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
