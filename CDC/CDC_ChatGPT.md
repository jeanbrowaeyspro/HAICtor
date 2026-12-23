# Cahier des charges : ChatGPT (sessions Codex) dans HAICtor

## Objet

Ouvrir dans HAICtor des sessions Codex, l'agent de code de ChatGPT, à côté de Claude Code et de Mistral Vibe : même arborescence, même fil de chat, mêmes réglages de session quand ils ont un équivalent.

Deux usages de la voix s'y ajoutent : la dictée, qui remplit la saisie, et la conversation vocale (GPT-Live), où l'agent écoute, répond à voix haute et fait le travail dans la session.

## Principes retenus

- ChatGPT est intégré sous forme de sessions Codex, avec l'abonnement ChatGPT (Jean, 2026-12-23).
- Pilotage par `codex app-server` (JSON-RPC sur stdin / stdout) : un processus sans fenêtre, sur le modèle de l'intégration Mistral.
- Claude Code et Mistral Vibe restent pilotés comme aujourd'hui.
- Règles communes à tout agent : pas de lecture d'écran pour le fil, HAICtor ne modifie pas le poste, textes disant "l'agent", liste unique des modèles (`CDC_Choix_Modele_Agent.md`).
- Première version complète, voix comprise (Jean, 2026-12-23).

## Existant

- Deux fournisseurs : Claude Code (ConPTY, .jsonl, hooks) et Mistral Vibe (ACP, `CDC_Mistral_Vibe.md`).
- Côté HAICtor, à réutiliser : `HAICtor.Core/Providers`, `IRunningSession`, `ISessionConsole`, `ISessionOptionsTarget`, conversion en `TranscriptEntry`.
- Poste (2026-12-23) : Codex CLI 0.180.0 installé, connecté avec le compte ChatGPT.
- `codex app-server` est marqué expérimental. Essayé avec la version 0.180.0 le 2026-12-23.
- Dictée actuelle : celle de Claude Code, lue à l'écran de son terminal (`CDC_Dictee_Vocale.md`). Annonce vocale : résumé par une copie jetable de la session Claude (`CDC_Annonce_Vocale.md`).

## Essais du 2026-12-23

Voix (transcription) :
- Refusée en transport websocket avec le compte ChatGPT ("realtime conversation requires API key auth").
- Acceptée en WebRTC, protocole `v3`, sortie `audio` (la sortie `text` n'existe qu'en `v2`, refusé). Transcription française exacte (phrase de synthèse), texte reçu au fil de la parole par `thread/realtime/transcript/delta`, rôle `user`.
- Après la parole, la session vocale lance seule un tour de Codex avec le texte dicté, même avec `clientManagedHandoffs` ou une consigne contraire. `turn/interrupt` dès `turn/started` l'arrête en 53 ms, sans jetons comptés.
- Le modèle vocal répond aussi à voix haute (son à ignorer).
- Vrai micro du PC, 20 s de français courant : transcription fidèle, texte au fil de la parole (environ 1 s après). Jauges 5 h et semaine inchangées après l'essai.
- Depuis .NET avec WebView2 (déjà utilisé par HAICtor), sans fenêtre visible : liaison et transcription bonnes, micro simulé par un fichier. Le micro, l'annulation d'écho et le son sont ceux du navigateur.
- Non essayé : arrêt au relâchement du bouton.

Sessions :
- Image jointe vue, fichier cité lu par une commande de l'agent.
- `thread/name/set`, `list`, `resume` (historique avec messages et commandes), `archive`, `unarchive`, `delete`, `fork` éphémère (pour le résumé) : bons.
- Une commande slash envoyée comme message n'est pas exécutée, elle est lue comme du texte.
- `skills/list` donne les skills. `model/list` donne modèles, niveaux de réflexion et types d'entrée. `account/rateLimits/read` donne les jauges 5 h et semaine.
- `thread/list` marque "vscode" aussi bien les sessions de HAICtor que celles de l'application : HAICtor retient lui-même les siennes.
- Session créée dans le terminal : listée par `thread/list` (source "cli"), rouverte par `codex resume` avec son historique.
- `turn/interrupt` et `turn/steer` : bons.
- Question de l'agent : reçue et répondue en mode plan seulement. Hors mode plan, l'agent n'a pas d'outil de question, même avec l'option `default_mode_request_user_input`, et attend plusieurs minutes.
- Compactage (`thread/compact/start`) : historique toujours lisible, une entrée `contextCompaction` s'ajoute.
- Résumé de fin de tour sur copie éphémère : 2 s avec `gpt-6-luna`, format "DONE / LEFT" respecté.

