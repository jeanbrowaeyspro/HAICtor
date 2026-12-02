using System.ComponentModel;
using System.Globalization;

namespace HAICtor.Core.Localization;

public enum LanguageChoice
{
    System,
    English,
    French,
}

/// <summary>
/// Traduction de l'interface : le texte anglais sert de clé, le catalogue français est à part
/// (<see cref="FrenchCatalog"/>). Un changement de langue rafraîchit toutes les liaisons sur l'indexeur.
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    public static Localizer Instance { get; } = new();

    private IReadOnlyDictionary<string, string>? _catalog;

    public event PropertyChangedEventHandler? PropertyChanged;

    public LanguageChoice Choice { get; private set; } = LanguageChoice.System;

    public bool IsFrench => _catalog is not null;

    /// <summary>Augmente à chaque changement de langue : les liaisons de l'interface s'y abonnent.</summary>
    public int Revision { get; private set; }

    public string this[string key] => _catalog is not null && _catalog.TryGetValue(key, out var text) ? text : key;

    /// <summary>Texte traduit, avec des paramètres {0}, {1}... éventuels.</summary>
    public string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, this[key], args);

    public void SetLanguage(LanguageChoice choice, CultureInfo? systemCulture = null)
    {
        Choice = choice;
        var french = choice switch
        {
            LanguageChoice.French => true,
            LanguageChoice.English => false,
            _ => (systemCulture ?? CultureInfo.InstalledUICulture).TwoLetterISOLanguageName == "fr",
        };
        _catalog = french ? FrenchCatalog.Texts : null;
        Revision++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Revision)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFrench)));
    }
}
