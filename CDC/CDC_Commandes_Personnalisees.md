# Cahier des charges : gestion des commandes personnalisées

## Objet

- Gérer les commandes personnalisées depuis un onglet "Commandes" des Paramètres.
- Déplacer une commande à volonté entre les emplacements : personnelle, projet, plugin d'un dépôt GitHub. Cas d'origine : une commande créée en personnelle alors qu'elle devait aller dans un plugin, et l'inverse.
- Rendre clair, à la création, la différence entre une commande personnelle et une commande de plugin.

## Principes retenus

- Nouvel onglet "Commandes" dans les Paramètres.
- Les commandes restent des fichiers de Claude Code : HAICtor ne garde aucune copie à lui.
- Commande de plugin : écrite dans le dépôt GitHub du plugin (source de la marketplace), jamais dans les dossiers gérés par Claude Code (`plugins\marketplaces`, `plugins\cache`), écrasés à chaque mise à jour.
- Plugins modifiables : ceux dont le compte GitHub connecté peut pousser sur le dépôt. Les autres restent en lecture seule.
- Toute écriture dans un plugin est publiée d'un coup : version, commit, push, mise à jour du plugin installé.
- Application générique : rien de propre à un utilisateur ni à une marketplace.

## Existant

- `CustomCommands` (HAICtor.Core, `Chat\QuickActions\CustomCommands.cs`) : lecture des trois origines (Personnelle `~/.claude/commands`, Projet `.claude/commands`, Plugin en lecture seule), écriture des personnelles et de projet (`Save`).
- Menu des actions rapides : création, modification, suppression des personnelles et de projet. Commande de plugin : "Ouvrir le fichier" seulement.
- Formulaire `CustomCommandDialog` / `CustomCommandForm` : emplacement Personnelle ou Projet, sans explication de la différence.
- Onglet Synchronisation : les commandes personnelles sont copiées dans le dépôt privé de synchronisation (`ConfigSelection.Directories`). Ce n'est pas un plugin : elles ne sont partagées avec personne.
- Onglet Extensions : `claude plugin update` et `claude plugin marketplace update` déjà lancés par HAICtor.
- Connexion GitHub : `GitHubCli` (gh), dépôt git piloté par `GitSyncRepository`.
- Marketplaces installées (`plugins\known_marketplaces.json`) : source `github` avec le dépôt (ex. `owner/repo`). Commandes d'un plugin dans `<source du plugin>\commands\`, version dans `<source du plugin>\.claude-plugin\plugin.json`, source lue dans `.claude-plugin\marketplace.json`.

## Onglet Commandes

- Liste des commandes rangées par emplacement : Personnelles, Projet (session active, rubrique absente sans session), une rubrique par plugin installé et activé.
- Chaque ligne : nom d'appel (`/nom` ou `/plugin:nom`), description, emplacement. Champ de recherche en haut.
- Plugin modifiable : icône ou mention "modifiable" ; plugin en lecture seule : grisé, "Ouvrir le fichier" seulement.
- Boutons : Nouvelle, Modifier, Déplacer vers..., Ouvrir le fichier, Supprimer, Actualiser.
- Même formulaire que le menu des actions rapides pour Nouvelle et Modifier.
- Liste relue à l'ouverture de l'onglet et après chaque action, sans surveillance des dossiers.

## Formulaire de création et de modification

- Emplacement : Personnelle (par défaut), Projet, puis chaque plugin modifiable.
- Une phrase sous le choix explique l'emplacement retenu :
  - Personnelle : "Sur ce poste, pour tous les projets. Copiée par la synchronisation si elle est active."
  - Projet : "Dans le dossier de ce projet, pour toutes les sessions ouvertes dans ce dossier."
  - Plugin : "Dans le dépôt GitHub du plugin, publiée aussitôt : partagée avec tous ceux qui l'installent. Appel : /plugin:nom."
- Changer l'emplacement en modification revient à un déplacement.

## Déplacer une commande

- "Déplacer vers..." : liste des autres emplacements possibles (personnelle, projet, plugins modifiables).
- Le fichier est écrit à la destination tel quel (en-tête et instructions inchangés), puis retiré de l'origine. Origine retirée seulement si l'écriture à la destination a réussi.
- Retrait d'une commande personnelle ou de projet : fichier envoyé à la Corbeille, comme la suppression.
- Message de fin rappelant le nouveau nom d'appel quand il change (`/nom` devient `/plugin:nom`, et l'inverse).

