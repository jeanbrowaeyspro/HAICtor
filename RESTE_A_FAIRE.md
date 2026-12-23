# HAICtor - reste à faire

## Commandes de pilotage (CDC\CDC_Commandes_Pilotage.md, 2.9.1)
- Validé par Jean à l'usage le 2026-12-21 : les six commandes depuis la ligne de commande (sortie console, fenêtre au premier plan pour --afficher et --tableau-de-bord, message envoyé dans une session ouverte ou arrêtée).
- Choix faits : la liste rend toutes les sessions de l'arbre (archivées exclues, arrêtées comprises) avec leur état montré, le titre est cherché exact (casse ignorée) et refusé s'il désigne plusieurs sessions, le dernier message est le dernier texte de l'agent (.jsonl, copie du fil pour une session Mistral, absente pour une session Mistral créée hors de HAICtor).

## Sessions Mistral Vibe (CDC\CDC_Mistral_Vibe.md, 2.3.1)
- Validé par Jean à l'usage le 2026-12-21 : nouvelle session Mistral depuis le menu, bandeau de connexion puis connexion par le navigateur, fil (réponse, réflexion, étapes), cartes d'autorisation en mode Manuel (les quatre boutons), arrêt du tour, images et fichiers joints, menu des commandes et skills, sélecteurs de la barre (modes, modèle, réflexion), jauge "Forfait Vibe", reprise d'une session arrêtée (historique rejoué).
- Pas encore fait : sessions Vibe créées hors HAICtor dans l'arborescence (`session/list`).
- Actions rapides (bouton éclair) sur une session Mistral : le menu lit les commandes du dossier `.claude` de Claude Code (`Chat.Input.ConfigDirectory`, toujours celui de Claude même en session Mistral). Corrigé le 2026-12-10 : sur une session Mistral, le clic envoie le prompt de la commande (`CustomCommands.Instructions`) au lieu du "/nom", Maj+clic idem dans la saisie. Corrigé le 2026-12-21 : une commande tapée part elle aussi comme son prompt, "/nom args" devenant le prompt suivi des arguments sur une nouvelle ligne (`ChatViewModel.ExpandCommandAsync`, appelé dans `SendAsync` et par le menu), y compris sur une session arrêtée dont le chat connaît maintenant son fournisseur. Une commande inconnue part telle quelle. Validé par Jean à l'usage le 2026-12-21 : commande tapée sur une session Mistral lancée puis arrêtée. Depuis 2.9.6 : le clic du menu prend le prompt de la commande cliquée (`ChatViewModel.CommandText`) sans relire les commandes, une session arrêtée dont le modèle choisi est d'un autre fournisseur développe selon l'agent de la relance (`SessionControls.NextProvider`), une relance en échec remet la commande tapée. À valider par Jean à l'usage : "/commande" tapée sur une session Claude arrêtée passée à un modèle Mistral.
- Depuis 2.9.7 : mise en veille (session ouverte dans Vibe, au repos, chat affiché et non le terminal), reprise après une mise à jour (autorisation en attente redemandée, saisie non envoyée remise), notifications d'autorisation et de fin de tour, chat dans les cartes du tableau de bord, "Marquer comme non lue". À valider par Jean à l'usage : notification d'une session Mistral non affichée, réponse depuis sa carte du tableau de bord, session mise en veille puis reprise par un message, saisie retrouvée après une mise à jour.
- Annonce vocale et résumé du tableau de bord : pas encore pour Mistral. Vidage de la mémoire physique des sessions inactives : Claude seulement.
- Depuis 2.9.7 : Remote Control retiré du menu d'une session Mistral, glisser-déposer vers un autre projet refusé. "Changer le dossier..." d'un projet ou "Déplacer vers..." d'un environnement qui contient des sessions Mistral reste possible : elles gardent leur ancien dossier jusqu'à leur prochain lancement. Reprise par Vibe d'une session créée dans un autre dossier : non essayée.
- Statistiques (2.5.1) : Vibe ne note que le cumul de jetons de chaque session (`listing-summary.json` sous `%USERPROFILE%\.vibe\logs\session\unified`, ou `VIBE_HOME`). Chaque passage de l'indexation qui le trouve augmenté enregistre la différence, datée de la dernière mise à jour de la session : une session déjà ancienne au premier passage est comptée en entier à sa dernière date. Pas de tarif pour les modèles Mistral (forfait) : jetons comptés, coût absent.
- Jauge "Forfait Vibe" sans session Mistral (2.5.1) : lue au démarrage puis tous les quarts d'heure par un vibe-acp lancé dans le dossier de HAICtor (session Vibe ouverte le temps de /usage, puis supprimée), relue à la connexion du compte dans les Paramètres. Une lecture sans résultat (réponse de /usage non reconnue, compte vu non connecté) garde la dernière valeur, avec une ligne "Forfait Mistral non lu" au journal (2.8.1). Seule la déconnexion du compte masque la jauge. Validé par Jean à l'usage le 2026-12-21 : jauge présente dès le démarrage, qui ne disparaît plus en cours de journée, masquée après déconnexion.
- Suggestions de réponse (2.8.1) : calculées par HAICtor dans une session temporaire avec le plus petit modèle Mistral du catalogue, la session en cours et son modèle ne sont pas modifiés. Validé par Jean à l'usage le 2026-12-21 : pertinence de la suggestion, affichage en atténué, prise par Tab ou flèche droite. Depuis 2.9.6 : un prompt de plus sur le forfait à chaque tour, donc derrière le réglage "Suggérer le prochain message des sessions Mistral", désactivé par défaut. Une demande d'autorisation venue de cette session temporaire est refusée sans carte.
- Images rejouées (2.9.5) : à la reprise d'une session ou après un changement de modèle, une image du fil redevient une pièce jointe affichée dans sa bulle (une seule copie par image). À valider par Jean à l'usage : reprise d'une session Mistral qui contient une image collée, image visible dans sa bulle et non "[image]".
- Mémoire vive (2.5.1) : sessions Mistral dans le relevé de la barre d'état et le graphique, part de la session affichée comprise. Validé par Jean à l'usage le 2026-12-21.
- Session Mistral arrêtée créée avant 2.3.2 (sans copie de son fil) : la sélectionner relance `vibe-acp`, qui rejoue le fil.

## Sessions Codex (CDC\CDC_ChatGPT.md, 2.9.11)
- Vérifié avec le vrai Codex 0.180.0 (voix enregistrée à la place du micro, son coupé) : message et réponse, demande d'autorisation et refus, résumé pendant une autorisation en attente, dictée, conversation vocale.
- À valider par Jean à l'usage : dictée au vrai micro et derniers mots gardés après le relâchement du bouton, conversation au haut-parleur (écho, coupure de parole), autorisation acceptée à la voix, conversation longue et sa consommation du forfait, mot clé qui ouvre puis referme la conversation (reconnaissance pendant que l'agent parle).
- À valider par Jean à l'usage : nouvelle session depuis le menu, changement d'agent dans les deux sens, reprise d'une session, sessions Codex créées hors de HAICtor, archivage et suppression, connexion du compte, mise à jour de Codex depuis les prérequis.
- Statistiques : les sessions Codex sont comptées en jetons (journaux de `.codex`), sans la recherche dans leurs conversations ni les statistiques de la session affichée.
- Le protocole `app-server` et la voix de Codex sont expérimentaux : à revérifier à chaque nouvelle version de Codex.
- Bascule terminal vers chat corrigée le 2026-12-23 (reprise refusée "already has an active writer" sur la session du 23/12 21:33) : le retour au chat attend la mort des processus du terminal (10 s max), qui gardent le verrou d'écriture du fil chez Codex, et un échec de reprise laisse l'historique affiché au lieu de le remplacer par la notice. À valider par Jean à l'usage : aller-retour terminal sur une session Codex qui travaille, puis sur une session au repos.

