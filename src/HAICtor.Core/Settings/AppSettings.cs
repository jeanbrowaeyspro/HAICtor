using HAICtor.Core.Chat;
using HAICtor.Core.Compaction;
using HAICtor.Core.Localization;
using HAICtor.Core.Speech;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Supervision;

namespace HAICtor.Core.Settings;

/// <summary>Annonce vocale des sessions qui attendent.</summary>
public enum AnnounceMode
{
    /// <summary>Pas d'annonce.</summary>
    None,

    /// <summary>Questions et autorisations.</summary>
    Waits,

    /// <summary>Questions, autorisations et fins de tour.</summary>
    WaitsAndTurnEnds,
}

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>Position et taille de la fenêtre principale.</summary>
public sealed class WindowPlacement
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1200;
    public double Height { get; set; } = 800;
    public bool Maximized { get; set; }

    /// <summary>
    /// Position normale (hors agrandissement) en pixels de Windows, telle que rendue par GetWindowPlacement :
    /// rouvre la fenêtre sur le même écran, quelle que soit la mise à l'échelle des écrans.
    /// </summary>
    public PixelRect? Normal { get; set; }
}

/// <summary>Rectangle en pixels de Windows.</summary>
public sealed record PixelRect(int Left, int Top, int Right, int Bottom);

/// <summary>Taille d'une fenêtre redimensionnable, en unités WPF.</summary>
public sealed record WindowSize(double Width, double Height);

/// <summary>Réglages de l'application, enregistrés dans settings.json.</summary>
public sealed class AppSettings
{
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public LanguageChoice Language { get; set; } = LanguageChoice.System;
    public WindowPlacement Window { get; set; } = new();
    public double SidebarWidth { get; set; } = 300;

    /// <summary>Largeur du volet droit (onglets Sous-agents, Commandes...), déplié.</summary>
    public double RightPanelWidth { get; set; } = 420;

    /// <summary>Volet droit replié en une fine bande.</summary>
    public bool RightPanelCollapsed { get; set; }

    /// <summary>Onglet Modifications affiché dans le volet droit ; masqué, il ne lit plus rien.</summary>
    public bool ShowChangesTab { get; set; }

    /// <summary>Taille de la fenêtre Paramètres laissée par l'utilisateur, null tant qu'elle n'a pas été ouverte.</summary>
    public WindowSize? SettingsWindowSize { get; set; }
    public string? LastFolder { get; set; }
    public HashSet<Guid> ExpandedNodes { get; set; } = [];

    /// <summary>Recherche d'une nouvelle version au démarrage (proposée, jamais installée sans accord).</summary>
    public bool CheckForUpdatesAtStartup { get; set; } = true;

    /// <summary>Proposer aussi les versions d'essai (X.Y.n), pas seulement les livraisons (X.Y).</summary>
    public bool IncludeTestVersions { get; set; }

    /// <summary>
    /// Alerte quand une nouvelle version de Claude Code casse des fonctions de HAICtor : bandeau et contrôle de santé au
    /// démarrage. Désactivée par défaut, outil de maintenance.
    /// </summary>
    public bool WarnWhenClaudeCodeChanges { get; set; }

    /// <summary>
    /// Dessin des fenêtres par la carte graphique, pris en compte au démarrage. Désactivé par défaut : chaque image
    /// redessine toute la fenêtre et sature un GPU intégré, alors que le rendu logiciel ne coûte que quelques % de CPU.
    /// </summary>
    public bool HardwareRendering { get; set; }

    /// <summary>Écran des prérequis déjà proposé au premier lancement.</summary>
    public bool PrerequisitesOffered { get; set; }

    /// <summary>Vérifier au démarrage, en arrière-plan, les mises à jour des prérequis.</summary>
    public bool CheckPrerequisiteUpdatesAtStartup { get; set; } = true;

    /// <summary>Notification Windows quand une session attend une réponse ou une autorisation.</summary>
    public bool NotifyWhenSessionWaits { get; set; } = true;

    /// <summary>
    /// Modèle du résumé "Fait / Reste" de fin de tour du tableau de bord, de la phrase de l'annonce vocale, du risque,
    /// de la suggestion et du point de situation ; vide pour aucun (défaut d'une installation neuve).
    /// </summary>
    public string TurnSummaryModel { get; set; } = "";

