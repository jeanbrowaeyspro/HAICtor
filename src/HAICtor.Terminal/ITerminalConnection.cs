namespace HAICtor.Terminal;

/// <summary>
/// Liaison entre le contrôle de terminal et le processus qu'il affiche.
/// </summary>
public interface ITerminalConnection
{
    /// <summary>Texte produit par le processus (séquences VT comprises), levé sur un thread de lecture.</summary>
    event Action<string>? OutputReceived;

    /// <summary>Envoie au processus du texte ou des séquences de touches.</summary>
    void Write(string text);

    /// <summary>Change la taille du terminal, en colonnes et lignes.</summary>
    void Resize(int columns, int rows);
}