Modes (écriture dans le dossier puis hors du dossier) :
- Manuel : demande pour toute commande, lectures comprises.
- Modifications acceptées : écrit dans le dossier sans demander, demande pour l'extérieur.
- Auto : aucune question, écriture hors du dossier comprise (validée par `auto_review`).
- Plan : rien d'écrit, plan rendu.

## Lancement et cycle d'une session

- Le fournisseur suit le modèle choisi : les modèles de Codex (`model/list`) s'ajoutent à la liste unique.
- Un processus `codex app-server` par session ouverte, sans fenêtre, dans le dossier de la session, arrêté à la fermeture de la session ou de HAICtor.
- Nouvelle session : `thread/start`. Reprise : `thread/resume`, historique relu dans le fil.
- Session arrêtée : HAICtor ne lit pas les fichiers de Codex.
- Sessions créées hors HAICtor (terminal, application) : listées par `thread/list`, rangées par dossier dans le projet correspondant, sinon dans "Non classées".
- Nom : celui donné par Codex (`thread/name/updated`) quand il n'a pas été choisi. Renommage par `thread/name/set`.
- Archivage, restauration, suppression et duplication : `thread/archive`, `unarchive`, `delete`, `fork`.
- Terminal : "Afficher le terminal" ouvre `codex resume <id>`, pilotage de HAICtor arrêté pendant ce temps puis repris, comme pour Vibe.
- Codex absent du poste : aucun modèle Codex proposé.
- Options : Codex en prérequis facultatif (état, commande d'installation) et partie connexion à côté de Claude et Mistral (`account/read`, `account/login/start`, `account/logout`).
- Compte non connecté : bandeau "Se connecter à ChatGPT".

## Fil de chat

| Codex | Fil HAICtor |
|---|---|
| `item/agentMessage/delta` | réponse, complétée en direct |
| `item/reasoning/summaryTextDelta` | réflexion |
| `item/started` / `item/completed` | étape (commande, lecture, modification), sans diff affiché |
| `turn/plan/updated` | plan de l'agent |
| `thread/tokenUsage/updated` | compteur de jetons live |
| `turn/completed` | fin de tour, pastille bleue |

- Envoi : `turn/start`, texte, images et fichiers joints. Message pendant un tour : `turn/steer`. Arrêt : `turn/interrupt`.
- Questions de l'agent (`item/tool/requestUserInput`) : affichées dans le fil comme les questions de Claude.
- Menu des skills fourni par `skills/list`. Les commandes slash de Codex ne passent pas par `app-server` : HAICtor ne propose que celles qu'il sait faire lui-même (ex. compacter).

## Ligne de travail et jetons (Codex et Mistral)

- Pendant un tour, la ligne sous le fil montre l'étape en cours, sinon "L'agent travaille…", le temps écoulé et les jetons de sortie du tour, comme pour Claude (Jean, 2026-12-23).
- Oublié à l'intégration de Mistral, à corriger dans le même chantier : les jetons du tour ne viennent que du .jsonl de Claude (`ChatWorkLine.Update`). L'affichage de "L'agent travaille…" est prévu dans le code pour Mistral, à vérifier à l'usage.
- La ligne de travail reçoit les jetons du fournisseur de la session (Codex : `thread/tokenUsage/updated`, Mistral : `usage_update`), sans dépendre du .jsonl.

## Autorisations et modes

| HAICtor | Codex | Effet attendu |
|---|---|---|
| Manuel | approbation `untrusted`, bac à sable `read-only` | demande avant toute commande ou modification |
| Modifications acceptées | approbation `on-request`, bac à sable `workspace-write` | écrit dans le dossier sans demander |
| Auto | comme ci-dessus, demandes jugées par `auto_review` | pas de question à l'utilisateur, `auto_review` juge les demandes |
| Plan | mode de collaboration `plan` | prépare un plan sans agir |

- `approvalsReviewer` réglé à chaque fois (`user` hors Auto) : Codex peut le mettre à `auto_review` par défaut.
- L'accès total sans demande (`danger-full-access`) n'est pas proposé.
- Demandes (commande, modification de fichier, droits supplémentaires) affichées dans le fil comme celles de Claude.
- Mode par défaut : le même réglage que pour les nouvelles sessions Claude.

## Modèle, compactage, jetons et jauges

- Modèle et niveau de réflexion dans la barre de session.
- Compactage : celui de Codex (automatique et `thread/compact/start`), sans bascule HAICtor. L'historique reste à l'écran.
- Jetons et occupation du contexte : `thread/tokenUsage/updated`.
- Forfait ChatGPT : jauges avec les jauges du compte (`account/rateLimits/read` et `updated`).
- Sens des jauges (Jean, 2026-12-23) : les mêmes valeurs que pour Claude et Mistral, c'est-à-dire le pourcentage consommé. ChatGPT affiche à l'utilisateur le pourcentage restant.
- Jauges 5 h et semaine : `usedPercent` du protocole Codex est déjà le consommé, à afficher tel quel, sans conversion. Vérifié le 2026-12-23 : `usedPercent` 14 et 9 quand `/status` affiche 86 % et 91 % restants.
- Plafond de dépense : `remainingPercent` est nommé comme du restant, afficher 100 moins cette valeur. Non vérifié, le compte n'a pas de plafond.

## Dictée et annonce vocales

- Dictée d'une session Codex : voix de Codex, en WebRTC (`v3`), dans un fil éphémère réservé à la dictée, jamais dans la session affichée. Tout tour lancé dans ce fil est interrompu aussitôt.
- Mêmes bouton, geste, raccourci, sons et affichage en direct dans la saisie que la dictée actuelle.
- Le texte dicté n'est jamais envoyé seul.
- Annonce vocale : résumé de fin de tour fait par Codex sur une copie jetable de la session (`thread/fork`), avec un petit modèle, sans outils. La copie n'apparaît pas dans l'arborescence.

## Conversation vocale (GPT-Live)

- Conversation à voix haute avec Codex dans une session : on parle, il répond à voix haute et lance le travail dans la session (Jean, 2026-12-23). Distincte de la dictée, qui ne fait que remplir la saisie.
- Démarrage et arrêt par un bouton dédié à côté du micro, et par le mot clé vocal de HAICtor, pour la session affichée. La dictée garde son bouton (Jean, 2026-12-23).
- Dans une session Codex, le mot clé seul ouvre la conversation au lieu de la dictée, qui reste au bouton micro et au raccourci. Ailleurs, le mot clé démarre la dictée comme aujourd'hui (Jean, 2026-12-23).
- Première version (Jean, 2026-12-23).
- Liaison : celle des essais de dictée (`thread/realtime`, WebRTC, `v3`), ouverte cette fois sur le fil de la session, sans interrompre les tours lancés, avec le son du modèle joué.
- Ce qui est dit et répondu (`thread/realtime/transcript/delta`, rôles `user` et `assistant`) apparaît dans le fil.
- Autorisations : celles du mode de la session.
- Dictée et conversation s'excluent (un seul usage du micro), et une seule conversation est ouverte à la fois, toutes sessions confondues.
- Sons de la dictée au début et à la fin de l'écoute. L'annonce vocale attend la fin d'une conversation, et une session qui converse n'est pas mise en veille.
- Le mot clé prononcé pendant une conversation l'arrête.
- Essai du 2026-12-23, vrai micro et haut-parleurs du PC, WebView2 sans fenêtre, environ 30 s : son joué, français bien compris, réponses vocales en 2 à 6 s, pas d'écho repris comme parole, aucun tour Codex lancé pour du simple bavardage, jauges inchangées.
- Essai du 2026-12-23, voix de synthèse à la place du micro, 2 min 30 :
  - Demande de travail : un tour Codex part environ 3 s après le début de la phrase, avec les consignes et outils habituels, puis la voix lit le résultat.
  - La voix peut annoncer un résultat provisoire avant la fin du tour ("je ne trouve pas le fichier"), puis le corriger.
  - Coupure de parole : la réponse en cours s'arrête en 2 s environ et la nouvelle demande est traitée.
  - Autorisation : le tour attend, la voix dit qu'une demande est affichée, puis annonce le refus. Fichier inchangé.
  - Forfait : jauge 5 h de 19 à 21 %, semaine de 9 à 10 %.
- Essai du 2026-12-23 avec le code de HAICtor, voix enregistrée à la place du micro et son coupé : dictée fidèle, conversation ouverte en 2 s environ, demande lue dans le fil, autorisation demandée dans l'application. Résumé sur une copie jetable obtenu en 2 s pendant une autorisation en attente, qui reste en attente.
- Non essayé : accepter une autorisation à la voix, conversation longue, écho pendant une coupure de parole au haut-parleur.

## Fonctions sans équivalent

- Propres à Claude, absentes des sessions Codex : Remote Control de Claude, groupe d'onglets Claude in Chrome, synchronisation avec l'application Claude, relais de hooks, bascule de compactage.
- Communs à tous les agents : notifications, mise en veille, reprise après une mise à jour, tableau de bord, actions rapides (envoi du texte du fichier).

## Sécurités conservées et risques

- L'interface `app-server` est expérimentale : elle peut changer d'une version de Codex à l'autre.
- La voix passe par une liaison WebRTC tenue dans un WebView2 sans fenêtre (pas de bibliothèque supplémentaire ; SIPSorcery écartée : restriction d'usage dans sa licence et pas d'annulation d'écho).
- La voix est prévue par OpenAI pour converser : le blocage du tour automatique repose sur une interruption.
- Le résumé de fin de tour et la dictée peuvent consommer le forfait ChatGPT.

## Modifications prévues

- `Session` : fournisseur Codex et identifiant de session Codex.
- Nouveau dossier `HAICtor.Core/Providers/Codex` : client JSON-RPC, conversion en `TranscriptEntry`, liste des sessions, comptes et quota.
- Transport JSON-RPC commun avec le client de Vibe (pas de code écrit deux fois).
- Lancement et arrêt des sessions, liste des modèles, Options (prérequis, connexion), jauges.
- Dictée : moteur choisi selon le fournisseur de la session, derrière le même bouton. Micro et liaison WebRTC de Codex dans un WebView2 sans fenêtre.
- Annonce vocale : résumé selon le fournisseur de la session.
- Conversation vocale : bouton à côté du micro, mot clé de la session affichée, même liaison WebRTC que la dictée, ouverte sur le fil de la session.
- Ligne de travail : jetons du tour fournis par chaque agent, Mistral compris.
- Traductions dans `FrenchCatalog.cs`, tests avec un faux `codex app-server`.

## Décisions et questions ouvertes

### Décisions prises

- Sessions d'agent Codex, pas de conversation simple par API : utilise l'abonnement ChatGPT (Jean, 2026-12-23).
- Sessions créées hors HAICtor reprises dans l'arborescence (Jean, 2026-12-23).
- Première version : tout, dictée et annonce vocales comprises (Jean, 2026-12-23).
- Dictée par la voix de Codex (Jean, 2026-12-23).
- Résumé de l'annonce vocale par Codex (Jean, 2026-12-23).
- Mode conversation vocale (GPT-Live) intégré aux sessions Codex (Jean, 2026-12-23).
- Conversation vocale : bouton dédié et mot clé vocal, dans la première version (Jean, 2026-12-23).
- Mot clé seul dans une session Codex : conversation vocale (Jean, 2026-12-23).
- "L'agent travaille…" et comptage des jetons pour Codex et pour Mistral (Jean, 2026-12-23).
- Modes : Manuel, Modifications acceptées, Auto, Plan. Pas d'accès total (Jean, 2026-12-23).

### Questions ouvertes

Questions ouvertes : aucune
