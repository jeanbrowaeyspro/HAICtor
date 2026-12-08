# Cahier des charges : HAICtor, client Claude Code en C#

## Objectif

Remplacer l'application de bureau Claude Code par une application légère, qui reprend uniquement l'onglet Code. Pas d'onglet Chat ni autre onglet. L'application lance Claude Code dans un terminal intégré, pour limiter la consommation de mémoire. La conversation s'affiche par défaut dans un chat graphique, le terminal brut reste affichable en secours.

## Technologies

- C# avec WPF (ou WinUI si plus adapté)
- Terminal intégré qui exécute Claude Code en ligne de commande
- Une icône pour l'application, et packaging en exécutable

## Notions à distinguer

- **Session** : une conversation avec Claude Code, avec son propre historique. C'est l'élément de base.
- **Projet** : le dossier de travail réel qui contient le code et les fichiers.
- **Environnement** : le réglage d'exécution enregistré, réutilisable pour lancer une session.
- **Groupe** : un dossier de rangement, qui peut contenir d'autres groupes et des projets (voir Groupes imbriqués).

## Barre latérale gauche

L'objectif principal : que l'on distingue au premier coup d'oeil les projets, les environnements et les sections, ce que l'application officielle ne permet pas bien.

- Arborescence claire : groupes imbriqués, puis projets, avec les environnements clairement distincts
- Une icône et une couleur différentes pour chaque type d'élément
- Les sessions s'affichent sous l'élément auquel elles sont rattachées
- Sessions libres d'un groupe, sans projet : directement sous le groupe, avant ses sous-groupes et ses projets, avec une icône de discussion. Pastille, renommage, archivage, historique et filtres comme pour les autres sessions
- Bouton "+" à droite du nom d'un groupe ou d'un projet, visible au survol ou sur la ligne sélectionnée (info-bulle "Nouvelle session") : nouvelle session libre du groupe, ou nouvelle session dans le premier environnement du projet. Le clic ne sélectionne, ne déplie ni ne glisse la ligne
- Bouton "Nouvelle session" de la barre d'outils : comme Ctrl+N sur l'élément sélectionné, sinon session libre du groupe "Non classées", créé s'il manque
- Filtres par statut, groupe, projet et environnement
- Indicateur d'état de chaque session : en cours, en attente de réponse, terminée
- État visible d'un coup d'oeil, par une pastille devant chaque session :
  - Travaille : pastille bleue animée, nom en gras
  - Attend une réponse ou une validation : pastille orange vif clignotante, ligne surlignée en orange
  - Terminée ou inactive : pastille grise, texte atténué
  - Un groupe ou un projet replié montre la pastille la plus urgente de ses sessions
  - Pastille orange sur l'icône de la barre des tâches dès qu'une session attend
- Attente d'une validation détectée de façon fiable par les hooks de Claude Code, passés par HAICtor au lancement de chaque session
- Archivage d'une session par son menu (Archiver), une à la fois : arrêtée si elle tourne, elle quitte l'arbre et passe dans la rubrique "Archivées" en bas de la barre latérale, repliée par défaut, qui donne le projet de chaque session. Sélectionnée, elle affiche son historique comme une session arrêtée. Son menu : Restaurer (retour à sa place) et Supprimer. Une session liée à l'application Claude y est archivée ou restaurée de même (champ isArchived de son fichier, seul champ changé)
- Suppression d'un projet : après la confirmation, deuxième question "Supprimer aussi le dossier <chemin> du disque ?", Non par défaut. Oui envoie le dossier à la Corbeille de Windows, jamais de suppression définitive. En cas d'échec, un message le dit et le projet reste retiré de la liste
- Suppression d'un groupe : même question pour les dossiers de ses projets et de ses sessions libres, sous-groupes compris, listés dans le message avec ceux qui restent sur le disque. Environnement et session : aucune question sur le disque
- Jamais proposés à la Corbeille : une racine de disque, le dossier de l'utilisateur (et Documents, Bureau, Windows, Program Files), un dossier qui contient le dossier d'un projet restant, un dossier absent. Un dossier qui est exactement celui d'un projet restant (projet en double, par exemple dans "Non classées") est proposé, la question cite ces projets, qui restent dans la liste

## Gestion des sessions

- Création, reprise et fermeture d'une session
- Possibilité de garder peu de sessions actives pour économiser la mémoire, chaque session étant rattachée à un projet et à un environnement
- Une session fermée libère son processus et reste reprenable depuis l'historique

## Sessions partagées avec l'application Claude

