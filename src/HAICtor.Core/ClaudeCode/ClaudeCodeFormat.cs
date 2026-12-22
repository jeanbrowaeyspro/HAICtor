namespace HAICtor.Core.ClaudeCode;

/// <summary>
/// Textes, glyphes et noms de champs que HAICtor lit dans l'écran du terminal de Claude Code et dans la sortie de ses
/// commandes : aucun n'est documenté, une nouvelle version de Claude Code peut les changer. Tous rassemblés ici, avec
/// la version de Claude Code pour laquelle ils ont été validés (procédure de validation d'une nouvelle version :
/// RESTE_A_FAIRE.md). Les champs des fichiers .jsonl, des hooks, de la barre d'état et du service d'utilisation
/// restent dans la classe qui lit chacun de ces formats.
/// </summary>
public static class ClaudeCodeFormat
{
    /// <summary>Version de Claude Code avec laquelle ces formats ont été vérifiés (échantillons des tests compris).</summary>
    public const string ValidatedVersion = "2.1.327";

    /// <summary>Points de suspension qui terminent un message en cours ("Cogitating…", "Running 1 shell command…").</summary>
    public const string Ellipsis = "…";

    /// <summary>Champ de .claude.json : prix de chaque modèle connu de Claude Code, par identifiant complet.</summary>
    public const string ModelCosts = "additionalModelCostsCache";

    /// <summary>Saisie et menus de l'écran.</summary>
    public static class Screen
    {
        /// <summary>Invite de la saisie, en début de ligne, et pointeur de la ligne choisie d'un menu.</summary>
        public const string Pointer = "❯";

        /// <summary>Trait qui encadre la saisie et sépare les blocs d'un menu.</summary>
        public const char Rule = '─';

        /// <summary>Trait au-dessus d'un menu ouvert par une commande (/model, /rewind, /mcp...) depuis Claude Code 2.1.346.</summary>
        public const char MenuRule = '▔';

        /// <summary>
        /// Aide en dernière ligne d'un menu ("enter to confirm · esc to cancel", "Enter to confirm · Esc to cancel"
        /// avant Claude Code 2.1.345), cherchée sans tenir compte de la casse.
        /// </summary>
        public const string MenuHelp = "esc to ";

        /// <summary>Aide de la barre du bas pendant un tour, qui n'est pas celle d'un menu.</summary>
        public const string WorkingHelp = "esc to interrupt";

        /// <summary>
        /// Débuts des textes d'aide écrits en atténué dans la saisie vide : exemples du premier lancement (Try "..."),
        /// aide des messages en file d'attente (Press up...). Un texte atténué qui finit par <see cref="Ellipsis"/> en
        /// est aussi un (message en cours).
        /// </summary>
        public static readonly IReadOnlyList<string> HintStarts = ["Try \"", "Press "];

        /// <summary>Titre du récapitulatif des réponses d'une question, avant leur envoi.</summary>
        public const string ReviewTitle = "Review your answers";

        /// <summary>
        /// Textes des écrans du premier lancement de Claude Code (thème, mode de connexion, notes de sécurité,
        /// réglage du terminal), qui attendent une réponse avant l'invite et n'ont pas l'aide d'un menu.
        /// </summary>
        public static readonly IReadOnlyList<string> SetupTexts =
        [
            "Choose the text style that looks best with your terminal", "Select login method", "Security notes",
            "Use Claude Code's terminal setup?",
        ];

        /// <summary>Case à cocher vide d'un choix multiple.</summary>
        public const string Unchecked = "[ ]";

        /// <summary>Cases cochées d'un choix multiple, de même longueur que <see cref="Unchecked"/>.</summary>
        public static readonly IReadOnlyList<string> CheckedMarks = ["[✔]", "[✓]", "[√]", "[x]", "[X]"];
    }

    /// <summary>Écran du retour en arrière (/rewind, Échap Échap).</summary>
    public static class Rewind
    {
        /// <summary>Titre de la liste des messages.</summary>
        public const string Title = "Rewind";

