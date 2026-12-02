namespace HAICtor.Core.Model;

/// <summary>Résumé du dernier tour d'une session : ce qu'il a fait et ce qui reste à faire ou attend l'utilisateur.</summary>
public sealed record TurnSummary(string Done, string Left);