- Une session créée dans l'onglet Code de l'application Claude s'ouvre aussi dans HAICtor, et inversement
- Sessions de l'application : lues dans son dossier de données (%LOCALAPPDATA%\Claude-Data), sans jamais supprimer les fichiers des sessions de l'application, ni les modifier sauf pour l'archivage (archivage et restauration faits dans HAICtor reportés dans l'application). Seules les sessions dont le fichier .jsonl existe apparaissent dans la barre latérale, celles archivées dans l'application dans la rubrique "Archivées"
- Rangement : dans le projet du même dossier (comparaison sans tenir compte de la casse), en session libre du groupe quand le dossier est celui des sessions libres d'un groupe, sinon dans un projet de ce dossier créé dans le groupe "Non classées". Une session déjà connue de HAICtor n'est jamais ajoutée deux fois, une session supprimée dans HAICtor n'est plus reprise
- Ouvrir une session de l'application dans HAICtor la reprend (`claude --resume`) dans son dossier
- Lecture au démarrage, puis à chaque changement du dossier de l'application et toutes les 30 s, sans bloquer l'interface
- Sessions de HAICtor déjà lancées : inscrites dans l'application par un nouveau fichier, écrit à côté puis renommé. Ensuite, HAICtor n'y change que trois choses, tous les autres champs restant tels quels : l'archivage (archivage et restauration dans HAICtor), le rattachement de la session Remote Control ouverte par Claude Code (champ bridgeSessionIds, pour qu'elle n'apparaisse pas en double dans le groupe "Remote Control"), et le titre, quand il est encore automatique ou après un renommage dans HAICtor. Le lien entre les deux sessions est gardé dans sessions.json, une session supprimée dans l'application n'y est pas réinscrite
- Réglage "Afficher les sessions de HAICtor dans l'application Claude" dans Paramètres, coché par défaut. Sans dossier de l'application, rien n'est écrit et aucun message n'apparaît
- Une session ne tourne jamais à deux endroits à la fois : avant de la reprendre, HAICtor vérifie qu'aucun processus de Claude Code ne l'a déjà ouverte (application, autre terminal) et que son fichier .jsonl n'a pas été écrit hors de HAICtor dans la dernière minute. Sinon un message le dit et la session n'est pas ouverte

## Contraintes

- Consommation mémoire la plus faible possible
- Interface sobre, sans onglet inutile
- Aucune fenêtre qui s'ouvre toute seule pendant le travail
- Application générique, distribuable à d'autres personnes : aucun chemin, compte ou groupe propre à un utilisateur écrit en dur
- Connexions GitHub (dépôt des réglages et des skills) et Claude propres à chaque utilisateur

## Hiérarchie de travail

On travaille toujours dans cet ordre : un projet, puis un environnement rattaché à ce projet, puis des sessions lancées dans cet environnement. Les projets peuvent être rangés dans des groupes imbriqués (voir la section Groupes imbriqués). Seule exception : les sessions libres d'un groupe, sans projet ni environnement.

- Session libre : lancée par "Nouvelle session" du menu d'un groupe, par son bouton "+" ou par Ctrl+N sur le groupe, sans aucune question (ni dossier, ni environnement), avec le réglage des nouvelles sessions des Paramètres. Elle se reprend, s'ouvre dans l'application Claude, se compacte et se vide (/clear) comme une session de projet, avec Remote Control
- Dossier de travail des sessions libres : un par groupe, `%LOCALAPPDATA%\HAICtor\Groupes\<identifiant du groupe>`, créé au premier lancement et partagé par les sessions libres du groupe (mémoire et CLAUDE.md communs). Le menu du groupe propose "Ouvrir le dossier des sessions" (Explorateur) et "CLAUDE.md du groupe" (ouvert dans l'éditeur, créé vide s'il manque)
- Une session libre n'a pas de réglage propre d'environnement : elle part toujours du réglage général des nouvelles sessions