    /// <summary>Niveau de risque des autorisations (Lecture, Écriture, Suppression) demandé au modèle du résumé.</summary>
    public bool SummaryRisk { get; set; }

    /// <summary>Réponse suggérée aux questions demandée au modèle du résumé.</summary>
    public bool SummarySuggestion { get; set; }

    /// <summary>Annonce vocale des sessions qui attendent, lue par Piper.</summary>
    public AnnounceMode Announce { get; set; } = AnnounceMode.None;

    /// <summary>Voix Piper de l'annonce (nom de la voix), vide pour celle par défaut de la langue de l'interface.</summary>
    public string AnnounceVoice { get; set; } = "";

    /// <summary>Volume de l'annonce vocale, de 0 à 100.</summary>
    public int AnnounceVolume { get; set; } = 80;

    /// <summary>Attente (min) après laquelle une session qui attend toujours est relancée une fois, 0 pour jamais.</summary>
    public int NotifyAgainAfterMinutes { get; set; } = 10;

    /// <summary>
    /// Inactivité (min) après laquelle Claude Code est arrêté dans une session non affichée pour rendre sa mémoire,
    /// 0 pour jamais ; le premier message la reprend.
    /// </summary>
    public int SleepIdleSessionsAfterMinutes { get; set; } = 5;

    /// <summary>
    /// Ne jamais mettre en veille une session en Remote Control, pour qu'elle reste joignable à distance. Désactivé
    /// par défaut : le Remote Control est activé par défaut, toutes les sessions seraient exclues.
    /// </summary>
    public bool SleepSkipsRemoteControl { get; set; }

    /// <summary>
    /// Mémoire (Mo) de HAICtor et de ses sessions (tous les agents) au-dessus de laquelle les sessions inactives
    /// sont mises en veille, les plus anciennes d'abord, jusqu'à repasser dessous ; 0 pour les mettre en veille quelle
    /// que soit la mémoire.
    /// </summary>
    public int SleepAboveMemoryMegabytes { get; set; } = 2048;

    /// <summary>Délai de mise en veille des sessions inactives, null pour jamais.</summary>
    public TimeSpan? GetSleepAfter() => SleepIdleSessionsAfterMinutes > 0 ? TimeSpan.FromMinutes(SleepIdleSessionsAfterMinutes) : null;

    /// <summary>Seuil de mémoire (octets) de la mise en veille, null pour aucun seuil.</summary>
    public long? GetSleepAboveMemory() => SleepAboveMemoryMegabytes > 0 ? SleepAboveMemoryMegabytes * 1048576L : null;

    /// <summary>Inscrire les sessions de HAICtor dans l'onglet Code de l'application Claude, pour les y ouvrir.</summary>
    public bool RegisterSessionsInClaudeApp { get; set; } = true;

    /// <summary>Ouvrir et fermer des sessions à la demande d'autres logiciels (dossier d'échange Echanges\Sessions).</summary>
    public bool AcceptSessionRequests { get; set; } = true;

    /// <summary>Compactage en arrière-plan lancé de lui-même quand le contexte d'une session atteint le seuil.</summary>
    public bool AutoCompact { get; set; } = true;

    /// <summary>Remplissage du contexte (%) qui lance le compactage automatique.</summary>
    public int AutoCompactThreshold { get; set; } = AutoCompactSettings.DefaultThreshold;

    /// <summary>Réflexion de Claude affichée dans le chat, repliée.</summary>
    public bool ShowThinking { get; set; } = true;

    /// <summary>
    /// Prochain message suggéré en fin de tour dans les sessions Mistral, calculé par un prompt de plus sur le forfait
    /// (session temporaire, plus petit modèle) ; désactivé par défaut.
    /// </summary>
    public bool MistralSuggestion { get; set; }

    /// <summary>Geste du bouton micro et du raccourci de la dictée.</summary>
    public DictationGesture DictationGesture { get; set; } = DictationGesture.Hold;

    /// <summary>
    /// Langue de la dictée, nom anglais en minuscules (réglage language de Claude Code, qui règle aussi la langue des
    /// réponses dans les sessions de HAICtor) ; vide pour l'anglais.
    /// </summary>
    public string DictationLanguage { get; set; } = DictationLanguages.Default;

    /// <summary>Touche du raccourci de la dictée (nom de touche WPF), vide pour aucun raccourci.</summary>
    public string DictationShortcut { get; set; } = DictationKeys.Default;