## Écriture dans un plugin (dépôt GitHub)

- Destinations : plugins installés dont le compte GitHub connecté peut pousser sur le dépôt de la marketplace (`gh api repos/<dépôt>`, champ `permissions.push`). Droit vérifié à l'ouverture de l'onglet ou du formulaire, gardé en mémoire le temps de la session.
- Sans compte GitHub connecté (onglet Synchronisation) : aucune destination plugin, message renvoyant à la connexion.
- Copie de travail du dépôt tenue par HAICtor dans `%LOCALAPPDATA%\HAICtor\plugins\<owner>\<repo>`, clonée au premier besoin, ramenée à jour (pull) avant chaque écriture.
- Une opération (ajout, modification, suppression, arrivée ou départ d'un déplacement) :
  1. fichier écrit ou retiré dans `<source du plugin>\commands\` ;
  2. version du plugin augmentée du dernier chiffre (`1.0.7` devient `1.0.8`) dans `plugin.json`, et dans `marketplace.json` si la version y figure ;
  3. commit "Commande /plugin:nom ajoutée (ou modifiée, supprimée)" signé du compte connecté ;
  4. push sur la branche par défaut ;
  5. `claude plugin marketplace update <marketplace>` puis `claude plugin update <plugin>@<marketplace>`.
- Fenêtre d'attente (message et barre) au-delà de 300 ms, aussi depuis les actions rapides, jamais de fenêtre de
  console.
- Commande utilisable dans les nouvelles sessions ; une session ouverte peut demander `/reload-plugins` (message de fin).

## Cas de refus et d'erreur

- Nom déjà pris à la destination : message, rien n'est écrit ni retiré.
- Nom invalide : même règle qu'aujourd'hui (minuscules, chiffres, tirets).
- Pull en conflit ou push refusé : opération annulée (copie de travail remise à l'état du dépôt distant), commande laissée à son origine, message avec la raison.
- Mise à jour du plugin installé en échec après un push réussi : message, la commande est publiée, la mise à jour se refait depuis l'onglet Extensions.
- Fichier de commande du plugin absent de la copie de travail (dépôt modifié ailleurs) : message, liste actualisée.
- Secret détecté dans les instructions (`SecretScanner`) : écriture dans un plugin refusée, message.

## Modifications prévues

- HAICtor.Core `CustomCommands` : écriture et retrait dans un dossier quelconque, déplacement entre emplacements, origine Plugin modifiable selon un droit fourni.
- HAICtor.Core, nouveau `PluginRepository` : clone, pull, version, commit, push d'un dépôt de marketplace, par `GitSyncRepository` / `GitHubCli` ; droit de push lu par gh.
- HAICtor.Core, nouveau `CustomCommandsViewModel` pour l'onglet, testable sans interface.
- HAICtor : onglet "Commandes" dans `SettingsContent`, formulaire `CustomCommandDialog` avec emplacements plugins et phrase d'explication, menu des actions rapides (Modifier et Supprimer pour un plugin modifiable).
- Traductions dans `FrenchCatalog`.
- Tests : déplacement personnelle vers plugin et retour, refus de nom pris, échec du push sans perte de la commande, version augmentée.
- Cahier des charges principal : section "Actions rapides" mise à jour.

## Décisions et questions ouvertes

### Décisions prises

- Gestion dans un nouvel onglet "Commandes" des Paramètres.
- Plugins proposés : ceux dont le dépôt accepte un push du compte GitHub connecté. Générique.
- Publication d'un coup : version, commit, push, mise à jour de la marketplace et du plugin installé, pour que la commande soit utilisable aussitôt.
- Formulaire de création : plugins modifiables proposés comme emplacements, avec une phrase expliquant chaque emplacement.
- Commande d'un plugin modifiable : Modifier, Supprimer et Déplacer, chacun publié comme un ajout.
- Copie de travail propre à HAICtor (`%LOCALAPPDATA%\HAICtor\plugins`) : les dossiers de Claude Code sont écrasés à chaque mise à jour.

### Questions ouvertes

Questions ouvertes : aucune
