using System.Windows.Input;
using HAICtor.Core.Chat.Input;

namespace HAICtor.Chat;

/// <summary>Touches du clavier traitées par les aides de la saisie (<see cref="ChatInput"/>).</summary>
internal static class ChatInputKeys
{
    /// <summary>Touche de la saisie correspondant à l'appui, null pour une touche laissée à la zone de texte.</summary>
    public static InputKey? From(Key key, ModifierKeys modifiers) => (key, modifiers) switch
    {
        (Key.Up, ModifierKeys.None) => InputKey.Up,
        (Key.Down, ModifierKeys.None) => InputKey.Down,
        (Key.Enter, ModifierKeys.None) => InputKey.Enter,
        (Key.Tab, ModifierKeys.None) => InputKey.Tab,
        (Key.Tab, ModifierKeys.Shift) => InputKey.ShiftTab,
        (Key.Escape, ModifierKeys.None) => InputKey.Escape,
        (Key.Escape, ModifierKeys.Shift) => InputKey.ShiftEscape,
        (Key.R, ModifierKeys.Control) => InputKey.Search,
        _ => null,
    };
}