        /// <summary>Sous-titre de la liste ("Restore the code and/or conversation to the point before…").</summary>
        public const string Subtitle = "to the point before";

        /// <summary>
        /// Textes de la confirmation : "Restore to the point before you sent this message:", "Confirm you want to
        /// restore to the point before..." avant Claude Code 2.1.346.
        /// </summary>
        public static readonly IReadOnlyList<string> ConfirmTexts = ["Restore to the point before you sent", "Confirm you want to restore"];

        /// <summary>Rien à quoi revenir.</summary>
        public const string EmptyText = "Nothing to rewind to yet.";

        /// <summary>Options de la confirmation.</summary>
        public const string BothOption = "Restore code and conversation";
        public const string ConversationOption = "Restore conversation";
        public const string CodeOption = "Restore code";
    }

    /// <summary>
    /// Dictée (/voice, mode hold) : messages alignés à droite sur la ligne au-dessus du trait de la saisie, texte dicté
    /// écrit en clair dans la saisie, suivi du niveau du micro pendant l'écoute. Relevés sur Claude Code 2.1.330.
    /// </summary>
    public static class Voice
    {
        /// <summary>Écoute en cours (touche maintenue).</summary>
        public const string Listening = "listening" + Ellipsis;

        /// <summary>Fin d'une dictée sans parole reconnue.</summary>
        public const string NoSpeech = "No speech detected.";

        /// <summary>Niveau du micro, du plus faible au plus fort, en dernier caractère du texte dicté pendant l'écoute.</summary>
        public const string LevelChars = "▁▂▃▄▅▆▇█";

        /// <summary>Touche maintenue pour dicter (mode hold), répétée par HAICtor tant que la dictée dure.</summary>
        public const string HoldKey = " ";

        /// <summary>Ctrl+U : efface une ligne d'écran de la saisie, en partant de la fin.</summary>
        public const string ClearLine = "";
    }

    /// <summary>Sortie de "claude mcp list" : lignes "nom: adresse - état".</summary>
    public static class Mcp
    {
        /// <summary>
        /// Ligne d'un connecteur, en expression régulière : "claude.ai ClickUp: https://mcp.clickup.com/mcp - ✔ Connected".
        /// Le nom s'arrête au premier ": ", l'état suit le dernier " - ".
        /// </summary>
        public const string ConnectorLinePattern = @"^(?<name>[^:]+?): (?<target>.+) - (?<state>[^-]+)$";

        /// <summary>Début du nom d'un connecteur de claude.ai.</summary>
        public const string ClaudeAiPrefix = "claude.ai ";

        /// <summary>Glyphes en tête de l'état, retirés du texte affiché.</summary>
        public static readonly char[] StateGlyphs = ['✔', '✘', '✗', '⏸', '!', '⚠', ' '];

        /// <summary>Glyphes d'un connecteur en échec.</summary>
        public static readonly char[] FailedGlyphs = ['✘', '✗'];

        /// <summary>Mots de l'état, en minuscules, dans l'ordre où ils sont cherchés.</summary>
        public static readonly IReadOnlyList<string> NeedsAuthenticationWords = ["needs auth", "authenticat"];
        public const string PendingWord = "pending";
        public const string FailedWord = "failed";
        public const string ConnectedWord = "connected";
    }

    /// <summary>Sortie de "claude plugin list --available --json" et manifeste d'un plugin installé.</summary>
    public static class Plugins
    {
        public const string Installed = "installed";
        public const string Available = "available";
        public const string Id = "id";
        public const string PluginId = "pluginId";
        public const string InstallPath = "installPath";
        public const string Enabled = "enabled";
        public const string Version = "version";
        public const string Scope = "scope";
        public const string Name = "name";
        public const string MarketplaceName = "marketplaceName";
        public const string Description = "description";

        /// <summary>Manifeste d'un plugin, relatif à son dossier d'installation.</summary>
        public static readonly string Manifest = Path.Combine(".claude-plugin", "plugin.json");
    }
}
