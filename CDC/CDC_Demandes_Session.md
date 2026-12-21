# Cahier des charges : sessions demandées par un autre logiciel

## Objet

Permettre à un autre logiciel (premier usage : TwinCATPlus, bouton Claude dans TwinCAT) de demander à HAICtor l'ouverture d'une session dans un dossier, et de recevoir en retour "session démarrée". Le logiciel demandeur peut tourner sur le même Windows ou dans une machine virtuelle qui voit le disque du poste.

## Principes retenus

- HAICtor reste générique : aucune connaissance de TwinCAT ni d'un logiciel particulier.
- Les serveurs MCP du demandeur sont déclarés par lui dans le `.mcp.json` du dossier, chargé par Claude Code comme dans toute session. HAICtor ne lance aucun programme désigné par la demande (Jean, 2026-11-20 : fonction aussi compatible avec Claude Code de base).
- Échanges par fichiers, sans réseau : `<guid>.json` écrit en `.tmp` puis renommé, `<guid>.encours` à la prise, `<guid>.reponse.json` pour la réponse (même format que le canal TwinCATPlus / extension).
- Une nouvelle session à chaque demande `OpenSession`, même si le projet a déjà des sessions. Le demandeur décide de fermer l'ancienne par `CloseSession` (Jean, 2026-11-20).
- Projet inconnu : créé dans le groupe du projet classé le plus proche au-dessus de son dossier (un dossier `Claude` compte pour son parent), sinon dans "Non classées", comme pour les sessions venues de l'application Claude (Jean, 2026-11-20).
- Partie TwinCAT (bouton, serveur MCP, outils) : `TwinCATPlus\CDC\CDC_Claude_TwinCAT.md`.

## Existant

