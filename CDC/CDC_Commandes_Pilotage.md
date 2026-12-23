# Cahier des charges : commandes de pilotage de HAICtor

## Objet

Piloter HAICtor depuis la ligne de commande ou un autre logiciel (une session Claude par exemple), sans clic ni capture d'écran : afficher une session existante, lister les sessions, lire le dernier message d'une session, connaître la version, envoyer un message dans une session ouverte, afficher le tableau de bord.

## Principe retenu

- Les commandes réutilisent le canal des demandes de session (`CDC_Demandes_Session.md`) : mêmes fichiers d'échange, même réglage "Accepter les demandes de session d'autres logiciels", même traitement sur le fil de l'interface (Jean, 2026-12-21).
- Cinq actions s'ajoutent à `OpenSession`, `CloseSession`, `ArchiveSession` : `ShowSession`, `ListSessions`, `LastMessage`, `SendPrompt`, `ShowDashboard`.
- La ligne de commande est un demandeur comme un autre : `HAICtor.exe` traduit ses options en demande JSON déposée dans le canal, attend la réponse et l'imprime sur sa console, sans ouvrir de fenêtre ni toucher à l'instance unique. Un autre logiciel peut écrire la demande JSON directement, sans passer par l'exe.
- Afficher une session ou le tableau de bord met la fenêtre au premier plan, contrairement à `OpenSession` (Jean, 2026-12-21).

## Actions du canal

- `ShowSession` : `sessionId` (identifiant HAICtor) ou `title` (titre exact, casse ignorée, parmi les sessions de l'arbre, archivées exclues comme dans `ListSessions`). Session sélectionnée et affichée comme par un clic dans l'arbre, parents dépliés, fenêtre restaurée et mise au premier plan. Session introuvable, ou titre partagé par plusieurs sessions : refus explicite. Réponse : `sessionId`, `title`.
- `ListSessions` : aucun paramètre. Réponse `sessions` : liste de `id`, `title`, `project`, `state` (état montré dans l'arbre). Sessions de l'arbre, archivées exclues, arrêtées comprises. Liste vide : `ok` avec le message "Aucune session".
- `LastMessage` : `sessionId` ou `title`. Dernier texte de l'agent dans le .jsonl de la session (copie du fil pour une session Mistral), lu hors du fil de l'interface, réponse `text`. Session sans message : refus explicite.
- `SendPrompt` : `sessionId` ou `title`, et `prompt` obligatoire. Message envoyé dans le terminal si la session tourne, sinon session relancée (reprise si elle a un historique) avec le message, comme une saisie dans le chat, sans toucher à la saisie affichée. Session archivée : refus explicite. Réponse : `sessionId`, `title`.
- `ShowDashboard` : tableau de bord affiché dans la zone centrale, fenêtre mise au premier plan.

## Ligne de commande

- `HAICtor.exe --version` : version de l'exe, imprimée sans contacter HAICtor (marche même HAICtor fermé).
- `HAICtor.exe --sessions` : une ligne par session, `titre | id | projet | état`.
- `HAICtor.exe --afficher <id ou titre>` : affiche la session.
- `HAICtor.exe --dernier-message <id ou titre>` : imprime le dernier message.
- `HAICtor.exe --prompt <id ou titre> "<texte>"` : envoie le message.
- `HAICtor.exe --tableau-de-bord` : affiche le tableau de bord.
- `HAICtor.exe --sync` : synchronise les réglages et la source commune des agents, imprime le bilan. HAICtor ouvert, c'est lui qui synchronise. Fermé, l'exe le fait lui-même, sans fenêtre.
- HAICtor fermé ou réglage décoché (signe de vie absent ou vieux de plus de 15 s) : message sur la console d'erreurs, code de sortie 1. Réponse de refus : message, code 1. Succès : code 0. Réponse attendue 15 s au plus (le canal lit les demandes chaque seconde). Demande impossible à écrire dans le dossier d'échange : message sur la console d'erreurs, code 1.
- La demande porte `origin` = "CommandLine".

## Sécurités conservées

- Même réglage d'acceptation que les autres demandes : sans signe de vie, le demandeur sait que HAICtor ne répondra pas.
- Aucune connaissance d'un logiciel particulier. La ligne de commande n'ouvre aucune fenêtre elle-même.

## Modifications

- `HAICtor.Core` : actions du canal et réponse étendue (`text`, `sessions`), `PilotCommands` (traduction des options en demande, testable sans interface).
- `HAICtor` : `SessionRequestService` implémente les cinq actions, `PilotConsole` (console, attente de la réponse), `App` aiguille les arguments de pilotage avant l'instance unique, `SessionManager.Relaunch` rendu interne.
- Tests : `SessionRequestTests` (nouvelles actions), `PilotCommandTests` (traduction des options).

## Décisions et questions ouvertes

### Décisions prises

- Réutilisation du canal des demandes de session et de son réglage, réponse `.reponse.json` étendue plutôt qu'un fichier de résultat séparé (Jean, 2026-12-21).
- Fenêtre au premier plan pour l'affichage d'une session et du tableau de bord (Jean, 2026-12-21).
- Session désignée par identifiant ou titre exact, liste des sessions de l'arbre archivées exclues, dernier message = dernier texte de l'agent.
- Recherche par titre limitée aux sessions de l'arbre (archivées exclues), `SendPrompt` refusé sur une session archivée, messages de refus traduits (revue de code, 2026-12-21).

Questions ouvertes : aucune