## Superviseur vocal (CDC\CDC_Superviseur_Vocal.md)

Écrit et testé contre un faux serveur Codex, jamais essayé avec l'abonnement ChatGPT ni au micro. À valider :

- Fil isolé (`isolatedDynamicTools`, sans environnement) accepté par Codex, et outils de HAICtor appelés pendant la conversation.
- Modèles de voix acceptés avec l'abonnement (`SupervisorVoiceModel` de settings.json), et plus petit modèle de demandes qui cible la bonne session.
- Consommation des jauges 5 h et semaine sur une longue conversation.
- Limite atteinte pendant une conversation : annonce, fermeture, mot clé revenu à la dictée.
- "Passe-moi" vers une session Codex puis "Reviens au superviseur", et passage du micro entre les deux.
- Autorisation au niveau "Tout piloter" : relecture, confirmation orale, puis réponse.
- Annonces : pas de parole par-dessus Jean, silence, bilan au retour.

## Un seul compte sur les trois (2.9.12)
- Une nouvelle session dont l'agent n'est pas installé ou pas connecté part chez un agent utilisable (`AgentAvailability`). Un modèle choisi pour la session elle-même et les sessions déjà lancées gardent leur agent.
- À valider par Jean à l'usage : bouton "Se déconnecter" du compte Claude puis reconnexion, nouvelle session sur un poste où seul ChatGPT est connecté, puis seul Mistral, écran Connexions au démarrage dans ces deux cas.
- Limites sans Claude : le point de situation du tableau de bord et le résumé de fin de tour d'une session Mistral ne sont pas disponibles (désactivés par défaut).
- Modèle par défaut Mistral ou ChatGPT : une session créée dans les premières secondes après le démarrage, avant la lecture de la liste de l'agent, part chez Claude s'il est utilisable.

## Liste unique des modèles et changement d'agent (CDC\CDC_Choix_Modele_Agent.md, 2.3.2)
- Validé par Jean à l'usage le 2026-12-10 : liste Claude puis Mistral dès le démarrage, nouvelle session lancée sur un modèle Mistral, passage Claude vers Mistral puis retour vers Claude sur une même session (pastille verte, message saisi pendant le résumé, fil d'avant affiché au-dessus), terminal Vibe, nom automatique d'une session Mistral.
- Validé par Jean à l'usage le 2026-12-10 : plus petit modèle Mistral pour le résumé choisi par son nom (flash, small, mini, sinon le premier de la liste).
- Résumé côté Claude par Haiku : une conversation plus longue que son contexte échoue, le modèle par défaut de Claude Code prend alors le relais.
- Retour vers Claude sur une session déjà passée par Claude : la première partie Claude est affichée sous la partie Mistral (même fichier .jsonl, repris sous le même identifiant), pas dans l'ordre chronologique.
- Réglage absent chez le nouveau fournisseur : la valeur la plus proche est envoyée, mais le choix d'origine n'est pas encore remis au retour vers un fournisseur qui l'a.
- Résumé prêt puis HAICtor fermé avant le message suivant : le résumé est perdu, il sera refait au lancement suivant.
- Depuis 2.4.1 : session sans échange (aucune réponse dans le .jsonl ni message envoyé, fil Vibe vide), le nouvel agent est lancé dès le choix du modèle, sans résumé ni attente d'un message, même pendant le démarrage de l'agent en cours (écran de confiance du dossier compris). Bascule demandée : les réglages que l'agent en cours renvoie ne remplacent plus le modèle choisi (cause des choix à refaire, Vibe renvoie son modèle à l'ouverture). Retour à un modèle de l'agent en cours avant la bascule : elle est abandonnée, le message suivant part à l'agent en cours.
- Validé par Jean à l'usage le 2026-12-21 : un seul choix suffit au début d'une session dans les deux sens, retour vers Claude au début d'une session dont le .jsonl Claude n'a que le nom (/rename sans échange), abandon d'une bascule pendant le résumé.
- Depuis 2.9.5 : sur une session Mistral, modèle, mode et réflexion se changent pendant un tour sans rien envoyer tout de suite (Vibe ne prend pas le réglage pendant le travail) : les choix sont gardés dans VibeAgent et partent à la fin du tour, le modèle d'abord (la réflexion en dépend), le dernier choix l'emporte et un retour à la valeur en vigueur annule l'attente. Depuis 2.9.6 : envoyés avant que le tour ne soit libéré (`VibeAgent.ReleaseTurnAsync`), donc avant un message en file et avant la lecture du quota (/usage), et gardés aussi pendant un tour silencieux ou l'envoi d'un autre réglage. À valider par Jean à l'usage : changement de modèle, de mode ou de réflexion pendant que l'agent travaille, appliqués à la pause, message mis en file pendant le tour parti avec le nouveau modèle.
- Depuis 2.9.11 : ligne "L'agent travaille" sur les sessions Mistral, d'après le tour en cours (pas d'activité de session), avec les jetons du tour, différence avec le total cumulé que donne Vibe. À valider par Jean à l'usage : affichage pendant un tour, disparition pendant une demande d'autorisation et à la fin du tour.

