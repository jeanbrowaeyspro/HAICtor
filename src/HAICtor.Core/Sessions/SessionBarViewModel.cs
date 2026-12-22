using System.ComponentModel;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Sessions;

/// <summary>
/// Barre sous le terminal : choix de la session affichée (<see cref="Current"/>, ceux de son prochain lancement si
/// elle est arrêtée, null sans session affichée),
/// texte de sa dernière activité et de son contexte, retraduits au changement de langue.
/// </summary>
public sealed class SessionBarViewModel : ObservableObject, IDisposable
{
    private SessionControls? _current;
    private ChatViewModel? _chat;

    public SessionBarViewModel()
    {
        Localizer.Instance.PropertyChanged += OnLanguageChanged;
        ActivityClock.Instance.PropertyChanged += OnClockTick;
        ModelCatalog.Changed += OnModelsChanged;
    }

    /// <summary>Liste des modèles changée (fil de l'interface) : la barre affichée la reprend.</summary>
    private void OnModelsChanged(object? sender, EventArgs e) => _current?.RefreshModels();

    public SessionControls? Current
    {
        get => _current;
        set
        {
            var previous = _current;
            if (!SetField(ref _current, value))
                return;
            if (previous is not null)
                previous.PropertyChanged -= OnCurrentChanged;
            if (value is not null)
            {
                value.PropertyChanged += OnCurrentChanged;
                value.RefreshModels();
            }
            OnPropertyChanged(nameof(IsVisible));
            RefreshTexts();
        }
    }

    /// <summary>Chat de la session affichée, pour la bascule chat / terminal ; null si elle ne tourne pas.</summary>
    public ChatViewModel? Chat
    {
        get => _chat;
        set
        {
            if (SetField(ref _chat, value))
                OnPropertyChanged(nameof(CanToggleView));
        }
    }

    /// <summary>Bascule chat / terminal possible : la session tourne (une session arrêtée n'a pas de terminal).</summary>
    public bool CanToggleView => _chat is not null;

    public bool IsVisible => _current is not null;

    /// <summary>"Contexte 42 %", vide tant que le remplissage n'est pas connu.</summary>
    public string ContextText => _current?.ContextPercent is { } percent ? SessionNode.ContextText(percent) : "";

    /// <summary>"En cours" pendant que l'agent travaille, sinon l'heure du dernier échange ; vide si elle n'est pas connue.</summary>
    public string ActivityText => _current switch
    {
        { IsWorking: true } => Localizer.Instance["Running"],
        { LastExchangeAt: { } at } => ActivityTimeText.Format(at, ActivityClock.Instance.Now, compact: true),
        _ => "",
    };

    public void Dispose()
    {
        Localizer.Instance.PropertyChanged -= OnLanguageChanged;
        ActivityClock.Instance.PropertyChanged -= OnClockTick;
        ModelCatalog.Changed -= OnModelsChanged;
        Current = null;
        Chat = null;
    }

    private void OnCurrentChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionControls.ContextPercent):
                OnPropertyChanged(nameof(ContextText));
                break;
            case nameof(SessionControls.LastExchangeAt) or nameof(SessionControls.IsWorking):
                OnPropertyChanged(nameof(ActivityText));
                break;
        }
    }

    private void OnClockTick(object? sender, PropertyChangedEventArgs e)
    {
        if (_current is not null)
            OnPropertyChanged(nameof(ActivityText));
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        _current?.RefreshModels();
        RefreshTexts();
    }

    private void RefreshTexts()
    {
        OnPropertyChanged(nameof(ContextText));
        OnPropertyChanged(nameof(ActivityText));
    }
}
