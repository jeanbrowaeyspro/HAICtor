# Modifications de HAICtor

Une rubrique par version publiée, la plus récente en tête : `## [X.Y.n]` (version d'essai) ou `## [X.Y]` /
`## [X.Y.0]` (livraison). La publication (publier.cmd, script commun du skill publication-versions) vérifie la
rubrique et en reprend le texte comme notes de la Release.

## [3.0] - 2026-12-24

Reprend les versions d'essai 2.9.1 à 2.9.13.

- Sessions Codex (ChatGPT) : troisième agent de HAICtor, avec votre abonnement. Même fil, mêmes modes, autorisations, questions, images, skills, dictée, conversation vocale, annonce vocale et jauges 5 h et semaine.
- HAICtor s'utilise avec un seul compte, Claude, ChatGPT ou Mistral.
- Source commune des agents (Paramètres, Synchronisation) : consignes, règles, plugins et mémoire écrits une seule fois, lus par Claude Code, Codex et Mistral Vibe, synchronisés entre les postes.
- Superviseur vocal (désactivé par défaut, abonnement ChatGPT) : conversation à voix haute sur toutes les sessions. Première version, pas encore essayée avec un compte réel.
- Sessions Mistral : dictée, notifications, mise en veille, reprise après mise à jour, ligne "L'agent travaille", réglages modifiables pendant un tour, suggestion du prochain message en option.
- Pilotage depuis la ligne de commande ou un autre logiciel : afficher une session, lister, lire le dernier message, envoyer un message, ouvrir le tableau de bord. Catalogue des modèles publié.
- Statistiques : jetons par modèle pour les trois agents, tarifs relus en ligne, heure prévue d'atteinte de la limite 5 h. La ligne "Valeur API" est retirée.
- Modèles affichés avec leur numéro de version, pastille "Par défaut", nouvelles familles reprises d'elles-mêmes.
- Images : "Copier" au clic droit. Barre latérale : défilement pendant un glisser-déposer.
- Corrections sur la saisie, la dictée, les commandes "/" et la conservation des sessions.

## [2.9.13] - 2026-12-24

- Statistiques : les jetons des sessions ChatGPT sont comptés par modèle, historique compris.

## [2.9.12] - 2026-12-23

- Dans les statistiques, les graphiques 5 h et semaine affichent chacun les courbes de Claude et de ChatGPT. L'historique ChatGPT commence au premier relevé de cette version.
- HAICtor s'utilise avec un seul compte, Claude, ChatGPT ou Mistral. Une nouvelle session part chez un agent installé et connecté quand celui du modèle par défaut ne l'est pas, les prérequis ne réclament plus Claude Code si un autre agent est installé, et l'écran Connexions ne s'ouvre plus au démarrage pour Claude si un autre compte est connecté.
- Paramètres, onglet Connexions : bouton "Se déconnecter" pour le compte Claude, et espace entre les onglets et le premier compte.
- Modèle des nouvelles sessions (Paramètres et fiche d'un environnement) : les modèles Mistral et ChatGPT sont proposés aussi.
- Compte Mistral connecté dans les Paramètres : ses modèles apparaissent sans redémarrer HAICtor.
- Superviseur vocal (Paramètres, désactivé par défaut) : une conversation à voix haute sur toutes les sessions, avec votre abonnement ChatGPT uniquement. Il fait le point, transmet vos consignes, ouvre une session, suit une tâche et signale les blocages et les conflits de fichiers. Deux niveaux règlent ce qu'il peut faire et quand il parle de lui-même. Le mot clé l'ouvre, et garde son effet d'origine sans abonnement ou quand sa limite est atteinte. Première version, pas encore essayée avec un compte réel.

## [2.9.11] - 2026-12-23

- Source commune des agents (Paramètres, onglet Synchronisation) : consignes générales et règles écrites une seule fois dans `.haictor`, lues par Claude Code, Codex et Mistral Vibe. Un agent propose le découpage des consignes existantes, rien ne change avant validation, et la désactivation rétablit les fichiers d'origine.
- La source commune se synchronise entre les postes avec le reste des réglages. Nouvelle commande `HAICtor.exe --sync`.
- Plugins des agents (même rubrique) : vos plugins sont lus au même endroit par Claude Code, Codex et Mistral Vibe. La correction faite par un agent est publiée automatiquement dans le dépôt du plugin, une modification contenant une clé ou un jeton ne part jamais. Plugins actifs choisis par projet, avec une liste par défaut. Dépôts d'équipe et plugins de tiers compris.
- Mémoire des agents (même rubrique) : une seule mémoire pour tous les agents, synchronisée entre les postes. Celle de Claude Code est reprise après confirmation.
- Mémoire globale : `HAICtor.md` et les règles communes s'affichent avec `CLAUDE.md`.
- Sessions Mistral : la ligne "L'agent travaille" s'affiche sous le fil pendant un tour, avec l'étape en cours, le temps écoulé et les jetons du tour, comme sur une session Claude.
- Sessions Mistral : dictée vocale avec le même bouton micro, le même raccourci et les mêmes sons que sur une session Claude. Le micro et la transcription sont ceux de Vibe (Voxtral), la langue est détectée automatiquement.
- Sessions Codex (ChatGPT) : l'agent de code de ChatGPT s'utilise dans HAICtor avec votre abonnement, comme Claude Code et Mistral Vibe. Ses modèles sont dans la même liste, avec le même fil, les mêmes modes (Manuel, Modifications acceptées, Auto, Plan), les autorisations, les questions, les images, les skills et "Dupliquer ici". Les sessions Codex créées ailleurs apparaissent dans l'arborescence.
- Sessions Codex : la barre ne propose que la dernière version de chaque famille de modèles, celle de la session et le modèle par défaut restant visibles.
- Sessions Codex et Mistral : le retour du terminal vers le chat attend la fin des processus du terminal avant de reprendre la session, et un échec de reprise laisse la conversation affichée au lieu de la remplacer par le message d'erreur.
- Codex : installation et mise à jour dans les prérequis, connexion du compte ChatGPT dans les Paramètres, jauges 5 h et semaine en pourcentage consommé, mémoire vive des sessions.
- Sessions Codex : dictée avec le même bouton micro et le même raccourci, résumé de fin de tour et annonce vocale faits par le plus petit modèle Codex.
- Sessions Codex : conversation vocale. Un bouton à côté du micro, ou le mot clé, ouvre une conversation à voix haute : l'agent écoute, répond et fait le travail demandé dans la session. Le même bouton ou le mot clé l'arrête.

## [2.9.9] - 2026-12-22

- Images : clic droit puis "Copier" sur toute image affichée (réponses, pièces jointes, résultats d'outils, visionneuse, onglet Fichiers). L'image est copiée en taille réelle, même depuis une vignette.

## [2.9.8] - 2026-12-22

- Dictée : le message d'écoute est lu aussi sous la saisie, en fin de ligne sous le trait du bas comme le fait Claude Code 2.1.355, plus seulement au-dessus du trait du haut.

## [2.9.7] - 2026-12-22

- Sessions Mistral : notifications d'autorisation et de fin de tour, mise en veille des sessions inactives avec les mêmes réglages que les sessions Claude, reprise après une mise à jour (autorisation en attente redemandée, saisie non envoyée remise), réponse depuis le tableau de bord, "Marquer comme non lue". Remote Control et le déplacement vers un autre projet, propres à Claude, ne sont plus proposés.
- Sessions Mistral : la saisie d'une session arrêtée n'est plus perdue quand elle est relancée par le menu.
- Sessions Mistral : une session dont la création échoue ne laisse plus `vibe-acp` tourner, un message mal formé ou mal traité n'arrête plus la lecture des suivants, et une demande de l'agent reçoit toujours une réponse. Les tâches de fond arrêtées pendant une passe longue se terminent sans erreur.
- Mise à jour de Mistral Vibe depuis les prérequis : les sessions Mistral au repos sont arrêtées avant (le message suivant les reprend) et aucune n'est lancée pendant. Si une session Mistral travaille ou si Vibe tourne hors de HAICtor, la mise à jour est refusée avec la raison, sans rien couper.
- Prérequis : une installation de Mistral Vibe dont le lanceur `vibe.exe` a disparu (mise à jour interrompue) est affichée "Installation incomplète" au lieu de "Absent", cochée d'office et réparée par Installer.
- Statistiques : tarifs des modèles relus en ligne une fois par jour (liste publique de LiteLLM, Claude et Mistral), un nouveau modèle compte donc dans la part des jauges sans attendre une version de HAICtor. Hors ligne, les derniers tarifs lus ou ceux de HAICtor servent. Opus 5.6 et Sonnet 5.6 y comptent maintenant, sessions passées comprises, et la lecture du cache de Fable 5.1 et Mythos 5.2 est au bon tarif.
- Modèles Claude affichés avec leur numéro de version ("Opus 5.6", "Sonnet 5.6"), comme ceux de Mistral, dans la barre de session, les Paramètres et les réglages d'un environnement. Le nom suit de lui-même la version utilisée par Claude Code.
- Liste des modèles de la barre de session : pastille "Par défaut" sur le modèle des nouvelles sessions (Paramètres). "Opus (contexte 1M)" est retiré, comme dans Claude Code, et un réglage qui l'utilisait passe à Opus.
- Une nouvelle famille de modèles Claude (en plus de Fable, Opus, Sonnet et Haiku) apparaît d'elle-même dans les listes dès que Claude Code la connaît.
- Statistiques de la session : ligne "Valeur API" en euros retirée, avec le taux euro / dollar des Paramètres et sa lecture en ligne.
- Jauge 5 h : heure prévue d'atteinte de la limite affichée à côté de la remise à zéro ("Limite atteinte vers 16:40"), au rythme de la dernière demi-heure. Rien ne s'affiche si la limite ne serait pas atteinte avant la remise à zéro.

## [2.9.6] - 2026-12-21

- Commandes de pilotage et demandes de session : messages de refus traduits, session désignée par son titre cherchée parmi les sessions de l'arbre (archivées exclues), `SendPrompt` refusé sur une session archivée et sans toucher à la saisie affichée, dernier message lu sans figer l'interface. `OpenSession` sans `model` contrôle `effort` sur le modèle retenu pour la session. Catalogue des modèles réécrit s'il a disparu. Une réponse restée plus de 2 min dans le dossier d'échange (demandeur parti) est supprimée, et une commande de pilotage qui ne peut pas écrire sa demande l'imprime sur la console au lieu de s'arrêter en erreur.
- Saisie : Entrée appuyée pendant le développement d'une commande "/" ne l'envoie plus deux fois, une relance en échec remet la commande tapée et non son prompt, une commande "/" d'une session arrêtée passée à un modèle Mistral part comme son prompt. Le menu éclair envoie le prompt de la commande cliquée, même si une autre porte le même nom.
- Sessions Mistral : les réglages choisis pendant un tour partent à la pause avant le message suivant et avant la lecture du quota, jamais en même temps qu'un tour. Une demande d'autorisation de la session temporaire de suggestion est refusée au lieu de s'afficher dans la session. La suggestion du prochain message, un prompt de plus sur le forfait à chaque tour, devient un réglage désactivé par défaut (Paramètres, "Suggérer le prochain message des sessions Mistral").
- Statistiques : deux modèles d'un même graphique ont toujours des couleurs différentes (dans la limite des 10 de la palette), même après plus de 10 modèles rencontrés. Chaque modèle garde sa couleur tant qu'un modèle plus consommé de la période ne l'a pas.

## [2.9.5] - 2026-12-21

- Demandes de session d'autres logiciels : le catalogue des modèles est publié dans `haictor.catalogue.json` à côté du signe de vie, avec pour chaque modèle son fournisseur et ses niveaux d'effort, plus le modèle et l'effort par défaut des nouvelles sessions. Réécrit seulement quand le catalogue change, le signe de vie `haictor.vivant` reste inchangé.
- Sessions Mistral : une image rejouée à la reprise ou après un changement de modèle redevient une pièce jointe affichée dans sa bulle, au lieu du texte "[image]".
- Sessions Mistral : le modèle, le mode et la réflexion se changent quand on veut, même pendant que l'agent travaille. Choisis pendant un tour, ils sont gardés et envoyés à la pause suivante (fin du tour) au lieu d'être envoyés tout de suite, le modèle d'abord. Un retour à la valeur en vigueur pendant le tour annule le choix en attente.

## [2.9.4] - 2026-12-21

- Session arrêtée : la saisie est vidée avant la relance, le message parti ne revient plus dans la saisie.
- Barre latérale : défilement automatique pendant un glisser-déposer.
- Commandes du menu éclair : une saisie qui ne contient que la commande cliquée est vidée après son envoi.

## [2.9.3] - 2026-12-21

- Sessions Mistral : l'identifiant de session Vibe est enregistré dès l'ouverture, le fil de la conversation n'est plus perdu au redémarrage de HAICtor.

## [2.9.2] - 2026-12-21

- Statistiques : barres en jetons bruts par modèle utilisé, une ligne et une couleur stable par modèle (mémorisée en base, nom dérivé de l'identifiant, sans tarif). Liste figée des familles de modèles, colonnes Équivalent / Valeur API et montant du total supprimés.

## [2.9.1] - 2026-12-21

- Commandes "/" d'une session Mistral : une commande personnalisée connue, tapée dans la saisie ou choisie dans la complétion, part comme son prompt suivi de ses arguments sur une nouvelle ligne, comme par le menu éclair, session lancée ou arrêtée. Une commande inconnue part telle quelle.
- Commandes de pilotage de HAICtor depuis la ligne de commande ou un autre logiciel, par le canal des demandes de
  session et son réglage d'acceptation : nouvelles actions `ShowSession` (afficher une session par identifiant ou
  titre, fenêtre au premier plan), `ListSessions` (titre, identifiant, projet, état), `LastMessage` (dernier message
  de l'agent), `SendPrompt` (message envoyé dans une session, relancée si elle est arrêtée) et `ShowDashboard`
  (tableau de bord). Options de `HAICtor.exe` qui déposent la demande et impriment la réponse sur la console :
  `--version`, `--sessions`, `--afficher`, `--dernier-message`, `--prompt`, `--tableau-de-bord`.

## [2.9] - 2026-12-21

- Reprend les versions d'essai 2.8.1 et 2.8.2 : flèche droite pour accepter une suggestion, suggestion de réponse des
  sessions Mistral, jauge "Forfait Vibe" gardée quand une lecture échoue, publication au mode commun, recherche de mise
  à jour en une seule requête, `model` et `effort` dans `OpenSession` et action `ArchiveSession`.
- Sessions demandées par d'autres logiciels : `model` accepte aussi les modèles Mistral du catalogue (fournisseur de la
  session suivant son modèle, effort contrôlé sur les niveaux de ce modèle), et l'archivage par le canal reconstruit
  l'arbre.

## [2.8.2] - 2026-12-21

- Publication passée au mode commun (skill publication-versions) : `publier.cmd` et `publication.json` à la racine,
  construction sur le poste par `build\Construire.ps1` pour les essais comme pour les livraisons, relais en .NET
  normal, plus de workflow GitHub sur étiquette. Ancien `publier-essai.ps1` retiré.
- Recherche de mise à jour : une seule Release lue à chaque recherche, sans cache, comparée indice par indice à
  la version qui tourne. Dernière version normale, ou dernière publication préversions comprises quand la case
  "Inclure les versions d'essai" est cochée.
- Sessions demandées par d'autres logiciels : `OpenSession` accepte `model` et `effort` facultatifs (choix de la
  session seule, sans toucher au dernier choix de l'environnement, refus explicite d'une valeur inconnue), nouvelle
  action `ArchiveSession` (`sessionId` ou `sessionIds`, réponse `archived`).

## [2.8.1] - 2026-12-21

- Flèche droite pour accepter une suggestion dans la zone de saisie.
- Sessions Mistral : une suggestion de réponse est calculée par HAICtor dans une session temporaire avec le plus
  petit modèle du catalogue, sans toucher à la session en cours, écrite en atténué dans la saisie et prise par Tab
  ou la flèche droite.
- Jauge "Forfait Vibe" : une lecture du quota sans résultat garde la dernière valeur au lieu de masquer la jauge. Seule la déconnexion du compte Mistral la masque.

## [2.8.0] - 2026-12-17

- Reprend la version d'essai 2.7.1 : menu Fichier > Redémarrer, et retrait au démarrage des sessions Mistral archivées dont le fil a été supprimé.

## [2.7.1] - 2026-12-17

- Menu Fichier > Redémarrer : HAICtor se ferme et se relance, en gardant les questions en attente et le texte non envoyé comme pour une mise à jour (confirmation si des sessions travaillent).
- Au démarrage, une session Mistral archivée dont le fil a été supprimé est retirée de l'arborescence, comme une session Claude sans transcription.

## [2.7.0] - 2026-12-16

- Reprend les versions d'essai 2.6.1 et 2.6.2 : le compactage au repos de Claude Code ne fait plus passer la session en cours, le bouton carré sous la saisie arrête la session.

## [2.6.2] - 2026-12-16

- Le bouton carré sous la saisie arrête la session, comme "Arrêter" dans le menu de l'arborescence (il envoyait seulement Échap, sans effet quand un menu ou une question avait la main dans le terminal). Seule la pause interrompt l'agent sans arrêter la session. La touche Échap de la saisie envoie toujours Échap.

## [2.6.1] - 2026-12-16

- Une session au repos que Claude Code compacte de lui-même (compactage avant expiration du cache) ne s'affiche plus comme "L'agent travaille" ni avec la pastille verte clignotante.

## [2.6.0] - 2026-12-15

- Reprend les versions d'essai 2.5.1 à 2.5.3 : mise en veille des sessions inactives au-dessus de 2 Go de mémoire, sessions Mistral dans le relevé de mémoire et les statistiques, jauge du forfait Vibe dès le démarrage, détail de la mémoire avec Vibe hors HAICtor, modèles de Mistral Vibe détaillés dans les Statistiques.

## [2.5.3] - 2026-12-15

- Statistiques : modèles de Mistral Vibe détaillés (Mistral Large, Mistral Medium, GLM, DeepSeek) au lieu de "Autres
  modèles", avec leurs tarifs de l'API Mistral (coût et jetons équivalents, historique compris).

## [2.5.2] - 2026-12-15

- Détail de la mémoire : famille "Vibe hors HAICtor" (Vibe lancé ailleurs), sous-processus comptés avec Claude et Vibe hors HAICtor, zoom renommé "Zoom sur HAICtor, Claude et Vibe".
- Un clic sur la jauge du forfait Vibe ouvre les Statistiques, comme les jauges de Claude.

## [2.5.1] - 2026-12-15

- Mise en veille des sessions inactives seulement quand HAICtor et ses sessions (Claude Code, Mistral) utilisent plus de
  2 Go de mémoire (réglable), les plus anciennes d'abord, jusqu'à repasser sous le seuil : les sessions restent
  joignables en Remote Control.
- Sessions Mistral dans le relevé de mémoire vive (barre d'état et détail) et dans les statistiques de jetons.
- Jauge du forfait Mistral Vibe affichée dès le démarrage si le compte Mistral est connecté, sans attendre une session.

## [2.5.0] - 2026-12-13

- Correction : au début d'une session, le modèle de l'autre fournisseur (Claude / Mistral) devait être choisi plusieurs fois, un seul choix suffit.
- Session sans échange : le nouvel agent est lancé dès le choix du modèle, sans résumé.
- Retour à un modèle de l'agent en cours avant la bascule : la bascule est abandonnée.
- Correction pour Claude Code 2.1.345 et suivants : les menus du terminal (confiance du dossier, /model, /resume, /mcp,
  question) n'étaient plus reconnus.
- Correction pour Claude Code 2.1.346 : le retour en arrière depuis le chat restait bloqué sur l'écran de confirmation.

## [2.4.1] - 2026-12-13

- Correction : au début d'une session, le modèle de l'autre fournisseur (Claude / Mistral) devait être choisi plusieurs fois, un seul choix suffit.
- Session sans échange : le nouvel agent est lancé dès le choix du modèle, sans résumé.
- Retour à un modèle de l'agent en cours avant la bascule : la bascule est abandonnée.
- Correction pour Claude Code 2.1.345 et suivants : les menus du terminal (confiance du dossier, /model, /resume, /mcp,
  question) n'étaient plus reconnus, leur ligne d'aide étant passée en minuscules.
- Correction pour Claude Code 2.1.346 : le retour en arrière depuis le chat restait bloqué sur l'écran de confirmation,
  dont le texte a changé.

## [2.4.0] - 2026-12-10

- Écran de démarrage inconnu (confiance du dossier non lue) compté comme question après 10 s.
- Écran du premier lancement en attente au lieu d'en cours.
- Texte de l'écran écrit dans le journal.

## [2.3.4] - 2026-12-10

- Textes des sessions : "l'agent" au lieu de "Claude" (autorisation, réflexion, envoi, interruption, dictée).
- Actions rapides sur une session Mistral : le prompt de la commande est envoyé au lieu du "/nom".
- Annonce vocale : une session affichée dans la fenêtre active n'est plus annoncée.
- Correction : le compactage ou le changement de fournisseur échouait sur un .jsonl dont un compteur de jetons est nul.
- Correction : sur une session Mistral, un réglage refusé par Vibe bloquait tous les réglages et commandes suivants.
- Correction : une installation de prérequis arrêtée au délai pouvait interrompre la suite sans bilan.
- Correction : erreur possible du terminal quand son historique se vide pendant qu'on est remonté dedans.
- Correction : formulaire "Nouvelle commande" sans emplacement de plugin s'il est ouvert pendant la lecture du compte
  GitHub.
- Correction : relevé de mémoire arrêté pour une session Mistral à l'arrêt de la dernière session Claude, et jamais
  arrêté après la dernière session Mistral. Fenêtre Détail de Claude Code gardée en mémoire après sa fermeture.
- Revue du code : code mort retiré et doublons mis en commun (300 lignes de moins), sans changement de fonction.

## [2.3.3] - 2026-12-10

- Textes des sessions neutres vis-à-vis du fournisseur ("l'agent" au lieu de "Claude Code") : démarrage, attente,
  notifications, question dans le terminal, terminal brut, échec du lancement.

## [2.3.2] - 2026-12-10

- Une seule liste de modèles, Claude puis Mistral (liste Mistral lue au démarrage) : le fournisseur d'une nouvelle
  session suit son modèle, l'entrée "Nouvelle session Mistral" disparaît.
- Changement de modèle vers l'autre fournisseur sur une session commencée : la conversation est résumée en
  arrière-plan par le plus petit modèle du fournisseur en cours (pastille verte), puis le message suivant part au
  nouvel agent avec le résumé. Le fil d'avant reste affiché au-dessus.
- Fil des sessions Mistral gardé par HAICtor : une session arrêtée s'affiche sans relancer Vibe.
- Session Mistral : terminal (interface texte de Vibe sur la même session), nom repris du titre donné par Vibe,
  niveaux de réflexion selon le modèle.
- Mistral dans Options : Prérequis (uv, Mistral Vibe) et Connexion (compte Mistral).
- Quota du forfait Vibe avec les jauges du compte, "Message à l'agent" dans la saisie, barre du bas resserrée à
  gauche.
- Correction : une session Claude créée après une session Mistral démarrait avec le modèle Mistral.

## [2.3.1] - 2026-12-10

- Sessions Mistral Vibe (si Vibe est installé) : menu "Nouvelle session Mistral", connexion à Mistral par le
  navigateur, fil du chat (réponse, réflexion, étapes), cartes d'autorisation, arrêt du tour, images et fichiers
  joints, commandes et skills de Vibe proposés dans la saisie, modes, modèle et réflexion dans la barre de session,
  jauge du forfait Vibe, reprise d'une session arrêtée.

## [2.3.0] - 2026-12-09

Livraison qui reprend les versions d'essai 2.2.1 à 2.2.7.

- Annonce vocale des sessions qui attendent (voix locale Piper), tableau de bord avec badge de risque, réponse
  suggérée et bouton "Fais le point" (Ctrl+Maj+0).
- Dictée par mot clé ("hector" par défaut, reconnaissance locale Vosk) : arrêt après 5 s de silence ou sur "Stop",
  envoi par "Hector, envoie" à tout moment, sons de dictée plus forts avec volume réglable, relance de Claude Code
  dans une session arrêtée. Icône micro dans la barre de menus.
- Mise à jour : fenêtre dédiée du clic sur Installer jusqu'au redémarrage, attente de la fin de la saisie, texte non
  envoyé remis au redémarrage.
- Rappels : rien ne sonne au démarrage, les rappels manqués repartent de leur prochaine échéance.
- Contrôle "Claude Code et HAICtor" : un menu du terminal sans pointeur n'est signalé qu'après 2 s à l'écran.
- Renommage HAIC en HAICtor : dossiers de données, journaux, signe de vie et documents synchronisés, avec reprise
  automatique des anciens au premier démarrage.

## [2.2.7] - 2026-12-08

- Mot clé dans une session arrêtée : Claude Code est relancé (sans message), puis la dictée démarre dès qu'il est
  prêt. Sans session prête au bout d'une minute, le son d'échec retentit.
- Bouton Reprendre sans message de reprise : la saisie n'est plus vidée si la session ne peut pas démarrer.
- Plus aucune trace de l'ancien nom HAIC : données dans `%APPDATA%\HAICtor` et `%LOCALAPPDATA%\HAICtor`, journaux
  `haictor-AAAAMMJJ.log`, signe de vie des demandes de session `haictor.vivant`, documents synchronisés sous
  `haictor/`. Les anciens dossiers HAIC, leurs journaux, l'historique des sessions libres des groupes et les
  documents `haic/` du dépôt de synchronisation sont repris automatiquement au premier démarrage.

## [2.2.6] - 2026-12-07

- Contrôle "Claude Code et HAICtor" : un menu du terminal sans pointeur n'est plus signalé pour une image passagère
  de l'écran, seulement s'il reste affiché 2 s. Le journal donne alors sa ligne d'aide.
- Mot clé : la dictée s'arrête après 5 s de silence (au lieu de 1,5 s), de quoi respirer dans une phrase.
- Envoi à la voix : dire le mot clé suivi de "Envoie" ("Hector, envoie"), à tout moment. Pendant une dictée, elle
  s'arrête, les mots de la commande sont retirés de la saisie, puis le texte part. "Envoie" seul ne fait plus rien.
- Sons de début et de fin de dictée plus forts et plus longs, avec un curseur "Volume des sons" dans les Paramètres
  (le son de début est rejoué à chaque réglage).

## [2.2.5] - 2026-12-07

- Mise à jour : une fenêtre "Mise à jour de HAICtor" reste affichée du clic sur Installer jusqu'au redémarrage
  (fermeture de HAICtor, installation, redémarrage). En cas d'échec, elle donne le message et propose de relancer
  HAICtor.

## [2.2.4] - 2026-12-07

- Mise à jour : elle attend aussi la fin de la saisie (texte non envoyé modifié depuis moins d'une minute, dictée en
  cours). Le texte non envoyé, saisie du chat ou réponse libre d'une question, est remis au redémarrage, sans être
  envoyé.
- Annonce vocale : les sessions qui attendent sont annoncées à voix haute (voix locale Piper), avec la phrase du
  résumé. Réglages dans Paramètres, rubrique "Annonce vocale" : attentes seules ou aussi fins de tour, voix, volume,
  bouton "Écouter". Les fichiers vocaux sont téléchargés à l'activation, avec la progression et "Réessayer".
- Tableau de bord : niveau de risque d'une autorisation en badge sur la carte "À toi", réponse suggérée soulignée ou
  pré-remplie, bouton "Fais le point" (Ctrl+Maj+0) qui lit un point de situation de toutes les sessions.
- Dictée : réveil par mot clé ("hector" par défaut, reconnaissance locale Vosk), arrêt sur un silence ou sur "Stop",
  envoi en disant "Envoie" juste après. Icône micro dans la barre de menus : verte à l'écoute, un clic coupe ou
  rallume l'écoute. Sons de début et de fin de dictée en option.

## [2.2.3] - 2026-12-07

- Aucun changement par rapport à la 2.2.2.

## [2.2.2] - 2026-12-07

- Mise à jour : une fenêtre de progression reste visible pendant l'installation.

## [2.2.1] - 2026-12-07

- Rappels : au démarrage de HAICtor, rien ne sonne. Les rappels manqués ou non acquittés repartent de leur prochaine
  échéance.

## [2.2.0] - 2026-12-03

- Carte de question : Entrée dans la réponse libre passe à la prochaine question sans réponse, ou envoie la carte
  quand toutes ont leur réponse. Maj+Entrée et Alt+Entrée y passent à la ligne.
- Chat : Alt+Entrée passe à la ligne dans la saisie, comme Maj+Entrée. Raccourcis d'envoi rappelés en infobulle de
  la saisie.
- Chat : sélection sur plusieurs bulles surlignée de façon continue pendant le glisser, qui ne s'interrompt plus en
  quittant la bulle de départ. Une ligne qui mêle du code en ligne et du texte est surlignée en entier.

## [2.1.2] - 2026-12-03

- Chat : une ligne qui mêle du code en ligne et du texte est surlignée en entier dans une sélection sur plusieurs
  bulles.

## [2.1.1] - 2026-12-03

- Chat : sélection sur plusieurs bulles surlignée de façon continue pendant le glisser, qui ne s'interrompt plus en
  quittant la bulle de départ.

## [2.1.0] - 2026-12-02

- Chat : sélection du texte d'une bulle à l'autre (glisser, Maj+clic, Ctrl+C ou "Copier").
- Compactage : la session reprend sous le même identifiant, le groupe d'onglets Claude in Chrome reste lié. Plus
  d'archive "(avant compactage)".

## [2.0.2] - 2026-12-02

- Chat : sélection du texte d'une bulle à l'autre (glisser, Maj+clic, Ctrl+C ou "Copier").
- Compactage : la session reprend sous le même identifiant, le groupe d'onglets Claude in Chrome reste lié. Plus
  d'archive "(avant compactage)".

## [2.0.1] - 2026-12-02

- Aucun changement de l'application. Première version d'essai publiée depuis le poste.

## [2.0.0] - 2026-12-02

- HAIC devient HAICtor, publié en dépôt public sous licence MIT. Mise à jour sans jeton depuis les Releases publiques.
- L'installeur remplace l'ancien HAIC : désinstallation silencieuse, réglages, organisation, sessions et données
  repris tels quels (dossiers %APPDATA%\HAIC et %LOCALAPPDATA%\HAIC conservés), démarrage avec Windows et icône du
  bureau reportés.
- À propos : "Home Artificial Intelligence Cockpit (très rigoureusement organisé)".

## Versions 0.0.6 à 1.7.0 (HAIC, 13/11/2026 au 01/12/2026)

- Client Claude Code en C# / WPF : sessions dans un terminal intégré et un chat, barre latérale en groupes, projets et
  sessions, tableau de bord, jauges d'usage 5 h et semaine, statistiques de tokens par modèle.
- Chat : rendu Markdown, Mermaid, blocs de code colorés, images collées, file de messages, recherche (Ctrl+F),
  plan à valider modifiable, réponses aux autorisations et aux questions, résultats MCP en tableau ou en arbre.
- Onglet Fichiers (aperçu Markdown, CSV, images, PDF, HTML), éditeur des permissions de Claude Code, commandes
  personnalisées, extensions (plugins), compactage en arrière-plan, dictée vocale, rappels programmés.
- Demandes de session venues d'autres logiciels, menu contextuel "Ouvrir une session HAICtor ici" de l'Explorateur,
  synchronisation des réglages entre postes par un dépôt GitHub privé, dossiers ramenés au profil de chaque poste.
- Installeur par utilisateur avec .NET 10 téléchargé si besoin, mise à jour intégrée, versions d'essai facultatives.
