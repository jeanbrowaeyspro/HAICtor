# Cahier des charges : sessions Mistral Vibe dans HAICtor

## Objet

Ouvrir dans HAICtor des sessions Mistral Vibe à côté des sessions Claude Code : même arborescence, même fil de chat, mêmes réglages de session quand ils ont un équivalent. Première brique de la "couche fournisseur" prévue par le cahier des charges général (nom neutre vis-à-vis des fournisseurs).

## Principes retenus

- Pilotage de Vibe par ACP (Agent Client Protocol) : `vibe-acp` en sous-processus, JSON-RPC sur stdin / stdout, sans terminal ni lecture d'écran (Jean, 2026-12-09).
- Claude Code reste piloté comme aujourd'hui (ConPTY, .jsonl, hooks) : rien ne change pour les sessions Claude.
- HAICtor ne modifie pas le poste : Vibe est installé et connecté par l'utilisateur (`uv tool install mistral-vibe`, `vibe --setup`), HAICtor le détecte.

## Existant

- Lancement d'une session : `ClaudeCommandBuilder` (HAICtor.Terminal/Claude), processus dans `PseudoConsoleSession` (HAICtor.Terminal/Processes).
- Fil : `ChatViewModel.Apply(TranscriptEntry[])` alimenté par `TranscriptMonitor` (lecture du .jsonl), `ChatViewModel.ApplyRelay` pour les hooks et les autorisations (relais `HAICtor.Relay`).
- Saisie : `ChatViewModel.SendAsync` écrit dans le terminal (`ITerminalConnection.Write`).
- Modèle : `Session.ClaudeSessionId`, `EarlierClaudeSessionIds`, `AppSessionId` (application Claude), `LaunchOptions`.
- Comptes et jauges : `ClaudeAuth`, `AccountUsagePoller` (propres à Claude).
- 190 fichiers sur 632 de `src` citent Claude : la séparation se fera par interfaces au fil des besoins, pas par un renommage global.

## Essai ACP du 2026-12-09 (Vibe 3.2.2)

