namespace HAICtor.Core.ViewModels;

/// <summary>Modèle d'un onglet qui ne travaille (relecture, surveillance) que tant que l'onglet l'affiche.</summary>
public interface IShownModel
{
    /// <summary>L'onglet affiche ce modèle.</summary>
    bool IsShown { get; set; }
}