- Créer un projet crée en même temps son environnement : local, dans le dossier du projet, du même nom que le projet, sans étape de plus. Un projet existant sans environnement en reçoit un de la même façon à l'ouverture.
- Tant qu'un projet n'a qu'un seul environnement, l'étage environnement n'est pas affiché : les sessions sont directement sous le projet (ex. Clients / Scierie / Ligne / sessions) et les actions de l'environnement (nouvelle session, modifier l'environnement et ses variables) sont dans le menu du projet. Un double-clic ou "Nouvelle session" sur le projet lance une session dans cet environnement.
- Dès qu'un deuxième environnement est ajouté au projet, les environnements apparaissent comme sous-niveaux du projet, avec leurs sessions. Revenu à un seul environnement, le projet retrouve l'affichage sans l'étage.
- Une session déposée sur un projet à un seul environnement va dans cet environnement. Le filtre d'environnement retient aussi les projets dont l'environnement unique porte le nom choisi.
- Fiche d'un groupe, d'un projet ou d'un environnement (zone centrale) : nom, place, dossier du projet, réglages de lancement modifiables, voir `CDC/CDC_Fiche_Modifiable.md`.

## Jauge d'utilisation en direct

Une jauge toujours visible dans l'interface, sans aller dans les paramètres.

- Deux barres : utilisation de la fenêtre de 5 heures et utilisation de la semaine
- Pourcentage consommé et heure de remise à zéro pour chaque barre
- Mise à jour en continu
- Statistiques d'utilisation (tokens, modèle, effort, limite estimée en tokens, coût indicatif) : voir `CDC\CDC_Statistiques.md`

## Mémoire et paramètres, lisibles et visibles

Plus rien d'opaque : tout est stocké dans des fichiers texte que l'on peut voir et modifier.

- Deux niveaux seulement : réglages liés à l'utilisateur (valables partout) et réglages liés à un projet
- Chaque projet donne un accès direct à son fichier claude.md et à sa mémoire
- Affichage en arbre dépliable, organisé par titres, lisible par un humain
- Vue séparée pour le claude.md global de l'utilisateur
- Instructions et skills stockés dans des fichiers, synchronisés via GitHub pour les retrouver sur n'importe quelle machine

## Paramètres de l'application

- Case à cocher : démarrer l'application avec Windows
- L'application suit le thème clair ou sombre du système

## Connexion aux comptes

- Connexion visuelle au compte GitHub, intégrée à l'application, sans passer par un terminal
- Connexion Anthropic : un écran qui lance la connexion du Claude Code déjà installé sur la machine, qui gère lui-même son authentification (l'application ne la gère pas)
- Aucune manipulation en ligne de commande pour l'utilisateur

## Exécution de commandes

- Quand Claude propose une commande à exécuter, un clic ouvre un volet terminal à droite de la fenêtre, comme dans Claude Code
  - bouton "Exécuter" à côté de "Copier" sur les blocs de commande du chat (sans langage, langage de shell, ou commande commençant par "!") : le volet droit se déplie s'il est replié, l'onglet Terminal s'affiche et la commande y part, sans le "!" du mode commande de Claude Code. Le même envoi se fait depuis une sélection dans le terminal brut de Claude (clic droit "Exécuter dans le terminal", Ctrl+Maj+Entrée)
- La commande s'exécute directement dans l'application, avec sa sortie visible dans ce volet

## Synchronisation des réglages

L'objectif : changer de PC sans rien reconfigurer.

- Les réglages, les claude.md, les skills et les commandes de Claude Code sont synchronisés avec un dépôt GitHub privé propre à chaque utilisateur, choisi à sa première connexion
- Sur un nouveau PC : connexion GitHub dans l'application, récupération du dépôt, remise en place automatique de toute la configuration
- Ensuite, les modifications sont poussées automatiquement vers le dépôt
- Jamais d'identifiants de connexion ni de clés API dans le dépôt, uniquement les réglages

## Maîtrise de la mémoire

L'application doit éviter les processus fantômes qui consomment de la RAM sans raison.

- L'application suit chaque processus qu'elle lance, y compris les processus enfants
- Quand une session se ferme, tous ses processus sont arrêtés, sans exception
- Affichage de la mémoire consommée par session, pour repérer immédiatement ce qui traîne
- À la fermeture de l'application, aucun processus ne doit rester actif

## Sous-agents

- Volet à droite listant tous les sous-agents lancés par la session
- Sous-agents rangés en deux groupes, comme le panneau des tâches de l'application Claude : "En cours" toujours en haut, déplié, et "Terminés" toujours en bas, replié par défaut et dépliable d'un clic sur son en-tête (état gardé pendant que l'application est ouverte), avec le nombre d'éléments dans chaque en-tête. Un sous-agent qui se termine, échoue ou est arrêté passe de lui-même dans "Terminés", son état restant indiqué sur sa ligne
- Un clic sur un sous-agent ouvre son détail complet, comme si c'était une session lancée directement : échanges, outils utilisés, résultat
- Temps écoulé affiché en direct pour chaque sous-agent
- Liste des tâches en cours d'exécution

## Nom de l'application

- Nom : HAICtor, utilisé pour l'exécutable, la fenêtre et l'icône
- Le nom complet, Home Artificial Intelligence Cockpit, apparaît uniquement dans la fenêtre À propos
- Le nom reste neutre vis-à-vis des fournisseurs, pour pouvoir ajouter d'autres IA que Claude plus tard

## Installeur

- Un installeur Windows pour installer HAICtor avec son icône, ses raccourcis et sa désinstallation propre
- Le démarrage avec Windows reste réglable depuis les paramètres de l'application
- Prérequis installés par HAICtor lui-même, après validation de l'utilisateur, sans manipulation en ligne de commande :
  - Pour HAICtor : .NET 10 Desktop Runtime, installé par l'installeur Windows avant HAICtor (HAICtor en a besoin pour démarrer)
  - Pour travailler avec l'IA : Claude Code, Git pour Windows (nécessaire à Claude Code), Python pour les scripts, Node.js pour les serveurs MCP, GitHub CLI
  - Écran listant chaque prérequis avec son état (présent, version, absent), une case à cocher par élément et un bouton Installer
  - Installation par winget, sans fenêtre qui s'ouvre, avec la progression affichée dans HAICtor
  - Liste des prérequis dans un fichier de configuration, pour en ajouter sans modifier le code
  - Vérification au premier lancement et accessible ensuite depuis les paramètres
  - Versions visibles d'un coup d'oeil pour chaque prérequis : version installée et dernière version disponible
  - Mises à jour des prérequis proposées automatiquement (vérification au démarrage), installées après accord de l'utilisateur
- Code source dans un dépôt GitHub privé de l'auteur : compilation, installeur et publication de chaque version (GitHub Release) automatiques par GitHub Actions
- Mise à jour automatique : au démarrage, HAICtor cherche une nouvelle version, la télécharge et l'installe après accord de l'utilisateur
- Accès aux mises à jour par un jeton créé par l'auteur, en lecture seule et limité au dépôt de HAICtor, embarqué dans l'application : l'utilisateur n'a rien à configurer
- Jeton à renouveler avant son expiration, par une version qui embarque le nouveau jeton

## Icône

- Une icône propre à HAICtor, au format .ico avec plusieurs tailles
- Utilisée pour l'exécutable, la fenêtre, la barre des tâches et l'installeur

## Accès depuis le téléphone

- HAICtor lance chaque session de Claude Code avec l'option Remote Control, pour qu'elle apparaisse dans l'onglet Code de l'application mobile Claude
- Depuis le téléphone, on suit la session et on la pilote, alors qu'elle continue de tourner sur le PC
- Contraintes : connexion par abonnement uniquement (pas de clé API), PC allumé et session active
- Case à cocher Remote Control pour chaque session, cochée par défaut

## Fonctionnalités de session

- Modes de permission : Manuel, Accepter les modifications, Plan, Auto, avec un sélecteur sous la zone de saisie, modifiable en cours de session
- Choix du modèle et du niveau d'effort, modifiable en cours de session
- Vue des modifications : diff fichier par fichier, avec commentaires ligne par ligne renvoyés à Claude
- Jauge de contexte par session, en pourcentage, avec un bouton pour compacter
- Compactage en arrière-plan, sans bloquer la session :
  - Déclenché par un bouton ou par un seuil de la jauge réglable (ex. 70 %), seuil comparé au remplissage mesuré par Claude Code (barre d'état), jamais à l'estimation tirée de l'historique
  - Porte toujours sur la session où il a été déclenché : copie dans le dossier de projet de cette session, bandeau, bascule et résultat attachés à elle et visibles seulement quand elle est affichée
  - HAICtor copie l'historique de la session et le fait résumer par un Claude Code invisible, pendant que la session continue
  - Quand le résumé est prêt, HAICtor propose de basculer : nouvelle session avec le résumé (qui cite l'historique de la session d'origine), les derniers échanges gardés tels quels par Claude Code et les échanges faits entre-temps, puis fermeture de l'ancienne et libération de son processus
  - Le résumé consomme le quota comme un /compact normal
  - La nouvelle session a un autre identifiant et apparaît comme une nouvelle session sur le téléphone
  - À vérifier : /compact sur une copie de session sans fenêtre (--fork-session), sinon HAICtor demande lui-même le résumé
- Indicateur d'activité dans le chat, sous la dernière bulle, pendant que Claude travaille : étoile animée, mot ou tâche en cours, temps écoulé et jetons repris de la ligne d'activité du terminal, tâche en cours ou suivante dessous (l'interruption reste au bouton Interrompre de la saisie). Sans ligne lisible, "Claude travaille…" avec le temps écoulé. Il disparaît à la fin de la réponse ou quand une question ou un choix s'affiche
- Réponse de Claude visible pendant son écriture : texte lu sur l'écran du terminal au-dessus de la ligne d'activité, affiché en texte brut atténué dans le fil, puis remplacé par la réponse mise en forme dès que Claude Code l'écrit dans le .jsonl. Rien n'est affiché quand le début du message est sorti de l'écran du terminal
- Liste des tâches de Claude (TodoWrite, TaskCreate) : carte "Tâches n/total" au-dessus de l'indicateur d'activité, dépliée d'un clic sur la liste, tâche en cours en gras, disparue quand tout est fait
- /clear : HAICtor suit le nouveau fichier .jsonl de la session (identifiant donné par le hook SessionStart), l'enregistre pour les reprises et le compactage, et vide le chat
- Notification Windows quand une session termine ou attend une validation
- Worktree Git par session, activable par une case à cocher pour isoler chaque travail
- Joindre du contexte : @fichier, glisser-déposer d'images et de PDF
  - fait dans le chat : bouton trombone (choix de plusieurs fichiers), Ctrl+V d'une image ou de fichiers copiés dans l'Explorateur (un texte reste collé comme du texte), glisser-déposer de fichiers sur la saisie
  - fait dans le chat : "@" en début de mot ouvre la liste des fichiers et dossiers du projet, filtrée au fil de la frappe (fichiers donnés par git, .gitignore respecté, sinon parcours sans bin, obj, node_modules ni .git), le choix insère @"chemin"
- Menu « / » listant les commandes et les skills, avec gestion visuelle des plugins et des serveurs MCP
  - fait dans le chat : "/" en début de saisie ouvre la liste des commandes intégrées, des commandes personnalisées (.claude/commands de l'utilisateur et du projet), des skills et des commandes des plugins activés, avec leur description, filtrée au fil de la frappe (flèches, Entrée ou Tab pour choisir, Échap pour fermer)
- Volet fichiers : clic sur un chemin pour l'ouvrir, et « Ouvrir dans » l'éditeur ou l'Explorateur
  - fait : onglet "Fichiers" du volet droit, après "Modifications". Liste des fichiers du projet (400 au plus, filtre par mots), fichiers modifiés non commités en tête avec une pastille, puis les fichiers à aperçu riche. Liste et aperçu relus quand un fichier du dossier change
  - Aperçu Markdown mis en page avec les schémas Mermaid (mermaid 11.4.1 livré avec HAICtor, sans accès Internet), dans le thème clair ou sombre de HAICtor. Case "Modifications" (cochée par défaut) : blocs ajoutés ou modifiés marqués en vert, lignes supprimées montrées barrées en rouge, avec le nombre de lignes ajoutées et supprimées
  - CSV et TSV en tableau (séparateur deviné, 5 000 lignes au plus), images, PDF, pages HTML et SVG, texte brut pour les autres fichiers, aucun aperçu pour les binaires
  - Pages HTML affichées comme dans un navigateur, avec leurs feuilles de style et images relatives. Liens externes ouverts dans le navigateur de Windows, liens vers un fichier du projet ouverts dans l'aperçu
  - Bouton "Ouvrir" vers le logiciel associé au fichier. Clic sur un fichier Markdown, CSV, image, PDF ou HTML envoyé dans le fil : ouvert dans l'onglet Fichiers
  - Markdown, PDF et HTML passent par le runtime Microsoft Edge WebView2 (présent sur Windows 10 et 11 à jour), seul moyen d'afficher HTML, PDF et Mermaid dans WPF

## Confort d'utilisation

- Question rapide sans polluer la session (équivalent de /btw)
  - fait dans le chat : "Envoyer en question rapide (/btw)" dans le menu de la flèche du bouton Envoyer ("Envoyer différemment", le texte de la saisie devient la question, grisé si la saisie est vide ou si la question rapide n'est pas possible) ou "/btw question" tapé dans la saisie, possible même pendant que Claude travaille
  - réponse d'un Claude Code invisible qui reprend une copie jetable de la session (`--resume`, `--fork-session`, `--no-session-persistence`, sans outils) : il connaît la conversation, mais rien n'est ajouté à son historique
  - réponse dans une carte au-dessus de la saisie, refermable par sa croix (qui abandonne une réponse encore attendue), jamais dans le fil. Une nouvelle question remplace la carte
- Modes d'affichage de la conversation : normal, avec réflexion, détaillé
  - fait : réflexion de Claude dans le fil, repliée sous "Réflexion" et dépliée d'un clic, masquable par un réglage (case "Afficher la réflexion de Claude dans le chat", cochée par défaut)
- Archivage des sessions
- Volets déplaçables et deux sessions affichables côte à côte
- Raccourcis clavier
  - fait : dans la saisie du chat, flèche haut ou bas sur la première ou la dernière ligne pour reprendre les messages envoyés de la session, Ctrl+R pour les chercher, Maj+Tab pour le mode de permission suivant, Échap pour interrompre un tour, Maj+Échap pour la pause. Dans la fenêtre, Ctrl+N nouvelle session dans le projet sélectionné (session libre si c'est un groupe ou une session libre), Ctrl+Tab et Ctrl+Maj+Tab session ouverte suivante ou précédente, Ctrl+F recherche dans la session affichée (barre latérale si aucun chat n'est affiché), Ctrl+Maj+F recherche de la barre latérale
- Recherche dans la session (Ctrl+F)
  - fait : champ en haut à droite du fil, compteur "3 / 12" ou "Aucun résultat", flèches précédente / suivante, options Respecter la casse, Mot entier, Ignorer les accents, croix de fermeture. Entrée occurrence suivante, Maj+Entrée précédente, Échap ferme et efface le surlignage
  - porte sur tout le texte affiché du fil (messages, réponses, réflexion si affichée, étapes, résumés, notices, réponses aux questions), blocs repliés dépliés à l'arrivée sur une occurrence. Pas en mode terminal
  - toutes les occurrences visibles surlignées, la courante d'une autre couleur et amenée à l'écran. La recherche part du haut de la partie visible du fil et suit la frappe, les options et l'arrivée de nouveaux messages
- Environnements enregistrés avec leurs variables d'environnement, en local, SSH ou WSL

## Rappels

Rappels programmés, gérés dans les Paramètres, onglet "Rappels".

- Liste des rappels : texte (première ligne), répétition en clair, prochaine échéance, case "Actif". Boutons Ajouter, Modifier, Dupliquer et Supprimer (avec confirmation). Chaque changement est enregistré aussitôt : "Annuler" des Paramètres ne le défait pas
- Formulaire d'un rappel :
  - texte sur plusieurs lignes, obligatoire
  - répétition : une fois (date et heure), toutes les X minutes ou heures (plage horaire facultative "Seulement de ... à ..."), tous les jours à HH:MM, certains jours de la semaine (raccourci "Jours ouvrés") à HH:MM, tous les mois le jour N à HH:MM (jour absent du mois ramené au dernier jour)
  - bornes facultatives "À partir du" et "Jusqu'au"
  - case "Son de cloche"
  - aperçu des trois prochaines échéances, mis à jour pendant la saisie
  - saisie invalide signalée sous le formulaire, "Enregistrer" désactivé
- Intervalle en minutes ou en heures : compté depuis minuit, ou depuis le début de la plage horaire, chaque jour
- Quand un rappel sonne :
  - bandeau en haut de la fenêtre principale, sous le menu : cloche qui se balance, heure prévue et texte. Plusieurs rappels s'empilent et restent jusqu'à une action
  - actions : "C'est fait", "Rappeler dans" 5 min, 15 min ou 1 h, "Désactiver ce rappel"
  - la fenêtre clignote dans la barre des tâches si elle n'est pas au premier plan. Aucune fenêtre ne s'ouvre seule et la fenêtre n'est jamais mise au premier plan
  - notification Windows avec le même texte, comme pour les sessions en attente
  - son de cloche intégré à HAICtor si la case est cochée
- Rappels manqués (HAICtor fermé, veille, changement d'horloge) : une seule notification par rappel, avec la mention "prévu à HH:MM" (ou "prévu le ... à HH:MM" un autre jour), puis le rappel repart sur sa prochaine échéance. Un rappel "une fois" passé et acquitté devient inactif. Vérification au démarrage, au réveil de la veille et au changement d'horloge
- Barre de menu : icône de cloche avec le prochain rappel en info-bulle. Un clic ouvre les Paramètres sur l'onglet "Rappels". Icône masquée s'il n'y a aucun rappel actif à venir
- Stockage : fichier `%APPDATA%\HAICtor\reminders.json`, écrit de façon sûre (fichier temporaire puis remplacement), synchronisé via GitHub (`haictor/reminders.json`) sans l'état d'échéance, propre à chaque poste
- Conception : moteur de planification dans HAICtor.Core, testable sans interface, horloge injectée, une seule minuterie pour tous les rappels

## Actions rapides (commandes personnalisées)

Envoyer d'un clic une commande "/" de Claude Code, sans la taper. Les commandes restent des fichiers de Claude Code, utilisables aussi dans le terminal.

- Bouton carré "Actions rapides" avec un éclair, à côté du trombone, à la place de l'ancien bouton "?" de la question rapide
- Puis les commandes disponibles, rangées par origine
  - Personnelles : `~/.claude/commands`
  - Projet : `.claude/commands` du dossier de la session
  - Plugins : une rubrique par plugin installé et activé, nom préfixé par le plugin (ex. `/outils-dev:publier-essai`)
- Chaque ligne : nom et description (champ `description` de l'en-tête du fichier, sinon sa première ligne). Champ de recherche en haut du menu
- Clic : la commande part comme un message tapé, en file si Claude travaille. Maj+clic : elle est mise dans la saisie sans partir, pour ajouter des arguments
- Liste relue à chaque ouverture du menu, sans surveillance permanente des dossiers
- "Nouvelle commande..." en bas du menu : formulaire avec nom (minuscules, chiffres et tirets), description, instructions sur plusieurs lignes et emplacement (Personnelle par défaut, Projet, ou un plugin modifiable), expliqué par une phrase sous le choix. HAICtor écrit `<nom>.md` avec en-tête `description` et `disable-model-invocation: true`, pour que la commande ne soit pas chargée dans le contexte entre deux usages. Elle est utilisable aussitôt, dans HAICtor comme dans le terminal
- Créer depuis un message : au survol d'une bulle de l'utilisateur, bouton "Créer une commande" à côté de "Modifier" et "Revenir ici". Même formulaire, instructions préremplies avec le texte du message, sans les mentions des pièces jointes
- Clic droit sur une commande personnelle, de projet ou d'un plugin modifiable : Modifier (même formulaire), Déplacer vers, Ouvrir le fichier, Supprimer (après confirmation, fichier envoyé à la Corbeille, ou retiré du dépôt du plugin). Autre commande de plugin : Ouvrir le fichier seulement
- Plugin modifiable : plugin installé et activé dont le compte GitHub connecté (onglet Synchronisation) peut envoyer vers le dépôt de la marketplace. Toute écriture y est publiée d'un coup : version +0.0.1, commit, envoi, puis mise à jour de la marketplace et du plugin par Claude Code. Un échec annule tout, la commande reste à son emplacement d'origine
- Onglet Commandes des Paramètres : mêmes actions que le clic droit, plus Nouvelle et Actualiser, liste groupée par emplacement avec recherche. Détail : `CDC/CDC_Commandes_Personnalisees.md`
- Nom déjà pris à l'emplacement choisi : message, aucun fichier écrasé
- Application générique : dossiers tirés du profil de l'utilisateur, aucune commande fournie par HAICtor
- Conception : lecture et écriture des commandes dans HAICtor.Core, testables sans interface

## Architecture retenue

Terminal intégré pour la conversation, lecture des fichiers de Claude Code pour les volets. Pas de sortie structurée (stream-json), qui obligerait à redessiner toute la conversation.

- La conversation tourne dans un terminal intégré qui exécute le vrai Claude Code : permissions, commandes "/", skills, Remote Control et connexion par abonnement fonctionnent sans redéveloppement
- Chat graphique, vue par défaut de chaque session, à la place du terminal qui reste caché à sa taille :
  - fil lu dans le fichier .jsonl de la session : messages de l'utilisateur en bulles à droite, réponses de Claude en Markdown à gauche, lignes de Claude Code (commande, interruption), résumé de compactage et texte de reprise d'une session compactée repliés sur leur début (deux lignes terminées par "...", dépliés au clic), texte à une taille de base unique (16) dont découlent celles du code et des interlignes
  - appels d'outils hors du fil : seulement dans l'onglet Commandes. La ligne d'activité ajoute le nombre de sous-agents en cours ("2 tâches en cours")
  - onglet Commandes à droite, après Sous-agents : appels d'outils de la session affichée dans l'ordre, repliés sur leur nom, leur résumé, leur heure et leur état (en cours, terminé, échec), détail (paramètres, résultat) au clic, la liste suit la fin sauf si l'utilisateur est remonté
  - résultat d'un outil MCP en JSON : tableau pour une liste d'objets (à la racine ou seule propriété de la racine, 1000 premières lignes), arbre dépliable sinon, lien "Afficher le texte" pour revenir au texte brut. Images d'un résultat (tout outil) en vignettes, ouvertes dans la visionneuse au clic
  - le fil suit la fin de la conversation, sauf si l'utilisateur est remonté
  - saisie sur plusieurs lignes, bien distincte du fil (bordure marquée, fond plus clair en thème sombre, blanc en thème clair), texte à la taille des messages : Entrée envoie, Maj+Entrée passe à la ligne, texte tapé dans le terminal caché (collage protégé pour les textes longs ou sur plusieurs lignes), bouton Envoyer avec une flèche "Envoyer différemment", bouton Pause / Reprendre, bouton Interrompre avec le carré habituel d'arrêt (Échap)
    - Pause (symbole pause, pendant que Claude travaille) : Claude s'arrête proprement dès qu'il peut, avant son prochain outil ou juste après l'outil en cours, sans rien couper au milieu. Le relais répond aux hooks PreToolUse, PostToolUse et PostToolUseFailure `{"continue": false, "stopReason": ...}` tant qu'un fichier "pause" est présent dans le dossier de la session, sous-agents compris. Entre le clic et l'arrêt, le bouton reste enfoncé ("Pause demandée"), un second clic annule. La demande est effacée à la fin du tour, à l'arrêt de Claude Code et à l'envoi d'un message. Maj+Échap dans la saisie
    - Reprendre (symbole lecture, quand Claude ne travaille pas) : envoie la saisie, ou "reprends" si elle est vide. Session arrêtée : la session est relancée (--resume) et le message part dès que Claude Code est prêt, comme tout message tapé dans une session arrêtée
  - pièces jointes : vignettes (images) ou noms (autres fichiers) au-dessus de la saisie, avec une croix pour les retirer, puis dans la bulle du message envoyé. Elles partent avec le texte, une mention `@"chemin complet"` par ligne à la fin du message : Claude Code lit chaque fichier comme son outil Read (image vue en image, PDF, texte). Les guillemets et l'espace final évitent sa conversion des chemins d'images collés, qui perd la touche Entrée envoyée pendant la lecture. Images collées enregistrées en PNG dans %LOCALAPPDATA%\HAICtor\attachments, supprimées après 14 jours
  - demandes d'autorisation en cartes au-dessus de la saisie : outil, commande ou fichier, Autoriser, Autoriser pour cette session et Toujours autoriser (si Claude Code propose des règles : mêmes règles, oubliées à la fin de la session ou enregistrées là où Claude Code les propose), Refuser, Répondre dans le terminal
  - bouton Modifier les règles sur la carte (si Claude Code propose une règle) : ouvre l'éditeur des permissions avec la règle ajoutée aux règles autorisées des réglages locaux, la demande reçoit Autoriser ou Refuser d'après la liste où la règle est enregistrée
  - éditeur des permissions de Claude Code, ouvert aussi depuis le détail du projet (nombre de règles autorisées, demandées, refusées, lien Modifier) : un onglet par fichier (réglages de l'utilisateur, du projet partagés, locaux au poste), règles autorisées, demandées, refusées et dossiers supplémentaires une par ligne, autres réglages du fichier gardés
  - les cartes passent par le hook PermissionRequest : HAICtor.Relay écrit la demande dans le dossier de la session et attend la réponse d'HAICtor. Terminal affiché, carte renvoyée au terminal ou HAICtor fermé : le relais rend la main et Claude Code pose sa question dans le terminal
  - questions à choix de Claude (AskUserQuestion) et plan à valider (ExitPlanMode) : carte dans le fil, tirée de la demande d'autorisation de l'outil (hook PermissionRequest) et répondue par ce hook, sans passer par le terminal. Par question : titre, texte, un bouton par choix avec sa description dessous (le choix "(Recommended)" mis en avant), cases à cocher et Valider en choix multiple, champ de réponse libre. Plusieurs questions : réponses envoyées ensemble par Valider. Plan : texte mis en forme, bouton "Modifier le plan" qui l'ouvre en Markdown modifiable (le plan modifié est celui que Claude reçoit à l'acceptation, marqué "modifié"), et choix du terminal ("Oui, et accepter les modifications d'office", "Oui, en validant chaque modification"), la réponse libre renvoie au plan avec le texte tapé. Boutons "Répondre dans le terminal" (la question est rendue à Claude Code, qui la pose dans le terminal) et "Annuler" (arrête Claude, comme Échap)
    - HAICtor répond au clavier dans le terminal caché (flèches, texte, Entrée, écran de relecture), après avoir vérifié à chaque étape que le menu affiché est celui attendu. Sinon, question illisible ou "Répondre dans le terminal" : bandeau avec un bouton pour afficher le terminal
    - la carte disparaît dès que la question est répondue ou refermée, dans HAICtor ou dans le terminal
  - autre question à laquelle seul le terminal peut répondre (confiance du dossier, /model, /resume, autorisation posée dans le terminal) : même bandeau
  - ce que ni les hooks ni le .jsonl ne donnent est lu sur l'écran du terminal caché : ligne d'activité, suggestion de réponse, menus, et réponse en cours d'écriture (bulle provisoire placée après les éléments lus dans le .jsonl, avant les messages envoyés en attente)
  - retour en arrière (équivalent de /rewind) : au survol d'une bulle de l'utilisateur, boutons "Modifier" et "Revenir ici". "Revenir ici" ouvre un menu : conversation seule, code seul, conversation et code. Échap deux fois dans une saisie vide ouvre le menu /rewind de Claude Code dans le terminal
  - duplication : au survol d'une bulle de l'utilisateur, bouton "Dupliquer ici". Copie du .jsonl jusqu'à la réponse à ce message (le message suivant et la suite sont retirés), dans une nouvelle session "<nom> (copie)" rangée juste sous celle d'origine, lancée et sélectionnée. La session d'origine n'est pas touchée
    - HAICtor tape /rewind dans le terminal caché, lit l'écran à chaque étape, descend jusqu'au message (reconnu par le début de son texte) et choisit l'option demandée. Si un écran n'est pas celui attendu ou ne répond pas, le terminal s'affiche sur le menu ouvert pour finir à la main
    - le fil suit l'état réel : le message et sa suite disparaissent du fil une fois le retour fait (et son texte revient dans la saisie vide, comme dans Claude Code), et le fil relu dans le .jsonl ne garde que la branche où la conversation a repris
    - "Modifier" remet aussitôt le texte du message dans la saisie et revient juste avant lui (conversation). Le message modifié part par Entrée, une Entrée pendant le retour attend sa fin
    - pendant que Claude travaille : retour en arrière refusé, avec une indication sous la saisie (l'interrompre d'abord)
- Terminal brut en secours : bouton en haut de la session ou Ctrl+Maj+T, dans les deux sens. Les commandes "/" interactives sans argument (/model, /config, /mcp...) l'affichent d'elles-mêmes
- Volets sous-agents, jauge de contexte, temps écoulé et état de session : lus dans les fichiers .jsonl que Claude Code écrit pour chaque session dans ~/.claude/projects/
- Diff : lu par git diff dans le dossier du projet, les commentaires sont envoyés à Claude en les tapant dans le terminal
- Sélecteurs de mode, modèle, effort et bouton Compacter : envoient la commande correspondante dans le terminal (/model, /compact...)
- Jauges 5 h et semaine : lues par la barre d'état (statusLine) que HAICtor passe à chaque session qu'il lance (option `--settings`), sans toucher à la configuration de Claude Code de l'utilisateur
- État des sessions : hooks de Claude Code (attente de validation, fin de réponse) passés de la même façon

## Groupes imbriqués

Organisation des projets sur plusieurs niveaux, comme une arborescence de dossiers.

- Un groupe peut contenir d'autres groupes, sur autant de niveaux que nécessaire
- Un groupe peut aussi contenir directement des projets
- Exemple : le groupe Client A contient les groupes Projet A et Client B, et chacun contient ses projets (Machine, Atelier, etc.)
- Les sessions restent rattachées à leur projet et à leur environnement, les sessions libres à leur groupe
- Arborescence dépliable dans la barre latérale
- Créer, renommer et déplacer un groupe, avec glisser-déposer pour ranger groupes et projets
  - Nouveau groupe : nom et emplacement (premier niveau ou un groupe existant, avec son chemin). Proposé d'avance : le groupe dont on a ouvert le menu, ou depuis la barre d'outils celui de l'élément sélectionné. Le groupe se range en fin de liste de son parent
  - Dépôt au milieu d'un groupe : rangé dedans, en fin de liste. Dépôt sur le haut ou le bas d'une ligne : juste avant ou juste après cet élément, avec une ligne d'insertion pendant le survol
  - Menus Monter et Descendre d'un groupe ou d'un projet, proposés seulement quand il peut changer de place
  - Dans un groupe, les sous-groupes s'affichent avant les projets. L'ordre choisi est enregistré
  - Le groupe "Non classées" reste toujours le dernier, après les projets de la racine, et ne se déplace pas
- Glisser-déposer d'une session sur un autre projet ou un autre environnement : la session change réellement de projet et d'environnement, elle est toujours rattachée aux éléments sous lesquels elle est rangée
  - Une session déposée sur un groupe en devient une session libre, une session libre déposée sur un projet ou un autre groupe y change de place de la même façon
  - Session active : HAICtor l'arrête, la déplace, puis la reprend dans le nouveau dossier de travail et le nouvel environnement
  - Déplacement de l'historique de la session (fichier .jsonl de Claude Code) vers le dossier de stockage du nouveau projet, pour qu'elle reste reprenable
  - Demande de confirmation avant le déplacement
- Recherche et filtres sur l'ensemble de l'arborescence
  - Le texte cherché l'est aussi dans le contenu des conversations (messages de l'utilisateur et textes de Claude, y compris d'avant un /clear ou un compactage), à partir de 3 caractères : une session trouvée ainsi est affichée avec, sous son nom, l'extrait du message trouvé le plus récent. Recherche par début de mot, tous les mots exigés, sans tenir compte de la casse ni des accents, dans l'index de la base des statistiques (`CDC/CDC_Statistiques.md`)