- `initialize` : sessions chargeables, liste, suppression, duplication, reprise, fermeture ; images acceptées ; MCP en HTTP seulement ; connexion "browser-auth" (Mistral AI Studio), déconnexion.
- Sans connexion : `session/new` refusé, "Sign in to Mistral to continue." (code -32000).
- Un tour : `agent_thought_chunk` (réflexion), `agent_message_chunk` (réponse), `tool_call` / `tool_call_update` (commande, type execute / edit, statut, diff du fichier), `usage_update` (jetons, fenêtre 400 000, débit, durée), `session_info_update` (titre), `available_commands_update` (commandes et skills).
- Fin de tour : `stopReason` et usage (76 507 jetons dont 37 376 en cache pour un tour simple).
- Aucune `session/request_permission` en mode par défaut (modifications acceptées d'office).
- Sessions enregistrées par Vibe sous `~\.vibe\logs\session`, listées par `session/list` (identifiant, dossier, titre, date).
- Réponse de `session/new` : modes (`modes.availableModes`) et options (`configOptions`) : mode, modèle (seul Mistral Large 4 sur ce compte), réflexion (low, medium, high) ; `_meta.workspace_trust` (dossier non approuvé).

## Essais du 2026-12-09, avant implémentation

- Mode "ask" (`session/set_config_option`, configId "mode") : une `session/request_permission` par commande, avec `toolCall.toolCallId` seul (le détail est dans le `tool_call` reçu juste avant) et quatre options : `allow_once`, `allow_always` (reste de la session, cette commande exacte), `allow_always_permanent` (toujours), `reject_once`. Le motif concerné est dans `_meta.required_permissions` (ex. "redirection").
- Modes de Vibe : ask, accept-edits, auto-approve, et smart-approve selon la session (absent de la première, présent ensuite). Aucun mode plan. Piège : `session/set_mode` avec un mode inconnu répond sans erreur et ne change rien.
- Piège : à la mise en mode "ask", une `config_option_update` annonçant "auto-approve" arrive avant la réponse. Seule la réponse à `set_config_option` fait foi.
- Image et fichier joints (blocs `image` en base64 et `resource` avec texte) : transmis, le modèle les voit (code du fichier lu exactement, image vue mais couleur mal reconnue sur un carré de 16 pixels : limite du modèle, pas de la transmission).
- Quota du compte : aucune méthode ACP (`account/*`, `usage` non implémentées ; `_auth/status` donne seulement l'état de connexion). La commande `/usage` envoyée comme prompt répond tout de suite, sans appel au modèle ni jeton, par un texte "Vibe plan: 0% used, resets on 1 Jan 2027.", et n'est pas gardée dans l'historique de la session.
- Reprise (`session/load` dans un nouveau processus) : historique rejoué en `user_message_chunk` (texte, image, fichier), `agent_thought_chunk`, `tool_call` complet (commande, sortie, statut), `agent_message_chunk`, `usage_update`, puis modes et options courants. Mode "ask" conservé.

## Lancement et cycle d'une session

- Fournisseur d'une session et changement en cours de session : voir `CDC_Choix_Modele_Agent.md` (le fournisseur suit le modèle choisi, plus d'entrée "Nouvelle session Mistral"). Un même projet peut mêler sessions Claude et Mistral.
- Première version : fil (réponse, réflexion, étapes), jetons en direct, arborescence, reprise, autorisations, images et fichiers joints, menu des commandes et skills fourni par Vibe.
- Hors première version : dictée vocale (ajoutée en 2.9.10, `AgentDictation`, commune avec Codex) et annonce vocale de fin de tour.
- Sessions Vibe créées hors HAICtor (terminal, application Vibe) : reprises dans l'arborescence comme celles de l'application Claude, rangées par dossier dans le projet correspondant, sinon dans "Non classées". La liste vient de `session/list` de Vibe, jamais de la lecture de ses fichiers.
- Un processus `vibe-acp` par session ouverte, lancé sans fenêtre dans le dossier de la session, arrêté à la fermeture de la session ou de HAICtor (objet de tâche Windows comme pour Claude).
- Nouvelle session : `session/new` (dossier, serveurs MCP). Reprise : `session/load`, qui rejoue l'historique dans le fil.
- Vibe absent du poste (`vibe-acp` ni dans le PATH ni dans `%USERPROFILE%\.local\bin`) : aucun modèle Mistral proposé. Vibe cherché une fois au démarrage de HAICtor.
- Prérequis (Options) : Vibe listé comme prérequis facultatif, avec son état et sa commande d'installation (`uv tool install mistral-vibe`) (Jean, 2026-12-10).
- Connexion (Options) : partie Mistral à côté de celle de Claude, état du compte (`_auth/status`), boutons de connexion (`authenticate`, "browser-auth") et de déconnexion (Jean, 2026-12-10).
- Session Mistral arrêtée : HAICtor ne lit pas les fichiers de Vibe. Fil affiché depuis la copie gardée par HAICtor (`CDC_Choix_Modele_Agent.md`), sinon relance de `vibe-acp`, qui rejoue l'historique (`session/load`).
- Nom de la session : titre donné par Vibe (`session_info_update`) quand le nom n'a pas été choisi, comme pour Claude.
- Terminal : "Afficher le terminal" ouvre l'interface texte de Vibe sur la même session (`vibe --resume`). Vibe ne tourne jamais à deux endroits : le pilotage ACP est arrêté (chat en pause) tant que le terminal est affiché, puis repris par `session/load` au retour au chat (Jean, 2026-12-10).
- Compte non connecté (`session/new` refusé) : bandeau "Se connecter à Mistral" qui lance la connexion par navigateur de Vibe (`authenticate`, méthode "browser-auth"), puis ouvre la session.

## Fil de chat

- Les messages ACP sont convertis en entrées du fil existant (`TranscriptEntry`), pour garder l'affichage, la recherche, le repliage et le résumé de tour de Claude :

| ACP | Fil HAICtor |
|---|---|
| `agent_message_chunk` | réponse, complétée en direct |
| `agent_thought_chunk` | réflexion |
| `tool_call` / `tool_call_update` | étape (commande, lecture, modification), sans diff affiché |
| `usage_update` | compteur de jetons live |
| `session_info_update` | titre de la session (si nom non choisi) |
| `available_commands_update` | menu des commandes et skills |
| fin de `session/prompt` | fin de tour, pastille bleue |

- Envoi : `session/prompt`, texte et images ou fichiers joints (blocs image et ressource). Arrêt du tour : `session/cancel`.
- Commandes slash tapées dans la saisie : envoyées telles quelles dans le prompt, Vibe les exécute.

## Autorisations et modes

- Même sélecteur de mode que pour Claude (`PermissionMode`), avec cette correspondance :

| HAICtor | Vibe |
|---|---|
| Manuel | ask |
| Modifications acceptées | accept-edits |
| Auto | smart-approve, caché quand Vibe ne le propose pas |
| Plan | caché (aucun équivalent dans Vibe) |

- "auto-approve" de Vibe n'est pas proposé.
- HAICtor n'envoie que des modes présents dans la liste de Vibe et règle le mode à chaque ouverture ou reprise, l'état affiché venant de la réponse de Vibe.
- Les deux "toujours" de Vibe (reste de la session, permanent) sont proposés tous les deux.
- Mode par défaut : le même réglage que pour les nouvelles sessions Claude.
- Demandes d'autorisation (`session/request_permission`) affichées dans le fil comme celles de Claude (autoriser une fois, toujours, refuser).

## Modèle, compactage, jetons et jauges

- Modèle et niveau de réflexion choisis dans la barre de session, dans la liste unique Claude et Mistral (`CDC_Choix_Modele_Agent.md`), appliqués par `session/set_config_option`.
- Compactage : celui de Vibe (seuil automatique, `/compact`). Pas de bascule propre à HAICtor. Le résumé s'affiche dans le fil, l'historique reste à l'écran.
- Session : jetons et occupation de la fenêtre de contexte depuis `usage_update`. Jetons du tour sur la ligne "L'agent travaille" : différence avec le cumul au début du tour (2.9.11).
- Compte : quota Mistral affiché avec les jauges du compte, à côté de celles de Claude, pas dans la barre de session (Jean, 2026-12-10). Lu par la commande `/usage` envoyée à Vibe à la fin de chaque tour d'une session Mistral (pas de jeton consommé, rien dans l'historique). Le texte "Vibe plan: N% used, resets on <date>." est analysé : s'il change de forme, la jauge est masquée, sans erreur. Jauge "Forfait Vibe" avec sa date de remise à zéro, comme les jauges 5 h et semaine.