## Chat graphique
- Sélection d'une bulle à l'autre (ThreadSelection, 2026-12-02) : glisser, défilement au bord, Maj+clic, Ctrl+C. Copie du texte affiché des messages et des réponses seulement, une ligne vide entre deux. Sur plusieurs bulles, sélection dessinée sur un calque posé sur le fil (2026-12-03, WPF ne dessine pas la sélection d'une bulle sans focus). Validé par Jean à l'usage le 2026-12-10 : surlignage continu pendant le glisser, couleur identique à la sélection d'une seule bulle, lignes vides non surlignées, clic droit puis "Copier" sans perdre la sélection, retour d'une bulle sortie de l'écran.
- Attente d'une réponse dans HAICtor limitée à 59 min (délai du hook PermissionRequest 1 h) : ensuite Claude Code repose la question dans le terminal.
- Message saisi pendant le démarrage : le premier attend, la suite reste dans la saisie tant qu'il n'est pas parti. Claude Code arrêté avant d'être prêt : le message revient dans la saisie.
- Session de l'application Claude encore ouverte là-bas : le premier message est refusé par la détection habituelle et reste dans la saisie.
- `/clear` : HAICtor suit le nouveau fichier .jsonl (identifiant reçu par le hook SessionStart de source "clear"), le chat repart vide. Voir la section "Réflexion, tâches et /clear".
- Sous-agents : absents du fil (dans leur volet). Images et PDF venus de l'application Claude (blocs image du .jsonl) : absents de la bulle, seules les pièces jointes envoyées par HAICtor (mentions `@"chemin"`) y sont affichées.
- Images collées gardées 14 jours dans %LOCALAPPDATA%\HAICtor\attachments : au-delà, la bulle d'un ancien message n'affiche plus que le nom.
- Déroulement d'un tour lu dans le .jsonl et les hooks, jamais sur l'écran du terminal (depuis le 2026-11-30) : étapes (une ligne par appel d'outil, sans paramètres ni résultat) groupées avec la réflexion entre deux textes de Claude, dépliées pendant le tour, repliées ensuite. La réponse s'affiche message par message, à son arrivée dans le .jsonl. Jetons de la ligne d'activité par paliers, à la fin de chaque message. L'écran ne sert plus qu'aux menus (/rewind, choix, premier lancement), à la dictée et à la suggestion.
- "Dupliquer ici" : la copie garde tout ce qui suit le message jusqu'au message suivant (réponse, outils, fichiers modifiés), sans retour du code. Le code de la copie est celui du dossier du projet, partagé avec la session d'origine.

## Mise en veille des sessions inactives (Paramètres, 5 min par défaut)
- Claude Code est arrêté dans une session inactive (réponse vue, aucun sous-agent ni travail de fond, ni question, ni autorisation), non affichée, sans commande dans son terminal, compactage ni déplacement. Le premier message la reprend (--resume).
- Remote Control : une session mise en veille n'est plus joignable depuis le téléphone ou claude.ai tant qu'elle n'est pas reprise dans HAICtor. Réglage "Ne jamais mettre en veille une session en Remote Control", désactivé par défaut (le Remote Control l'est par défaut, il exclurait toutes les sessions). Choix explicite de Jean : Remote Control actif par défaut dans les sessions lancées par HAICtor, ne jamais proposer de le désactiver par défaut pour corriger un effet de bord (doublons dans le groupe "Remote Control" de l'application Claude). Corriger autrement, par exemple par le lien `bridgeSessionIds` dans le fichier local_ de l'application.
- Une session en veille s'affiche comme "Arrêtée" dans l'arbre, sans état propre.

## Réglage des nouvelles sessions (Paramètres, rubrique "Nouvelles sessions")
- Environnements dont les choix enregistrés sont exactement ceux par défaut (Manuel, modèle et effort par défaut) : traités comme sans choix propre, car les versions antérieures les écrivaient même sans choix fait. Un environnement réglé volontairement sur ces valeurs suit donc le réglage général.
- Sessions déjà lancées avant cette version : leurs choix ne sont pas connus, leur reprise prend le dernier choix de l'environnement, sinon le réglage général.

## Taille du texte et onglet Commandes
- Historique d'une session arrêtée : un appel dont le résultat manque dans le .jsonl (session coupée pendant l'outil) garde la pastille "En cours".
- Sous-agent lancé par la session : visible à la fois dans Sous-agents et, comme appel Agent / Task, dans Commandes.
- Résultat en tableau ou en arbre seulement pour les outils MCP (outils mcp__), JSON de 1 Mo au plus, tableau limité aux 1000 premières lignes. Images d'un résultat en vignettes pour tous les outils, écrites dans %TEMP%\HAICtor\tool-images à l'ouverture (jamais nettoyé).

## Éditeur des permissions de Claude Code
- Fichiers de l'utilisateur pris dans le dossier de configuration par défaut depuis le détail du projet, dans celui de l'environnement de la session depuis une carte d'autorisation.
- Fichier réécrit sans ses commentaires (JSON avec commentaires toléré à la lecture). Fichier qui n'est pas du JSON : jamais écrasé, message d'erreur.
- Règles des réglages gérés (managed-settings) et des options de lancement non montrées.
- Règle enregistrée depuis une carte : la demande reçoit Autoriser ou Refuser d'après les listes, rien si la règle est seulement "demandée" ou retirée.

## Installeur, publication et mise à jour
- Menu Fichier > Redémarrer (2.7.1) : validé par Jean à l'usage le 2026-12-21. Fermeture puis relance seule, confirmation si des sessions travaillent (Annuler laisse HAICtor ouvert), questions reposées et texte non envoyé remis comme après une mise à jour.
- Ne pas activer `EnableCompressionInSingleFile` : la construction (`build\Construire.ps1`) vérifie les
  métadonnées (`HaictorUpdateRepository`) en clair dans `HAICtor.exe`.
- Mise à jour pendant la saisie (CDC\CDC_Mise_A_Jour_Saisie.md), validé par Jean à l'usage le 2026-12-10 : bandeau
  "attend la fin de votre saisie" pendant la frappe, redémarrage 1 min après la dernière frappe, texte remis dans la
  saisie avec le curseur à la fin, réponse libre d'une carte "À toi" remise dans la question reposée.
- Fenêtre de mise à jour (2.2.5) : copie de HAICtor.exe dans `%TEMP%\HAICtor-update`, lancée avec `--update-restart`
  (`UpdateRestartRequest`), qui attend la fin de l'ancien HAICtor, lance l'installeur en /VERYSILENT puis relance
  HAICtor et se ferme à l'apparition de sa fenêtre. Repli si la copie échoue : installeur en /SILENT à la sortie.
  Visible seulement à partir de la mise à jour qui part d'une 2.2.5. Validé par Jean à l'usage le 2026-12-10 : fenêtre
  présente du clic jusqu'à la nouvelle fenêtre de HAICtor, étapes Fermeture / Installation / Redémarrage, message et
  bouton "Relancer HAICtor" en cas d'échec.

## Fichiers .jsonl de Claude Code (état, contexte, sous-agents)
- Relié : état "en cours" / "en attente de réponse" et jauge de contexte de chaque session active, lus dans `<config>\projects\<dossier encodé>\<id>.jsonl` (`src\HAICtor.Core\Transcripts`). Dossier encodé : tout caractère autre qu'une lettre ASCII ou un chiffre devient `-`. Dossier de config : `CLAUDE_CONFIG_DIR` de l'environnement de la session, sinon `%USERPROFILE%\.claude`.
- Sous-agents et tâches : affichés dans l'onglet Sous-agents du volet droit (`src\HAICtor\Panels\SubagentsPanel.xaml`). Le détail d'un sous-agent lit son fichier propre (`<id>\subagents\agent-*.jsonl`, `.meta.json`), retrouvé par l'identifiant d'agent ou, tant qu'il tourne, par l'outil qui l'a lancé (`toolUseId` du `.meta.json`).
- Session arrêtée : volet rempli par le fichier .jsonl lu pour son historique. Un sous-agent encore en cours dans le fichier y est "Arrêté", à l'heure de la dernière ligne d'état.
- Une demande d'autorisation d'outil en attente n'apparaît pas dans le fichier : elle est donnée par les hooks (voir "Jauges 5 h et semaine"). L'état affiché fusionne les deux sources (`src\HAICtor.Core\Activity\SessionActivity.cs`) : autorisation en attente, sinon la source la plus récente.

## Jauges 5 h et semaine
- Source confirmée dans Claude Code 2.1.260 (installé) : l'entrée JSON de la barre d'état (statusLine) contient `rate_limits.five_hour` et `rate_limits.seven_day`, chacun avec `used_percentage` (0 à 100) et `resets_at` (secondes Unix). Présent seulement pour un abonnement Claude.ai, après la première réponse, et seulement pour une fenêtre active. Elle contient aussi `context_window.used_percentage` (contexte exact).
- Relié : chaque session lancée par HAICtor reçoit `--settings <dossier local>\claude-settings.json` (barre d'état et hooks qui appellent `HAICtor.Relay.exe`, livré à côté de HAICtor.exe) et les variables `HAICTOR_SESSION` / `HAICTOR_RELAY_DIR`. Le relais écrit `%LOCALAPPDATA%\HAICtor\relay\<session>\status.json` et `events.jsonl`, suivis par `RelayMonitor`. La configuration de Claude Code de l'utilisateur n'est pas modifiée, la barre d'état de HAICtor remplace la sienne dans ces sessions seulement.
- Jauges dans la barre d'état en bas de la fenêtre (`src\HAICtor\Panels\UsageBar.xaml`) : dernière lecture toutes sessions confondues, masquées tant qu'aucune n'est connue, remise à 0 % une fois l'heure de remise à zéro passée.
- Barre compacte (2026-12-23, à valider par Jean à l'usage) : jauges en détail pour le seul fournisseur de la session affichée, les autres en pastilles (5 h / semaine si les deux sont connues, sinon limite la plus haute, détail au survol). La limite la plus haute détermine la couleur et l'ordre. Au plus 3 pastilles hors alertes puis "+N", RAM en "session / total". Fenêtre étroite : les pastilles passent à la ligne.
- Source principale depuis 0.0.5 : service d'utilisation du compte, comme l'application Claude (`src\HAICtor.Core\Usage`). `GET https://api.anthropic.com/api/oauth/usage`, en-têtes `Authorization: Bearer <claudeAiOauth.accessToken de <config>\.credentials.json>` et `anthropic-beta: oauth-2025-04-20`. Réponse : `five_hour` et `seven_day` (et `seven_day_opus`, `seven_day_sonnet`, `extra_usage`... ignorés), chacun `{utilization (0 à 100), resets_at (ISO 8601 ou null)}` ou null. Point d'accès non documenté par Anthropic, format repris de projets open source (cship, claude-usage) : peut changer sans préavis. Interrogé à l'affichage de la fenêtre, toutes les 60 s et à la fin d'une réponse (passage "en cours" à "en attente" par les hooks, au plus un appel toutes les 10 s). Jeton absent ou expiré : aucun appel. Erreur (réseau, 401, 429, réponse illisible) : dernière valeur gardée, attente de 2 min doublée jusqu'à 30 min (ou le délai `Retry-After` s'il est plus long). La barre d'état du relais ne sert qu'en secours : avant la première lecture du compte réussie, ou si celle-ci date de plus de 10 min et que la barre d'état est plus récente.
- Nettoyage des dossiers du relais (`src\HAICtor.Core\Relay\RelayCleaner.cs`) : dossier supprimé avec la session, et au démarrage dossiers orphelins supprimés et `events.jsonl` de plus de 1 Mo ramené à ses 256 derniers Ko (lignes entières). Un dossier écrit depuis moins de 10 minutes n'est jamais touché (session lancée par une autre instance de HAICtor, faute d'instance unique). Fichier verrouillé : laissé tel quel, repris au démarrage suivant.

## Notifications des sessions en attente
- Relié : notification Windows quand une session active passe d'"en cours" à "en attente" (autorisation, question, ou fin du tour), décidée par `src\HAICtor.Core\Notifications\WaitingNotifier.cs` (1,5 s de calme exigé, regroupement au plus 5 s après la première), affichée par l'icône de la zone de notification (`src\HAICtor\Notifications\TrayNotificationDisplay.cs`). Réglage dans Paramètres, activé par défaut.
- Une question posée par Claude Code est reconnue par les hooks (outils AskUserQuestion / ExitPlanMode, notifications d'attente autres que idle_prompt) et par l'écran du terminal (menu qui remplace la saisie et finit par une ligne d'aide "... Esc to cancel") : sinon le texte dit "a terminé et attend votre réponse".

## Prérequis
- Claude Code : installation par le paquet winget officiel `Anthropic.ClaudeCode` (éditeur Anthropic PBC). Dernière version lue sur https://downloads.claude.ai/claude-code-releases/latest, car le paquet winget a du retard (2.1.318 contre 2.1.323 le 2026-11-13). Une installation faite hors winget (script d'Anthropic, dans `.local\bin`) se met à jour par `claude update`.
- Git, Node.js et GitHub CLI s'installent pour la machine : la demande d'élévation de Windows (UAC) peut apparaître pendant l'installation.
- Comparaison de versions : seuls les nombres présents dans les deux versions comptent (2.56.0 de `git --version` = 2.56.0.4 de winget).
- Outil sans dernière version connue (ni winget ni adresse propre) : affiché "inconnue", état "Installé".
- Mistral Vibe (2.9.7) : uv supprime une partie des lanceurs puis s'arrête si l'un d'eux tourne (cause supposée du `vibe.exe` disparu le 2026-12-21, non confirmée). HAICtor libère donc Vibe avant (`SessionManager.FreeVibeAsync`, `UpdateGate`). Une mise à jour lancée dans un terminal n'est pas protégée, l'état "Installation incomplète" la rattrape. À valider par Jean à l'usage : mise à jour de Vibe avec une session Mistral au repos ouverte, puis avec une session qui travaille (refus).

## Reprise des données de l'ancien nom HAIC (2.2.7, LegacyDataMigration)
- Au démarrage, avant le journal : `%APPDATA%\HAIC` et `%LOCALAPPDATA%\HAIC` déplacés vers les dossiers HAICtor (fichier déjà présent côté HAICtor gardé, fichier verrouillé laissé pour le démarrage suivant), `haic-*.log` renommés `haictor-*.log`, `haic.vivant` supprimé, historique Claude Code des sessions libres des groupes (`projects\<chemin encodé>`) rattaché au nouveau dossier, dans le dossier de config de HAICtor et celui par défaut. Synchronisation : documents `haic/` du dépôt déplacés sous `haictor/`, base reportée.
- Non repris : sessions de l'application Claude rattachées aux sessions libres des groupes (ancien chemin gardé, HAICtor ne réécrit pas les fichiers de l'application), dossiers `CLAUDE_CONFIG_DIR` des environnements, anciens chemins dans `stats.db`, champ `cwd` des .jsonl déplacés.
- Poste resté sur une version d'avant 2.2.7 : peut recréer `haic/` dans le dépôt de synchronisation, supprimé de nouveau par un poste à jour. Ses changements de réglages ne passent pas tant qu'il n'est pas mis à jour.
- TwinCATPlus d'avant sa mise à jour cherche `HAIC\Echanges\Sessions\haic.vivant` : il ne voit plus HAICtor et passe par Claude Code seul.
- Validé par Jean à l'usage le 2026-12-21, sur un poste encore en HAIC : dossiers HAIC disparus après le premier démarrage, réglages, groupes, alarmes et statistiques présents, historique d'une session libre de groupe repris.
- Retirer la reprise (LegacyDataMigration, `LegacyDataFolderName`, `LegacyHeartbeatName`, `LegacyHaictorFolder`) quand tous les postes seront en 2.2.7 ou plus.

## Barre de session (mode, modèle, effort, contexte)
- Le nombre d'appuis suppose que le mode auto fait partie du cycle de Maj+Tab (manuel, accepter les modifications, plan, auto). Si un compte n'a pas le mode auto, le cycle est plus court et la barre se trompe jusqu'au prochain message, où le mode lu dans le .jsonl la corrige.
- Un Maj+Tab tapé directement dans le terminal n'apparaît dans la barre qu'au message suivant (seules les lignes "user" du .jsonl portent le mode).
- `--permission-mode` n'est pas passé en mode Manuel (valeur par défaut de HAICtor) : Claude Code garde le `defaultMode` de ses réglages. Si ce `defaultMode` n'est pas manuel, la barre affiche Manuel jusqu'au premier message (mode lu dans le .jsonl), et un choix Manuel fait exprès dans HAICtor ne le remplace pas.
- Le modèle et l'effort changés par `/model` ou `/effort` tapés dans le terminal ne sont pas relus : la barre garde le dernier choix fait dans HAICtor.

## Barre latérale : déplacement par glisser-déposer
- Validé par Jean à l'usage le 2026-12-21 : pendant le glisser d'une session près du bord haut ou bas de l'arborescence, défilement automatique jusqu'au projet hors écran, arrêt au centre, à la sortie de l'arbre et au dépôt.

## Barre latérale : archivage des sessions
- Une session restaurée dans HAICtor reste archivée dans l'application Claude (ses fichiers ne sont jamais modifiés).
- L'état replié ou déplié de la rubrique "Archivées" n'est pas mémorisé : repliée à chaque démarrage.
- Sessions archivées supprimées par l'action rapide revue-sessions-archivees (fichiers .jsonl et vibe-threads à la corbeille) : retirées de l'arborescence au démarrage suivant, Mistral compris depuis 2.7.1. Validé par Jean à l'usage le 2026-12-21.

## Barre latérale : recherche dans les conversations
- Validé par Jean à l'usage le 2026-12-10 : affichage de l'extrait sous la session (italique atténué, une ligne coupée, texte entier en info-bulle).
- Recherche par début de mot (FTS5) alors que celle des noms trouve n'importe quelle partie du nom : "voyeur" trouve une session nommée "Convoyeur" mais pas une conversation qui contient "convoyeur".
- Seules les sessions encore présentes dans les dossiers lus par les statistiques sont trouvées. Un message reste trouvable tant que le .jsonl existe : un fichier supprimé par Claude Code (nettoyage des anciennes sessions) garde ses textes dans la base.
- Message envoyé il y a moins de 30 s : trouvé au passage suivant de l'indexation (ou dès la fin de la réponse).
- Textes des sous-agents et résultats d'outils non cherchés.

## Barre latérale : pastilles d'état des sessions
- Validé par Jean : un environnement replié montre aussi la pastille la plus urgente de ses sessions, comme un groupe ou un projet. Un élément sans session n'a pas de pastille, un élément déplié non plus (ses sessions sont visibles).

## Vue des modifications (onglet "Modifications")
- Fichiers non suivis lus par HAICtor (pas par `git diff --no-index`) : non affichés au-delà de 1 Mo ou s'ils sont binaires. Aucune limite de taille pour le diff des fichiers suivis.
- Surveillance du dossier de la session seulement : un `.git` placé ailleurs (git-dir séparé) n'est pas surveillé, un commit fait hors du dossier ne relance pas la lecture (bouton Actualiser).
- La lecture ne tourne que pour la session affichée. Les commentaires non envoyés sont perdus à l'arrêt de la session.

## Onglet Fichiers (aperçu)
- Markdown, PDF et HTML exigent le runtime WebView2 : sans lui, un message et le bouton Ouvrir.
- Markdown de plus de 1,5 Mo affiché en texte brut.
- Mermaid 11.4.1 livré dans Ressources\Preview : à mettre à jour à la main.
- Changement de thème : la page Markdown affichée n'est reprise dans le nouveau thème qu'à la relecture suivante (autre fichier, changement d'onglet).
- Lien Markdown avec ancre (#section) vers un autre fichier : le fichier s'ouvre en haut.
- Fenêtre du navigateur (WebView2) au-dessus des éléments WPF : masquée pendant la visionneuse d'images.
- Clic droit "Copier" sur les images (fil, pièces jointes, résultats d'outils, visionneuse, onglet Fichiers) : copie en taille réelle. À valider par Jean à l'usage : ouverture du menu à la souris dans chacun de ces endroits, y compris sur une image prise dans une sélection de texte, puis collage dans un autre logiciel.

## Vue mémoire
- Dossiers surveillés seulement s'ils existent à l'affichage ou à l'actualisation : un dossier `memory` créé ensuite n'est vu qu'à la relecture suivante (bouton Actualiser, ou changement d'un CLAUDE.md du projet).
- Chemins de plus de 200 caractères (nom de dossier raccourci par Claude Code) : mémoire non recherchée.
- L'onglet suit la session affichée en cours d'exécution seulement, comme Modifications.
- Fichiers coupés au-delà de 1 000 000 de caractères.
- Toute modification d'un autre `.md` du dossier de travail (README.md...) relance aussi la lecture, sans conséquence.
- Après un changement de langue, le libellé du nœud "Mémoire" n'est mis à jour qu'à la relecture suivante.
- L'ouverture d'un fichier passe par l'association de fichiers de Windows.
- La fenêtre du CLAUDE.md global n'est pas modale : plusieurs peuvent être ouvertes.

## Volet terminal (onglet "Terminal")
- Une commande sur plusieurs lignes passe par le collage (bracketed paste) : PowerShell (PSReadLine) la reçoit en un bloc, Windows PowerShell sans PSReadLine récent peut l'exécuter ligne par ligne.
- Le shell démarre en 80 x 24 tant que l'onglet n'a pas été affiché, puis prend la taille du volet.

## Compactage en arrière-plan
- Choix retenu : HAICtor copie le fichier .jsonl de la session sous un nouvel identifiant (dans le même dossier de
  projet), puis lance sans fenêtre `claude -p /compact --resume <copie> --model <modèle>` dans le dossier et avec les
  variables de la session. La session d'origine n'est jamais touchée et continue pendant ce temps. Le résumé est lu
  dans la ligne `isCompactSummary` ajoutée à la copie. A défaut, un second lancement `-p` demande un résumé explicite
  (sortie texte). La copie est supprimée à la fin.
- Pourquoi : `/compact` dans la session elle-même la bloque pendant tout le résumé. `--fork-session` crée aussi une
  nouvelle session mais laisse le choix de l'identifiant et du fichier à Claude Code, la copie garde tout sous le
  contrôle de HAICtor (annulation, suppression, essais avec un faux Claude Code).
- Bascule sur place (depuis le 2026-11-19) : la session garde sa ligne de l'arbre, son nom (figé, le titre de la
  nouvelle conversation ne le remplace pas), ses choix et la saisie en cours. Claude Code y est arrêté (Job Object)
  puis relancé sur un nouvel identifiant. La conversation d'avant est rangée dans les sessions archivées sous
  "<nom> (avant compactage)", reprenable. Le texte de reprise (résumé et échanges faits pendant le résumé) est collé
  au premier hook SessionStart. Avant : nouvelle session "<nom> (compactée)" à côté, nom encore géré pour les
  anciennes sessions (SessionNames.Compacted).
- Bascule par reprise (depuis le 2026-12-02) : Claude Code est arrêté, HAICtor écrit à la fin du .jsonl de la
  session une ligne `compact_boundary` puis une ligne `isCompactSummary` (CompactionLines), puis relance `--resume`
  sur le **même** identifiant. Le message de l'utilisateur part seul, le résumé n'est plus collé. Plus d'archive
  "<nom> (avant compactage)" ni de nouvel identifiant pour les nouvelles bascules. Raison : le groupe d'onglets
  Claude in Chrome est lié à l'identifiant de session, la relance sur un nouvel identifiant le perdait en pleine
  session de debug.
- Essais du 2026-12-02 (Claude Code 2.1.334, pseudo-console, sessions jetables) : `/clear` perd le groupe Chrome
  (nouvel identifiant), `/compact` et arrêt puis `--resume` du même identifiant le gardent. Reprise avec les deux
  lignes écrites à la main : contexte de 132 800 à 61 700 jetons, contenu d'avant oublié, résumé lu. Claude Code
  ajoute à la reprise un assistant `<synthetic>` "No response requested.", déjà masqué par le chat.
- Lignes minimales acceptées : frontière avec `parentUuid` null, `logicalParentUuid` = uuid de la dernière ligne,
  `compactMetadata` {trigger "manual", preTokens}. Résumé avec `parentUuid` = uuid de la frontière,
  `isCompactSummary` et `isVisibleInTranscriptOnly`. cwd, sessionId, version, gitBranch, userType, entrypoint repris
  de la dernière ligne de la conversation. Format non documenté : à revérifier à chaque nouvelle version de Claude Code.
- La relance suit l'arrêt sans attendre la fin des processus : le contrôle "session ouverte ailleurs" est sauté pour
  cette relance (le processus arrêté peut encore être listé). Écriture du .jsonl réessayée 2 s s'il reste verrouillé.
  Échec d'écriture : message d'erreur, la session est reprise sans compactage.
- A vérifier en vrai : bascule dans HAICtor sur une session avec un groupe Chrome ouvert.
- Depuis le 2026-11-19, comme le compactage automatique de Claude Code : aucune question ni bandeau pendant le
  résumé, bouton Compacter grisé, bascule d'elle-même dès que la session est au repos (fin du tour en cours), chat
  de la nouvelle session ouvert sur "Conversation compactée". Seul un échec s'affiche (bandeau avec Ignorer). La
  session regardée reste affichée quand la session compactée n'est pas celle-là. Plus d'annulation ni de refus de
  la bascule. Raison : la question laissée sans réponse laissait la session grossir jusqu'au compactage bloquant de
  Claude Code (autoCompactWindow 200 000, HAICtor à 70 %).
- Depuis le 2026-12-01 : pastille d'état en haut à droite du bouton Compacter (verte pulsée pendant le résumé,
  bleue résumé prêt). Résumé prêt, le bouton est réactivé et fait la bascule sans message, tout de suite si la
  session est au repos, sinon à la fin du tour (bouton grisé en attendant). Raison : le bouton restait grisé tant
  qu'aucun message n'était tapé dans HAICtor, sans rien qui l'explique.
- Constaté le 2026-11-16 (session Machine du 16/11 08:32) : le compactage était parti tout seul, sur l'estimation du
  contexte tirée de l'historique (145 804 jetons sur une fenêtre supposée de 200 000, soit 73 %, au lieu de 15 % sur
  1 million). Corrigé : seul le remplissage mesuré par Claude Code (barre d'état) déclenche le compactage automatique.
- Un /clear dans la session change son identifiant Claude : HAICtor l'enregistre, le compactage part du nouveau
  fichier.
- Historique gardé (depuis le 2026-11-30, 1.4.1) : la session retient les identifiants de ses conversations d'avant
  (EarlierClaudeSessionIds), remplis par les bascules d'avant le 2026-12-02. Au lancement et dans l'historique, la
  plus récente est relue de son .jsonl, les autres par la ligne "Afficher la conversation précédente". Fil d'avant
  sans retour en arrière. Un /clear vide la liste. Depuis la bascule par reprise, le chat relit le même .jsonl,
  conversation d'avant comprise, à la même distance du bas. A vérifier en vrai : position de lecture rétablie quand
  l'utilisateur était remonté.
- Format actuel de /compact : ligne `compact_boundary` dont `compactMetadata.preservedMessages.uuids` désigne les
  derniers messages gardés tels quels, puis la ligne `isCompactSummary`. HAICtor reprend ces messages dans le texte de
  reprise et remplace dans le résumé l'identifiant de la copie par celui de la session.
- Hors périmètre : les balises `<pasted_content>` d'un long collage ordinaire restent affichées dans sa bulle.
- Le Claude Code invisible est placé dans un Job Object juste après son démarrage (Process.Start ne crée pas le
  processus suspendu) : un enfant créé dans les premières microsecondes échapperait au job, en pratique
  l'interpréteur de commandes ne lance node qu'après son initialisation.

## Synchronisation des réglages (onglet "Synchronisation" des Paramètres)
- Git introuvable : la synchronisation échoue avec le message de git, sans test préalable dédié.

## Source commune des agents (CDC\CDC_Source_Commune_Agents.md, 2.9.11)
- Vérifié avec les trois agents, sur un profil temporaire et un faux serveur (Claude Code 2.1.357, Codex 0.180.0, Vibe 3.2.8) : consigne commune reçue par chacun, consigne changée reçue au lancement suivant, règle filtrée chargée par Claude Code seulement à la lecture d'un fichier concerné, fichiers d'origine rétablis à l'identique.
- À valider par Jean à l'usage : activation sur un vrai profil (qualité du découpage proposé), sessions réelles des trois agents, approbation du hook de Codex par /hooks (sans elle, Codex ne reçoit que la phrase de renvoi d'AGENTS.md), activation sur un second poste.
- À valider par Jean à l'usage : HAICtor.exe --sync, HAICtor ouvert puis fermé. Seule la synchronisation qu'elle lance est couverte par les tests, la commande complète travaille sur les vrais dossiers du poste.
- Plugins et mémoire vérifiés de la même façon : profil temporaire activé par HAICtor, skills, commandes, serveur MCP, mémoire et choix par projet reçus par les trois agents, retour en arrière complet.
- À valider par Jean à l'usage : partage des plugins et de la mémoire sur un vrai profil, publication d'une correction faite par un agent, second poste. Codex : l'écriture dans la mémoire et dans un plugin, hors de son dossier de travail, demande sans doute une autorisation. Avec le modèle d'essai, Codex ne liste que le nom des skills, sans leur description : à regarder avec un vrai modèle et tous les plugins.
- Limites acceptées des plugins : un plugin placé à la racine de son dépôt est publié sans que sa version augmente. Le choix par projet n'est qu'une consigne pour Codex et Vibe.
- Mettre HAICtor à jour sur tous les postes avant la première synchronisation d'une source commune.
- Limites acceptées : pendant une synchronisation demandée par --sync, les autres commandes de pilotage attendent. Une règle ajoutée HAICtor fermé entre dans le renvoi de Claude Code au lancement suivant ou à la synchronisation suivante. Un ancien hook qui injecte les consignes d'un autre agent n'est pas détecté sur un second poste activé sans proposition. La désactivation sur un poste renvoie son CLAUDE.md d'origine aux autres postes par la synchronisation.

## Connexions de Claude Code et de GitHub (écran Connexions, bandeau de session)
- Fenêtre des prérequis non modale : après l'installation de Claude Code ou de GitHub CLI, rien ne propose la connexion avant le prochain démarrage de HAICtor.

## Sessions partagées avec l'application Claude
- Une session déplacée vers un autre projet dans HAICtor garde l'ancien dossier dans le fichier de l'application, qui n'est jamais réécrit.
- Le dossier des sessions de l'application est celui qui contient la session la plus récente : avec plusieurs comptes sur le poste, les sessions de HAICtor sont inscrites dans le compte utilisé en dernier.
- Seules les sessions du dossier de config par défaut (`%USERPROFILE%\.claude`) sont partagées : un environnement avec `CLAUDE_CONFIG_DIR` n'est ni inscrit ni utilisé pour ranger une session de l'application.

## Sessions demandées par d'autres logiciels (CDC\CDC_Demandes_Session.md)
- Fermeture par dossier : seules les sessions ouvertes sur demande depuis le dernier démarrage de HAICtor sont reconnues (liste en mémoire, perdue à la fermeture de HAICtor).

## Réflexion, tâches et /clear
- Après un /clear, le fichier de l'application Claude (sessions partagées) garde l'ancien identifiant : la session
  s'y ouvre sur la conversation d'avant le /clear.
- Lignes de l'ancien fichier .jsonl encore en lecture au moment du /clear : ignorées (moniteur remplacé).

## Questions dans le chat (AskUserQuestion, ExitPlanMode)
- Sens inverse non traité : une question répondue dans HAICtor reste affichée dans l'application Claude (Claude Code ne lui dit pas que le hook a répondu).
- Écart "menu du terminal sans pointeur" (2026-12-07, une image isolée en plein tour, écran non connu) : signalé seulement si l'écran reste 2 s, avec sa ligne d'aide dans le journal. S'il revient, lire cette ligne : un panneau sans choix ("Esc to close", "Esc to go back") est à exclure de la détection des menus, pas un écart de format.
- Corrigé le 2026-12-10 (2.3.5) : une session libre du groupe Chariot_v3 restait "En cours" sans rien faire, Claude Code attendant la confiance du dossier (dossier HAICtor\Groupes jamais approuvé après le passage de HAIC à HAICtor), sans carte ni bandeau. Filet `StartupScreen` : écran avec du texte, sans saisie ni menu lisible 10 s après le lancement, compté comme question jusqu'au retour de la saisie (session en attente, bandeau du terminal). Un écran du premier lancement met aussi la session en attente au lieu de "En cours". Validé par Jean à l'usage le 2026-12-21. Au premier cas, relever dans le journal "Écran de démarrage non reconnu" le texte de l'écran pour que la carte de confiance le lise (l'exemple `menu-trust.txt` des tests est peut-être dépassé).
- Corrigé le 2026-12-13 (2.4.1), écrans relevés sur Claude Code 2.1.346 en pseudo-console (échantillons `tests\HAICtor.Tests\Samples\2.1.346`) : l'aide des menus est en minuscules ("enter to confirm · esc to cancel", aussi "esc to close" et "esc to go back") depuis 2.1.345, plus aucun menu n'était reconnu. L'aide est cherchée sans la casse, sauf "esc to interrupt" de la barre du bas pendant un tour. Les menus ouverts par une commande ont un trait "▔" au-dessus d'eux, pris comme le trait "─". Confirmation du retour en arrière : "Restore to the point before you sent this message:" (ancien texte gardé), libellés des options inchangés, et le menu n'est lu que sous le dernier trait (il s'affiche sous la conversation, dont les messages commencent aussi par "❯"). Le récapitulatif d'une question n'a plus le titre "Review your answers" mais a une ligne d'aide.
- Relevé le 2026-12-22 sur Claude Code 2.1.355 (échantillons `tests\HAICtor.Tests\Samples\2.1.355`), tout est lu sans modification : premier lancement (thème, connexion, notes de sécurité, clé API, confiance du dossier avec son nouveau titre "Trust this folder?", serveur MCP du projet), /model et retour en arrière. Non relevés sur cette version : réglage du terminal du premier lancement, question et son récapitulatif, retour en arrière avec du code modifié.
- Corrigé le 2026-12-22, à valider par Jean à l'usage : dictée jamais démarrée dans HAICtor ("Claude Code n'a pas commencé l'écoute"), Claude Code 2.1.355 affichant "listening…" sous la saisie, à droite de la barre d'état (capture de Jean). Les deux emplacements sont lus, au-dessus et en dessous. "No speech detected." est cherché aux deux aussi, sans avoir été relevé en dessous. Même échec le 2026-12-21 à 10:49 sur 2.1.353, alors que d'autres dictées marchaient ce jour-là : ce qui choisit l'emplacement n'est pas connu.
- `ValidatedVersion` reste à 2.1.327 : dictée non relevée depuis (il faut un micro et le compte Claude). À valider par Jean sur 2.1.355 : dicter une phrase, la voir s'écrire dans la saisie avec le niveau du micro, puis une dictée sans parler. 
- Validé par Jean à l'usage le 2026-12-21 sur 2.1.346 : carte de confiance d'un dossier neuf, retour en arrière depuis une bulle du chat (conversation, code, les deux).

## Sessions libres d'un groupe
- Modèle : chaque groupe porte un projet caché (jamais enregistré dans workspace.json) dont l'identifiant et celui de son unique environnement sont ceux du groupe. Le fichier des sessions ne change pas de format, une session libre y est notée avec l'identifiant du groupe comme projet et comme environnement.
- Messages de suppression d'un groupe : ils parlent encore des "dossiers de ses projets", y compris pour le dossier des sessions libres.
- Filtres : le filtre par projet ou par environnement écarte les sessions libres, le filtre par groupe les garde.
- Renommer un groupe ne déplace pas son dossier (nommé par l'identifiant du groupe, pas par son nom).

## Rappels
- Un changement de langue ne retraduit pas un bandeau déjà affiché (titre "Rappel de ..." calculé à la sonnerie).

## Zone de saisie du chat : menu /, @fichier, historique, raccourcis
- Liste des commandes intégrées écrite dans HAICtor (BuiltInCommands) : à tenir à jour avec les versions de Claude Code.
- Listes "/" et "@" gardées 30 s : une commande, un skill ou un fichier ajouté entre-temps apparaît au plus 30 s après.
- Parcours sans git limité à 20 000 entrées.
- Ctrl+N, Ctrl+Tab, Ctrl+F et Ctrl+Maj+F sont pris par la fenêtre avant le terminal : ils n'arrivent plus à Claude Code dans le terminal affiché.
- Recherche dans la session (Ctrl+F) : paramètres et résultats des outils (onglet Commandes) et messages antérieurs pas encore chargés non cherchés. Texte d'étape coupé par "..." surligné seulement dans sa partie visible.
- Recherche dans la session : à essayer dans HAICtor sur une longue conversation (défilement vers une occurrence lointaine, blocs repliés, frappe pendant un tour).
- Ctrl+Tab parcourt les sessions ouvertes dans l'ordre de l'arbre, pas dans l'ordre de leur dernière consultation.

## Limites connues du terminal
- Mémoire : la mémoire de conhost / OpenConsole (hôte de la pseudo-console) n'est pas comptée dans le job.
- Le rapport des actions souris (modes 1000 à 1006) n'est pas géré : la souris sert seulement à la sélection.
- Pas de réagencement (reflow) des lignes au redimensionnement : la pseudo-console redessine l'écran.
- Curseur non clignotant.

## Statistiques d'utilisation
- Tarifs lus chaque jour dans la liste de LiteLLM (depuis 2.9.7). La table de `ModelPricing` ne sert plus que de secours, à compléter de temps en temps.

## Journal (%LOCALAPPDATA%\HAICtor\logs)
- Tâches lancées sans attente : passées par `Forget()` (`src\HAICtor.Core\Diagnostics\TaskLogging.cs`), qui note leur échec dès qu'il se produit ("Tâche de fond en échec", au nom de l'appelant). Une annulation n'est pas notée.
- Relais : erreurs notées dans `relay-AAAAMMJJ.log` du dossier racine du relais (%LOCALAPPDATA%\HAICtor\relay).
- Durées mesurées (lignes "début" / "fin (N ms)") : démarrage jusqu'à la fenêtre prête, lancement d'une session, premier passage de l'indexation des statistiques, synchronisation de la configuration, compactage, première lecture du .jsonl d'une session.

## Dictée vocale (CDC\CDC_Dictee_Vocale.md)
- Sessions Mistral (2026-12-23) : dictée de Vibe par ACP (`_voice/transcribeStart` / `Stop` / `Cancel`, texte par `_voice/transcriptionDelta`, réponse d'arrêt sans texte), activée par `VIBE_VOICE_MODE_ENABLED` pour les seules sessions HAICtor. Pas de niveau du micro, réglage de langue sans effet. Protocole et micro essayés par script (Vibe 3.2.8). À valider par Jean à l'usage : bouton maintenu, clic / clic, raccourci, mot clé, dictée pendant un tour, derniers mots gardés après le relâchement, et le coût dans la consommation du compte Mistral.
- Validé par Jean à l'usage le 2026-12-10 : dictée au vrai micro, bouton maintenu, clic / clic, raccourci, dictée pendant un tour, texte sur plusieurs lignes, fin sans parole. Verr. Maj comme raccourci : la touche retrouve bien son état d'avant.
- Micro refusé par Windows ou absent : relever le message réel de Claude Code pour le reprendre sous la saisie (aujourd'hui, message générique qui renvoie au terminal).
- Pas de test automatique du raccourci clavier : l'appui simulé sur Verr. Maj toucherait le clavier du poste.

## Annonce vocale et mot clé (CDC\CDC_Annonce_Vocale.md)
- Licences des fichiers téléchargés à l'activation (jamais livrés avec l'installeur) : Piper (MIT, utilise espeak-ng sous GPL v3, exécuté comme programme séparé), voix siwis (CC BY 4.0), tom et upmc (voir la fiche de chaque voix sur rhasspy/piper-voices), lessac, amy et alba (voir leur fiche), Vosk (Apache 2.0), modèles small fr et en (Apache 2.0). À relire avant une diffusion hors du poste de Jean.
- Validé par Jean à l'usage le 2026-12-21 : voix et volume de l'annonce, délai de la phrase du résumé (20 s), annonce abandonnée pendant une visio (micro pris) et en mode "Ne pas déranger" (Windows 11 : vérifier que SHQueryUserNotificationState le signale bien).
- Corrigé le 2026-12-10 : l'annonce vocale partait même quand la session annoncée était déjà affichée et au premier plan. `WaitingAnnouncer` reçoit maintenant `IsInView` et écarte au moment de parler les sessions affichées dans la fenêtre active (fenêtre réduite ou non visible : toutes les sessions sont annoncées). Validé par Jean à l'usage le 2026-12-21.
- Validé par Jean à l'usage le 2026-12-21 : "Fais le point" (Ctrl+Maj+0, contenu et longueur du point lu), badge de risque et réponse suggérée sur des cartes réelles.
- Validé par Jean à l'usage le 2026-12-21 : téléchargement réel des fichiers vocaux depuis les Paramètres (Piper, voix, Vosk et modèle de la langue), progression, reprise par "Réessayer" après une coupure réseau.
- Mot clé, validé par Jean à l'usage le 2026-12-21 avec un vrai micro : "hector" bien reconnu (réglage de la sensibilité), faux réveils pendant une visio ou une conversation, charge du processeur de l'écoute continue, micro partagé avec la dictée de Claude Code, retour au premier plan depuis une autre application (Windows peut se contenter de faire clignoter le bouton de la barre des tâches), "stop" retiré de la saisie, envoi par "Hector, envoie" (reconnu d'une traite, mots bien retirés de la saisie quelle que soit l'écriture de Claude Code), arrêt sur 5 s de silence dans une pièce bruyante (le bruit de fond continu n'est absorbé qu'au bout d'une vingtaine de secondes), sons de dictée audibles au volume par défaut et pas trop forts au casque.
- Mot clé dans une session arrêtée, validé par Jean à l'usage le 2026-12-21 : relance puis dictée dès que Claude Code est prêt (pas de son entre le mot clé et le début de l'écoute pendant le démarrage), saisie gardée.
- Mot clé : libvosk.dll est chargée par chemin complet depuis le dossier des fichiers vocaux, ses DLL voisines comprises. À vérifier au premier essai réel (journal "Mot clé : écoute de ..." ou erreur de démarrage).

## Revue du code du 2026-12-10 (2.3.4) : points laissés
- `ActiveSession` et `VibeSession` : Shell, Changes, Memory, Files, `ShellRequested`, `RunInShellAsync` et leur Dispose sont identiques. Une classe de base commune est possible, non faite (ordre de construction et de libération différent entre les deux).
- Styles XAML en double (ligne de liste de FilesPanel et DiffPanel, bouton `Action` de RemindersView et ExtensionsView, `Label` des formulaires) : laissés, un dictionnaire commun ferait résoudre leur `BasedOn` sur le style classique au lieu du style Fluent.
