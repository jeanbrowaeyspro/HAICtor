using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HAICtor.Core.Chat;

namespace HAICtor.Chat;

/// <summary>
/// Clavier du champ de réponse libre d'une question de carte (<see cref="ChatQuestionItem"/>), dans le fil comme au
/// tableau de bord : Entrée envoie la carte, ou passe au champ de la prochaine question sans réponse
/// (<see cref="ChatQuestionItem.Advance"/>) ; Maj+Entrée et Alt+Entrée passent à la ligne, comme dans la saisie du chat.
/// Une réponse suggérée est sélectionnée à l'arrivée dans le champ.
/// </summary>
public static class QuestionAnswerField
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(QuestionAnswerField), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Nom du champ dans le modèle d'une question.</summary>
    private const string FieldName = "Other";

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBox box)
            return;
        box.PreviewKeyDown -= OnKeyDown;
        box.GotKeyboardFocus -= OnFocus;
        if ((bool)e.NewValue)
        {
            box.PreviewKeyDown += OnKeyDown;
            box.GotKeyboardFocus += OnFocus;
        }
    }

    /// <summary>Réponse suggérée pas encore retouchée : sélectionnée, remplacée à la première frappe.</summary>
    private static void OnFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.DataContext is ChatQuestion { IsOtherTextSuggested: true })
            box.Dispatcher.BeginInvoke(box.SelectAll);
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        if (ChatView.BreaksLine(e.Key, e.SystemKey, Keyboard.Modifiers))
        {
            e.Handled = true;
            ChatView.InsertNewLine(box);
        }
        else if (ChatView.Sends(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            if (box.DataContext is ChatQuestion question && Card(box) is var (questions, card) && card.Advance(question) is { } next)
                Focus(questions, next);
        }
    }

    /// <summary>Liste des questions de la carte qui contient le champ, et la carte.</summary>
    private static (ItemsControl, ChatQuestionItem)? Card(DependencyObject field)
    {
        for (var element = VisualTreeHelper.GetParent(field); element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is ItemsControl { DataContext: ChatQuestionItem card } questions)
                return (questions, card);
        return null;
    }

    /// <summary>Curseur dans le champ de réponse libre de <paramref name="question"/>, amené à l'écran.</summary>
    private static void Focus(ItemsControl questions, ChatQuestion question)
    {
        if (questions.ItemContainerGenerator.ContainerFromItem(question) is not ContentPresenter container
            || container.ContentTemplate?.FindName(FieldName, container) is not TextBox field)
            return;
        field.Focus();
        field.BringIntoView();
    }
}
