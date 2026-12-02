using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace HAICtor.Core.ViewModels;

/// <summary>Base des modèles de vue : notification de changement de propriété.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>Commande qui exécute une action, sans condition d'activation.</summary>
public sealed class RelayCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute();
}

/// <summary>Entrée d'un menu contextuel : libellé traduit, commande, case à cocher éventuelle.</summary>
public sealed class MenuAction : ObservableObject
{
    private readonly Action<bool>? _onChecked;
    private bool _isChecked;

    public MenuAction(string header, Action execute)
    {
        Header = header;
        Command = new RelayCommand(execute);
    }

    public MenuAction(string header, bool isChecked, Action<bool> onChecked)
    {
        Header = header;
        IsCheckable = true;
        _isChecked = isChecked;
        _onChecked = onChecked;
        Command = new RelayCommand(() => { });
    }

    public string Header { get; }

    public ICommand Command { get; }

    public bool IsCheckable { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
                _onChecked?.Invoke(value);
        }
    }
}
