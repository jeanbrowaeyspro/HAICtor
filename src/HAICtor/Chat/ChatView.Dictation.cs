using System.Windows;
using System.Windows.Input;
using HAICtor.Core.Chat;

namespace HAICtor.Chat;

/// <summary>Bouton micro de la saisie : dictée de Claude Code, au geste choisi dans les réglages.</summary>
public partial class ChatView
{
    private ChatDictation? _watchedDictation;

    private ChatDictation? Dictation => (DataContext as ChatViewModel)?.Dictation;

    private static bool Holds => ChatDisplay.Instance.DictationGesture == DictationGesture.Hold;

    /// <summary>Démarre la dictée, le texte dicté s'insérant au curseur de la saisie.</summary>
    internal void StartDictation() => Dictation?.Start(InputBox.CaretIndex);

    /// <summary>Arrête l'enregistrement : le texte final est attendu.</summary>
    internal void StopDictation() => Dictation?.Stop();

    /// <summary>Démarre ou arrête la dictée (geste "clic / clic").</summary>
    internal void ToggleDictation() => Dictation?.Toggle(InputBox.CaretIndex);

    private void OnMicDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!Holds)
        {
            ToggleDictation();
            return;
        }
        StartDictation();
        MicButton.CaptureMouse();
    }

    private void OnMicUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (MicButton.IsMouseCaptured)
            MicButton.ReleaseMouseCapture();
    }

    /// <summary>Bouton relâché, ou souris capturée ailleurs (fenêtre quittée) : fin de l'enregistrement.</summary>
    private void OnMicCaptureLost(object sender, MouseEventArgs e)
    {
        if (Holds)
            StopDictation();
    }

    private void OnDictationContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_watchedDictation is not null)
            _watchedDictation.Finished -= OnDictationFinished;
        _watchedDictation = Dictation;
        if (_watchedDictation is not null)
            _watchedDictation.Finished += OnDictationFinished;
    }

    /// <summary>Dictée terminée : curseur à la fin du passage dicté, saisie de nouveau modifiable.</summary>
    private void OnDictationFinished(int caret)
    {
        InputBox.Focus();
        InputBox.CaretIndex = Math.Min(caret, InputBox.Text.Length);
    }
}
