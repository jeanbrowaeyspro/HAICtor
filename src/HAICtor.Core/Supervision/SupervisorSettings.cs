namespace HAICtor.Core.Supervision;

/// <summary>Réglages du superviseur vocal, relus à chaque usage : un changement s'applique tout de suite.</summary>
/// <param name="Model">Modèle qui traite les demandes, vide pour le plus petit de Codex.</param>
/// <param name="VoiceModel">Modèle de la voix, vide pour celui de Codex.</param>
/// <param name="IdleLimit">Silence après lequel la conversation se ferme, zéro pour jamais.</param>
public sealed record SupervisorSettings(bool Enabled, SupervisorActionLevel Action, SupervisorInterruptLevel Interrupt, string Model,
    string VoiceModel, TimeSpan IdleLimit);
