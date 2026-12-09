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
- Aucune `session/request_permission` en mode par défaut (modifications acceptées d'office) : à essayer en mode "demander".
- Sessions enregistrées par Vibe sous `~\.vibe\logs\session`, listées par `session/list` (identifiant, dossier, titre, date).

## Lancement et cycle d'une session

- Fournisseur choisi à la création de chaque session, dans la fenêtre de nouvelle session : Claude par défaut, Mistral Vibe en option. Un même projet peut mêler sessions Claude et Mistral.
- Le fournisseur est enregistré dans la session et ne change plus ensuite.
- Première version : fil (réponse, réflexion, étapes), jetons en direct, arborescence, reprise, autorisations, images et fichiers joints, menu des commandes et skills fourni par Vibe.
- Hors première version : dictée vocale et annonce vocale de fin de tour.
- Sessions Vibe créées hors HAICtor (terminal, application Vibe) : reprises dans l'arborescence comme celles de l'application Claude, rangées par dossier dans le projet correspondant, sinon dans "Non classées". La liste vient de `session/list` de Vibe, jamais de la lecture de ses fichiers.
- (suite à rédiger)

## Fil de chat

(à rédiger)

## Autorisations et modes

- Même sélecteur de mode que pour Claude (`PermissionMode`), avec cette correspondance :

| HAICtor | Vibe |
|---|---|
| Manuel | ask |
| Modifications acceptées | accept-edits |
| Auto | smart-approve |
| Plan | caché si Vibe n'a pas de mode équivalent (à vérifier par `session/set_mode`) |

- "auto-approve" de Vibe n'est pas proposé.
- Mode par défaut : le même réglage que pour les nouvelles sessions Claude.
- Demandes d'autorisation (`session/request_permission`) affichées dans le fil comme celles de Claude (autoriser une fois, toujours, refuser).

## Compte, jetons et jauges

(à rédiger)

## Fonctions sans équivalent Vibe

(à rédiger)

## Risques

- Vibe évolue vite (3.0 à 3.2.2 en deux mois) : les messages ACP hors spécification (`_meta`, extensions) peuvent changer.
- Windows n'est pas la plateforme principale de Vibe.

## Modifications prévues

(à rédiger)

## Décisions et questions ouvertes

### Décisions prises

- Pilotage par ACP plutôt que par terminal ou API directe : fil structuré, conforme à la règle "pas de lecture d'écran" (Jean, 2026-12-09).
- Fournisseur choisi à chaque session (Claude par défaut), pas par projet ni par environnement : un projet peut mêler les deux (Jean, 2026-12-09).
- Première version : fil de base, autorisations, images et fichiers, commandes et skills. Dictée et annonce vocales plus tard (Jean, 2026-12-09).
- Sessions Vibe créées hors HAICtor reprises dans l'arborescence comme celles de l'application Claude, par `session/list` (Jean, 2026-12-09).
- Modes : même sélecteur que Claude, correspondance Manuel / ask, Modifications acceptées / accept-edits, Auto / smart-approve, Plan caché sans équivalent, auto-approve non proposé (Jean, 2026-12-09).

### Questions ouvertes

Priorité moyenne :
1. Connexion au compte Mistral : déclenchée depuis HAICtor (connexion par navigateur via ACP) ou laissée à `vibe --setup` ?
2. Jauges : afficher la consommation Mistral (jetons de session seulement, ou quota du compte s'il est lisible) ?

Priorité basse :
3. Modèle et niveau de réflexion Vibe choisis dans la barre de session comme pour Claude ?
4. Compactage : celui de Vibe (`/compact`, seuil automatique) suffit-il, sans la bascule de HAICtor ?
