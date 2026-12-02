using System.Windows.Input;
using HAICtor.Core.Chat;

namespace HAICtor.Chat;

/// <summary>
/// Raccourci clavier de la dictée, actif seulement quand HAICtor a le clavier et que le chat d'une session est affiché :
/// même geste que le bouton micro. Verr. Maj ne change pas d'état : un appui simulé le rétablit au relâchement.
/// </summary>
internal sealed class DictationShortcutKey
{
    private bool _pressed;
    private ChatView? _holding;
    private bool _restoreCapsLock;
    private int _simulatedCapsLock;

    private static Key? Shortcut => Enum.TryParse<Key>(ChatDisplay.Instance.DictationShortcut, out var key) ? key : null;

    /// <summary>Touche enfoncée : vrai si c'est le raccourci, qui démarre (ou arrête) la dictée de <paramref name="chat"/>.</summary>
    public bool KeyDown(Key key, bool isRepeat, ChatView? chat)
    {
        if (IsSimulated(key))
            return true;
        if (key != Shortcut || chat is null || Keyboard.Modifiers != ModifierKeys.None)
            return false;
        if (isRepeat || _pressed)
            return true;
        _pressed = true;
        _restoreCapsLock = key == Key.CapsLock;
        if (ChatDisplay.Instance.DictationGesture == DictationGesture.Hold)
        {
            _holding = chat;
            chat.StartDictation();
        }
        else
            chat.ToggleDictation();
        return true;
    }

    /// <summary>Touche relâchée : vrai si c'est le raccourci enfoncé, qui arrête l'enregistrement en mode maintenu.</summary>
    public bool KeyUp(Key key)
    {
        if (IsSimulated(key))
            return true;
        if (!_pressed || key != Shortcut)
            return false;
        Release(simulatedHere: true);
        return true;
    }

    /// <summary>HAICtor a perdu le clavier : l'enregistrement en mode maintenu s'arrête.</summary>
    public void Release() => Release(simulatedHere: false);

    /// <param name="simulatedHere">L'appui simulé arrivera à HAICtor, qui doit l'ignorer.</param>
    private void Release(bool simulatedHere)
    {
        if (!_pressed)
            return;
        _pressed = false;
        _holding?.StopDictation();
        _holding = null;
        if (!_restoreCapsLock)
            return;
        _simulatedCapsLock = simulatedHere ? 2 : 0;
        NativeMethods.PressCapsLock();
    }

    /// <summary>Enfoncement ou relâchement de l'appui simulé sur Verr. Maj.</summary>
    private bool IsSimulated(Key key)
    {
        if (key != Key.CapsLock || _simulatedCapsLock == 0)
            return false;
        _simulatedCapsLock--;
        return true;
    }
}
