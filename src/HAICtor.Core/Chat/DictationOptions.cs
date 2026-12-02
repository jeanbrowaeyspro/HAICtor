using HAICtor.Core.Sessions;

namespace HAICtor.Core.Chat;

/// <summary>Geste du bouton micro et du raccourci de la dictée.</summary>
public enum DictationGesture
{
    /// <summary>Dictée tant que le bouton ou la touche reste enfoncé.</summary>
    Hold,

    /// <summary>Un appui démarre la dictée, le suivant l'arrête.</summary>
    Toggle,
}

/// <summary>Gestes proposés dans les réglages.</summary>
public static class DictationGestures
{
    public static IReadOnlyList<SessionChoice<DictationGesture>> Choices { get; } =
        [new(DictationGesture.Hold, "Hold down"), new(DictationGesture.Toggle, "Click to start, click to stop")];
}

/// <summary>Langues de dictée proposées : nom donné au réglage language de Claude Code, libellé.</summary>
public static class DictationLanguages
{
    public const string Default = "french";

    public static IReadOnlyList<SessionChoice<string>> Choices { get; } =
    [
        new("french", "French"), new("", "English"), new("german", "German"), new("spanish", "Spanish"),
        new("italian", "Italian"), new("portuguese", "Portuguese"), new("dutch", "Dutch"),
    ];
}

/// <summary>Touches proposées pour le raccourci de la dictée : nom de touche WPF, libellé.</summary>
public static class DictationKeys
{
    public const string Default = "CapsLock";

    public static IReadOnlyList<SessionChoice<string>> Choices { get; } =
    [
        new("CapsLock", "Caps Lock"), new("Scroll", "Scroll Lock"), new("Pause", "Pause"), new("F8", "F8"),
        new("F9", "F9"), new("F12", "F12"), new("", "None"),
    ];
}