    /// <summary>Sons de début, de fin et d'échec de la dictée.</summary>
    public bool DictationSounds { get; set; } = true;

    /// <summary>Volume des sons de la dictée, de 0 à 100.</summary>
    public int DictationSoundsVolume { get; set; } = 100;

    /// <summary>Réveil de la dictée de la session affichée par un mot clé prononcé, reconnu sur le poste.</summary>
    public bool WakeWordEnabled { get; set; }

    /// <summary>Mot clé qui démarre la dictée.</summary>
    public string WakeWord { get; set; } = WakeWords.Default;

    /// <summary>Sensibilité du mot clé, de 0 (moins de faux réveils) à 100 (moins de mots manqués).</summary>
    public int WakeWordSensitivity { get; set; } = 50;

    /// <summary>Superviseur vocal : conversation sur l'ensemble des sessions, par l'abonnement ChatGPT.</summary>
    public bool SupervisorEnabled { get; set; }

    /// <summary>Ce que le superviseur peut faire sur demande.</summary>
    public SupervisorActionLevel SupervisorAction { get; set; } = SupervisorActionLevel.Transmit;

    /// <summary>Quand le superviseur parle de lui-même.</summary>
    public SupervisorInterruptLevel SupervisorInterrupt { get; set; } = SupervisorInterruptLevel.Important;

    /// <summary>Modèle qui traite les demandes, vide pour le plus petit de Codex.</summary>
    public string SupervisorModel { get; set; } = "";

    /// <summary>Modèle de la voix, vide pour celui de Codex (réglage de settings.json seulement).</summary>
    public string SupervisorVoiceModel { get; set; } = "";

    /// <summary>Minutes de silence avant de fermer la conversation avec le superviseur, 0 pour jamais.</summary>
    public int SupervisorIdleMinutes { get; set; } = 2;

    /// <summary>Réglages du superviseur, modèle par défaut résolu.</summary>
    public SupervisorSettings GetSupervisor() => new(SupervisorEnabled, SupervisorAction, SupervisorInterrupt,
        SupervisorModel.Length > 0 ? SupervisorModel : ModelCatalog.SmallestCodex() ?? "", SupervisorVoiceModel,
        TimeSpan.FromMinutes(Math.Clamp(SupervisorIdleMinutes, 0, 60)));

    /// <summary>Annonces dites : celles du niveau d'interruption quand le superviseur est activé, sinon le réglage de l'annonce vocale.</summary>
    public AnnounceMode GetAnnounce() => !SupervisorEnabled ? Announce : SupervisorInterrupt switch
    {
        SupervisorInterruptLevel.OnRequest => AnnounceMode.None,
        SupervisorInterruptLevel.Important => AnnounceMode.Waits,
        _ => AnnounceMode.WaitsAndTurnEnds,
    };

    /// <summary>Envoi de la saisie par le mot clé suivi de "Envoie" ("Hector, envoie"), à tout moment.</summary>
    public bool VoiceSend { get; set; }

    /// <summary>Message envoyé par le bouton Reprendre : null pour celui par défaut (traduit), vide pour aucun message.</summary>
    public string? ResumeMessage { get; set; }

    /// <summary>Message du bouton Reprendre, celui par défaut tant qu'il n'est pas réglé.</summary>
    public string GetResumeMessage() => ResumeMessage ?? Localizer.Instance[ChatViewModel.ResumePrompt];

    /// <summary>
    /// Mode de permission, modèle et effort d'une nouvelle session, quand son environnement n'a pas de choix propre.
    /// </summary>
    public SessionOptions NewSessionOptions { get; set; } = new();

    /// <summary>Réglage du compactage automatique, seuil ramené dans les bornes admises.</summary>
    public AutoCompactSettings GetAutoCompact() =>
        new(AutoCompact, Math.Clamp(AutoCompactThreshold, AutoCompactSettings.MinimumThreshold, AutoCompactSettings.MaximumThreshold));

    /// <summary>Délai de relance d'une attente, <see cref="TimeSpan.Zero"/> pour ne jamais relancer.</summary>
    public TimeSpan GetNotifyAgainDelay() => TimeSpan.FromMinutes(Math.Max(0, NotifyAgainAfterMinutes));

    public static AppSettings Load(AppPaths paths) => JsonFile.Load(paths.SettingsFile, () => new AppSettings());

    public void Save(AppPaths paths) => JsonFile.Save(paths.SettingsFile, this);
}
