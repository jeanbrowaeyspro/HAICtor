using System.Windows.Input;
using HAICtor.Core.Activity;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Carte d'un menu du terminal sans autre carte dans le chat (confiance du dossier, /model, autorisation posée dans le
/// terminal...) : texte de l'écran et un bouton par choix, celui du pointeur mis en avant. Choix à cocher : un clic
/// coche ou décoche dans la carte, le bouton de validation les donne au terminal.
/// </summary>
public sealed class ChatMenuItem : ObservableObject
{
    private bool _isBusy;
    private int _pointer;

    /// <param name="choose">Choix cliqué : rang à partir de 0, réponse libre tapée (null pour un choix simple).</param>
    /// <param name="validate">Choix à cocher validés : cochés ou non, dans l'ordre.</param>
    public ChatMenuItem(TerminalMenu menu, Action<int, string?> choose, Action<IReadOnlyList<bool>> validate, Action cancel,
        Action answerInTerminal)
    {
        Menu = menu;
        var checks = menu.CheckList;
        Options = menu.OptionList.Select((label, index) => new ChatMenuOption(label, text => Run(() => choose(index, text)),
            menu.IsMultiSelect ? checks[index] : null)).ToList();
        foreach (var option in Options.Where(option => option.IsTextEntry))
            option.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ChatMenuOption.HasText))
                    Focus(_pointer);
            };
        Focus(menu.Focused);
        ValidateCommand = new RelayCommand(() => Run(() => validate(Options.Select(option => option.IsChecked).ToList())));
        CancelCommand = new RelayCommand(cancel);
        TerminalCommand = new RelayCommand(answerInTerminal);
    }

    public TerminalMenu Menu { get; }

    public string Text => Menu.Text;

    public bool HasText => Text.Length > 0;

    /// <summary>Choix à cocher, validés par <see cref="ValidateCommand"/>.</summary>
    public bool IsMultiSelect => Menu.IsMultiSelect;

    /// <summary>Libellé du bouton de validation des choix à cocher, tel qu'à l'écran.</summary>
    public string Submit => Menu.Submit;

    public IReadOnlyList<ChatMenuOption> Options { get; }

    /// <summary>Choix en cours d'envoi au terminal : plus d'autre clic.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !IsBusy;

    /// <summary>Choix à cocher donnés au terminal, cochés comme dans la carte.</summary>
    public ICommand ValidateCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand TerminalCommand { get; }

    /// <summary>
    /// Pointeur du terminal sur le choix de rang <paramref name="index"/> ; une réponse libre en cours d'écriture garde
    /// la mise en avant, rendue au pointeur quand son champ est vidé.
    /// </summary>
    public void Focus(int index)
    {
        _pointer = index;
        var typed = Options.FirstOrDefault(option => option.IsTextEntry && option.HasText);
        for (var rank = 0; rank < Options.Count; rank++)
            Options[rank].IsFocused = typed is null ? rank == index : Options[rank] == typed;
    }

    /// <summary>Réponse envoyée au terminal, une seule fois.</summary>
    private void Run(Action send)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        send();
    }
}

/// <summary>
/// Choix d'un menu du terminal : libellé tel qu'à l'écran, pointeur dessus ou non. Choix à saisie libre de Claude Code
/// ("Type something.") : champ de réponse et bouton d'envoi au lieu d'un bouton. Choix à cocher : case, cochée d'un clic.
/// </summary>
public sealed class ChatMenuOption : ObservableObject
{
    private bool _isChecked;
    private bool _isFocused;
    private string _text = "";

    /// <param name="choose">Choix donné, avec la réponse libre pour un choix à saisie (null sinon).</param>
    /// <param name="isChecked">Case cochée ou non à l'écran ; null hors choix à cocher.</param>
    public ChatMenuOption(string label, Action<string?> choose, bool? isChecked = null)
    {
        Label = label;
        IsCheckable = isChecked is not null;
        _isChecked = isChecked == true;
        IsTextEntry = !IsCheckable && IsTextEntryLabel(label);
        Command = new RelayCommand(() =>
        {
            if (IsCheckable)
                IsChecked = !IsChecked;
            else if (!IsTextEntry)
                choose(null);
            else if (HasText)
                choose(Text.Trim());
        });
    }

    public string Label { get; }

    /// <summary>Choix à cocher : un clic change <see cref="IsChecked"/>, rien ne part au terminal.</summary>
    public bool IsCheckable { get; }

    /// <summary>Case cochée dans la carte.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set => SetField(ref _isChecked, value);
    }

    /// <summary>Choix où Claude Code attend une réponse tapée.</summary>
    public bool IsTextEntry { get; }

    /// <summary>Choix simple : clic ; choix à saisie : envoi de <see cref="Text"/>, rien tant qu'il est vide ; choix à cocher : case.</summary>
    public ICommand Command { get; }

    /// <summary>Réponse libre en cours d'écriture.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetField(ref _text, value))
                OnPropertyChanged(nameof(HasText));
        }
    }

    public bool HasText => Text.Trim().Length > 0;

    /// <summary>Libellé du choix à saisie libre de Claude Code, point final ou non.</summary>
    public static bool IsTextEntryLabel(string label) =>
        label.Trim().TrimEnd('.').Equals(ChatQuestionItem.OtherHintKey, StringComparison.OrdinalIgnoreCase);

    public bool IsFocused
    {
        get => _isFocused;
        set => SetField(ref _isFocused, value);
    }
}