## Fonctions sans équivalent Vibe

- Remote Control, groupe d'onglets Claude in Chrome, synchronisation avec l'application Claude, "Dupliquer ici", retour en arrière et déplacement vers un autre projet : propres à Claude, absents des sessions Mistral.
- Communs aux deux agents : notifications, mise en veille, reprise après une mise à jour, tableau de bord.
- Bascule de compactage, relais de hooks (`HAICtor.Relay`), lecture des menus à l'écran : non utilisés pour Mistral.
- Archivage : propre à HAICtor pour les sessions Mistral (pas d'application à synchroniser).

## Risques

- Vibe évolue vite (3.0 à 3.2.2 en deux mois) : les messages ACP hors spécification (`_meta`, extensions) peuvent changer.
- Windows n'est pas la plateforme principale de Vibe.

## Modifications prévues

- `Session` : propriété `Provider` (Claude par défaut pour les sessions existantes), identifiant de session Vibe.
- Nouveau dossier `HAICtor.Core/Providers/Vibe` : client ACP (processus, JSON-RPC, requêtes et notifications), conversion des messages en `TranscriptEntry`, liste des sessions Vibe pour l'arborescence.
- Le chat garde son interface d'envoi (`ISessionConsole`), implémentée par la session Vibe : message validé vers `session/prompt`, Échap vers `session/cancel`. Réglages par `ISessionOptionsTarget` (mode, modèle, réflexion par `set_config_option`) au lieu de Maj+Tab, /model, /effort.
- Interface `IRunningSession` (chat, vue, barre, onglets) commune aux sessions Claude et Mistral, `SessionManager.Vibe.cs` pour le lancement, l'état et l'arrêt.
- Menus de l'arborescence : "Nouvelle session Mistral", détection de Vibe.
- Jauge "Forfait Vibe" dans la barre de session, à côté du contexte.
- Traductions dans `FrenchCatalog.cs`, tests des classes du client ACP et de la conversion avec un faux `vibe-acp`.
- Évolutions du 2026-12-10 : titre de Vibe vers le nom de la session (`AcpTranscript.TitleChanged`), terminal de Vibe (`vibe --resume <id>` dans un pseudo-terminal, pilotage ACP arrêté puis repris), Vibe dans les prérequis et la connexion des Options, jauge du forfait déplacée vers `UsageBar`. Le reste (liste unique, changement de fournisseur) : `CDC_Choix_Modele_Agent.md`.

## Décisions et questions ouvertes

### Décisions prises

- Pilotage par ACP plutôt que par terminal ou API directe : fil structuré, conforme à la règle "pas de lecture d'écran" (Jean, 2026-12-09).
- Fournisseur choisi à chaque session (Claude par défaut), pas par projet ni par environnement : un projet peut mêler les deux (Jean, 2026-12-09). Depuis le 2026-12-10, il suit le modèle choisi et peut changer en cours de session (`CDC_Choix_Modele_Agent.md`).
- Terminal de Vibe affiché à la demande, pilotage ACP en pause pendant ce temps. Vibe dans les prérequis et la connexion des Options (Jean, 2026-12-10).
- Première version : fil de base, autorisations, images et fichiers, commandes et skills. Dictée et annonce vocales plus tard (Jean, 2026-12-09).
- Sessions Vibe créées hors HAICtor reprises dans l'arborescence comme celles de l'application Claude, par `session/list` (Jean, 2026-12-09).
- Modes : même sélecteur que Claude, correspondance Manuel / ask, Modifications acceptées / accept-edits, Auto / smart-approve, Plan caché sans équivalent, auto-approve non proposé (Jean, 2026-12-09).
- Connexion au compte Mistral lancée depuis HAICtor par la connexion navigateur de Vibe (Jean, 2026-12-09).
- Jauges : jetons de session et quota du compte Mistral dès la première version (Jean, 2026-12-09).
- Modèle et niveau de réflexion dans la barre de session (Jean, 2026-12-09).
- Compactage laissé à Vibe, sans bascule HAICtor (Jean, 2026-12-09).

### Questions ouvertes

Questions ouvertes : aucune