- Lancement : `ClaudeCommandBuilder` (HAICtor.Terminal/Claude) ajoute `--settings` (`ClaudeSessionSettings`, barre d'état et hooks), Remote Control selon le réglage des nouvelles sessions.
- Rangement des sessions de l'application Claude par dossier, sans tenir compte de la casse, sinon "Non classées" (`ClaudeAppSync`).
- Notifications Windows : `HAICtor/Notifications` (sessions en attente, rappels). La fenêtre n'est jamais mise au premier plan.
- Aucune ouverture de session demandée de l'extérieur aujourd'hui.

## Dossier d'échange

- `%LOCALAPPDATA%\HAICtor\Echanges\Sessions`, créé au démarrage de HAICtor. Seuls les fichiers `*.json` y sont lus comme demandes.
- Lecture chaque seconde (pas de FileSystemWatcher, peu fiable sur un dossier partagé VirtualBox).
- Signe de vie : `Sessions\haictor.vivant` (date, version) récrit toutes les 5 s tant que HAICtor tourne et que le réglage d'acceptation est coché, supprimé à la fermeture. Le demandeur sait ainsi si HAICtor peut répondre avant d'écrire une demande.

## Catalogue des modèles publié

- Fichier `Sessions\haictor.catalogue.json`, à côté de `haictor.vivant`, pour que le demandeur remplisse ses listes de fournisseur, de modèle et d'effort sans les connaître à l'avance (premier usage : bouton Claude de CODESYS, fenêtre d'ouverture de session).
- Écrit au démarrage puis réécrit seulement quand son contenu change (modèles Mistral lus au démarrage ou à l'ouverture d'une session Mistral, réglage général des nouvelles sessions) ou quand le fichier a disparu : une signature du contenu est recalculée à chaque passe du canal et comparée à la dernière écrite, jamais de réécriture à l'identique. Supprimé en même temps que le signe de vie (réglage décoché ou fermeture).
- Contenu, clés en anglais comme le reste du canal : `date` et `version` comme `haictor.vivant`, `defaultModel` et `defaultEffort` (réglage général des nouvelles sessions, vide = défaut de l'agent : une demande sans `model` prend d'abord le dernier choix de l'environnement du dossier, ce réglage seulement à défaut), `models` = `ModelCatalog.Models` avec pour chacun `id` (identifiant transmis dans `model`), `label` (libellé), `provider` ("Claude" ou "Mistral") et `efforts` = `ModelCatalog.EffortsFor` (`id` transmis dans `effort`, `label`). Les entrées d'identifiant vide ("Default model", "Default effort") sont publiées telles quelles.
- `haictor.vivant` reste inchangé (date et version seuls) : les anciens demandeurs qui ne connaissent que ces deux champs, comme TwinCATPlus, le lisent sans risque. Les fichiers du dossier dont le nom n'est pas un guid sont ignorés par la lecture des demandes.

## Demande et réponse

- Demande `OpenSession` : `folder`, `title` (facultatif), `prompt` (facultatif), `origin` (nom du logiciel), `machine`, `exchange` (facultatif, voir Correspondance des chemins), `model` et `effort` (facultatifs).
- `prompt` : premier message envoyé à Claude Code dès qu'il accepte la saisie. Sans `title`, la session prend le titre que Claude lui donne (Jean, 2026-11-20).
- `model` : modèle de `ModelCatalog.Models` (ceux de Claude Code, puis les modèles Mistral du catalogue lus au démarrage), casse ignorée. `effort` : niveau proposé par le modèle (`ModelCatalog.EffortsFor`) : ceux de Claude Code pour un modèle Claude, ceux annoncés par Vibe pour un modèle Mistral. Listes publiées dans `haictor.catalogue.json` (voir Catalogue des modèles publié). Appliqués comme choix de la session seule (`WorkspaceStore.SetSessionOptions`), avant son lancement, sans toucher au dernier choix de l'environnement. Le fournisseur de la session suit son modèle (Mistral pour un modèle du catalogue Mistral). Sans `model`, `effort` est contrôlé sur le modèle retenu (dernier choix de l'environnement, sinon réglage général). Valeur inconnue : refus explicite dans `message`. Absents : comportement actuel.
- Demande `CloseSession` : `sessionId` (rendu par `OpenSession`), sinon `folder` (avec `exchange` facultatif) (sessions actives du dossier ouvertes à la demande de ce même `origin`). Session fermée comme par l'utilisateur (Claude Code arrêté, session gardée dans l'arbre pour reprise). Aucune session à fermer : `ok` avec `closed` = 0.
- Demande `ArchiveSession` : `sessionId` (une session) ou `sessionIds` (liste), comme l'archivage à la main dans l'arbre : session arrêtée d'abord si elle tourne, puis rangée dans "Archivées". Session introuvable ou identifiant invalide : refus explicite, aucune session archivée.
- Demande de plus de 30 s à la lecture (HAICtor fermé entre-temps) : supprimée, aucune session, aucune réponse.
- Réponse restée plus de 2 min dans le dossier (demandeur parti avant la réponse, délai dépassé) : supprimée par le canal.
- Réponse : `ok`, `message`, `sessionId`, `title` (`OpenSession`), `closed` (`CloseSession`, nombre de sessions fermées) ou `archived` (`ArchiveSession`, nombre de sessions archivées).
- Refus, avec message clair dans `message` :
  - réglage d'acceptation décoché : aucune demande lue, aucune réponse, pas de signe de vie (le demandeur sait que HAICtor ne répondra pas)
  - action inconnue ou demande illisible
  - dossier introuvable sur le poste après correspondance : "Dossier introuvable sur ce poste : <chemin demandé> -> <chemin traduit> (projet sur un disque de la machine virtuelle ?)" (un seul chemin quand il n'a pas été traduit)

## Correspondance des chemins

Aucun réglage : la correspondance est déduite de chaque demande (`OpenSession` comme `CloseSession`).

- Champ facultatif `exchange` : chemin complet du dossier des demandes (le dossier `Sessions` où le fichier est déposé) tel que le demandeur le voit, ex. `Z:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions`.
- HAICtor connaît le vrai chemin de ce même dossier, celui qu'il surveille (ex. `C:\Users\jeanb\AppData\Local\HAICtor\Echanges\Sessions`).
- Déduction : retrait de la plus longue fin commune par segments (casse ignorée, `\` et `/` équivalents) des deux chemins. Restent la racine côté demandeur (ex. `Z:\`, `\\VBOXSVR\C_DRIVE\`) et la racine locale (ex. `C:\`).
- Si `folder` commence par la racine du demandeur (coupure sur un séparateur), cette racine est remplacée par la racine locale.
- Dossier qui existe tel quel sur le poste : gardé tel quel (poste unique, chemins identiques).
- Sans `exchange`, ou `folder` hors de la racine du demandeur : dossier gardé tel quel.
- Ancien réglage `path_mappings` de settings.json : ignoré à la lecture, supprimé à la prochaine écriture.

## Session lancée

- Projet trouvé par son dossier, sinon créé avec son environnement dans le groupe du projet classé le plus proche au-dessus, sinon dans "Non classées".
- Nouvelle session dans le premier environnement du projet, réglage des nouvelles sessions (Remote Control compris), `--settings` comme d'habitude.
- `.mcp.json` du dossier : chargé par Claude Code, qui demande l'accord à la première session (question affichée dans le terminal de HAICtor comme les autres).
- Retour : notification Windows "Claude démarré pour <projet> (demandé depuis <machine>)", session sélectionnée dans l'arbre, fenêtre jamais mise au premier plan. Ligne au journal avec le logiciel demandeur.

## Paramètres

- Case "Accepter les demandes de session d'autres logiciels", cochée par défaut.

## Sécurités conservées et risques

- Une demande écrite depuis une VM ne fait qu'ouvrir une session dans un dossier existant du poste. Les serveurs MCP du dossier restent soumis à l'accord de Claude Code.
- Aucun changement des sessions existantes ni de la configuration de Claude Code de l'utilisateur.
- Demande traitée une seule fois (`.encours`), même avec plusieurs HAICtor ouverts sur des sessions Windows différentes.

## Modifications prévues

- `HAICtor.Core` : lecture des demandes, correspondance des chemins déduite de `exchange` (`PathTranslation`), écriture des réponses, testables sans interface (horloge injectée).
- `AppSettings` et fenêtre des Paramètres : case seule.
- Notifications : message "Claude démarré".
- Fermeture d'une session sur demande (même chemin que la fermeture par l'utilisateur), signe de vie `haictor.vivant`.
- Publication du catalogue des modèles dans `haictor.catalogue.json` : écrit au démarrage puis quand sa signature change ou que le fichier a disparu, supprimé avec le signe de vie, `haictor.vivant` inchangé.

## Décisions et questions ouvertes

### Décisions prises

- Fonction générique, demandes par fichiers, dossier `%LOCALAPPDATA%\HAIC\Echanges`, devenu `%LOCALAPPDATA%\HAICtor\Echanges` en 2.2.7 (Jean, 2026-11-20, solution retenue dans `CDC_Claude_TwinCAT.md`).
- Nouvelle session à chaque demande d'ouverture, fermeture sur demande `CloseSession` (Jean, 2026-11-20 : bouton Claude de TwinCAT "Redémarrer / Arrêter la session").
- Signe de vie de HAICtor dans le dossier d'échange (Jean, 2026-11-20 : bouton Claude barré quand HAICtor est absent).
- Projet inconnu créé dans le groupe du projet classé le plus proche au-dessus, sinon dans "Non classées" (Jean, 2026-11-20).
- Premier message `prompt` dans `OpenSession`, session nommée par Claude quand `title` est vide (Jean, 2026-11-20 : bouton Claude de TwinCAT, fenêtre du premier message).
- Serveurs MCP déclarés dans le `.mcp.json` du dossier, plus d'option `--mcp-config` ni de programme lancé sur demande (Jean, 2026-11-20 : compatibilité avec Claude Code de base).
- `model` et `effort` facultatifs dans `OpenSession`, choix de la session seule sans toucher à l'environnement, et action `ArchiveSession` pour archiver des sessions à distance (Jean, 2026-12-21 : une autre session doit pouvoir ouvrir une session avec un modèle donné et archiver des sessions).
- `model` accepte aussi les modèles Mistral du catalogue et le fournisseur de la session suit son modèle, archivage par le canal avec arbre reconstruit (Jean, 2026-12-21).
- Catalogue des modèles publié dans `Sessions\haictor.catalogue.json` à côté d'un `haictor.vivant` inchangé, écrit seulement quand le catalogue change, clés en anglais (Jean, 2026-12-21 : bouton Claude de CODESYS, choix du fournisseur, du modèle et de l'effort dans sa fenêtre d'ouverture de session).

Questions ouvertes : aucune
