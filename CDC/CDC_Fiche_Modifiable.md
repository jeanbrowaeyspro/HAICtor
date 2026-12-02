# Cahier des charges : fiche d'un élément modifiable

## Objet

La fiche affichée dans la zone centrale quand un groupe, un projet ou un environnement est sélectionné ne fait que montrer ses informations. On doit pouvoir modifier depuis la fiche tout ce qui peut l'être : nom, place dans l'arborescence, dossier du projet, réglages de lancement, et ouvrir les éléments cités (fichiers d'instructions, dernière session).

## Principes retenus

- Tout ce qui peut se modifier se modifie depuis la fiche, même quand l'arborescence le permet déjà (renommer, déplacer)
- Les actions de la fiche appellent les mêmes fonctions que les menus et le glisser-déposer de l'arborescence, sans les réécrire
- Changer le dossier d'un projet : ses sessions suivent, comme pour un glisser-déposer de session sur un autre projet (historique déplacé, reprise possible dans le nouveau dossier)
- Session en cours au moment du changement : déplacée seulement quand Claude fait une pause, l'utilisateur en est prévenu
- Le dossier du projet n'est jamais déplacé ni copié sur le disque : HAICtor change seulement le dossier auquel le projet est rattaché
- Branche Git, type d'environnement et nombre de sessions restent en lecture seule

## Existant

- Fiche : `ItemDetails` (HAICtor.Core/ViewModels/ItemDetails.cs) prépare titre, chemin, dossier, rubriques et actions. `ItemDetailsPanel` (HAICtor/Panels) les affiche
- Fiche d'un projet : rubrique "Projet" (dossier, fichiers d'instructions, branche Git, sessions, dernière session), puis une rubrique par environnement (type, mode de permission, modèle, effort, variables, sessions)
- Actions déjà présentes : "Ouvrir le dossier", "Nouvelle session", "Modifier l'environnement", "Nouvel environnement" (mêmes actions que le menu de l'arborescence)
- Renommer : menu de l'arborescence (`SidebarViewModel.Rename`). Pas pour un environnement d'un projet à plusieurs environnements, renommé par "Modifier"
- Déplacer : glisser-déposer et Monter / Descendre (`SidebarViewModel.CanDrop` / `Drop`)
- Dossier du projet : choisi à la création (`NewProject`), jamais modifiable ensuite
- Réglages de lancement d'un environnement (`EnvironmentProfile.LaunchOptions`) : seulement le dernier choix fait pendant une session
- Déplacement d'une session : `SessionManager.Move` arrête la session, déplace son historique (`TranscriptMover`) vers le dossier de stockage de Claude Code du nouveau dossier de travail, puis la reprend
- États d'une session : travaille, attend une réponse, réponse finie, inactive, arrêtée (`SessionState`)

## Nom

- Crayon toujours visible à droite du titre de la fiche, et F2 sur la fiche : même saisie que "Renommer" de l'arborescence
- Groupe, projet, environnement. Le groupe "Non classées" n'a pas de crayon
- Environnement : même règle de nom que "Modifier l'environnement"

## Place dans l'arborescence

- Bouton "Déplacer vers..." sous le chemin de la fiche, pour un groupe, un projet ou un environnement
- Groupe ou projet : fenêtre avec la liste des emplacements possibles (premier niveau et chaque groupe avec son chemin), comme "Nouveau dossier". Emplacement actuel présélectionné
- Exclus : le groupe lui-même et ses sous-groupes, "Non classées" pour un groupe. Mêmes règles que le glisser-déposer
- L'élément se range en fin de liste du groupe choisi. La fiche et l'arborescence se mettent à jour, l'élément reste sélectionné
- Environnement : "Déplacer vers..." propose les autres projets (avec leur chemin), pas les groupes. Il se range en fin de liste des environnements du projet choisi, avec ses variables, ses réglages de lancement et toutes ses sessions (archivées comprises)
  - Pas proposé pour l'unique environnement d'un projet : un projet garde toujours au moins un environnement
  - Premier environnement déplacé : le suivant devient le premier, celui du bouton "+" du projet
  - Projets sur des dossiers différents : les sessions changent de dossier de travail, avec les mêmes règles que le changement de dossier d'un projet (historiques déplacés, sessions en cours à la pause, confirmation qui cite les sessions en cours). Seuls les historiques de ses sessions suivent, pas la mémoire automatique ni les autres fichiers du dossier de stockage, qui restent au projet d'origine
  - Même dossier : rien à déplacer sur le disque, seul le rattachement change

## Dossier du projet

- Bouton "Changer le dossier..." à côté de "Ouvrir le dossier", et même action dans le menu du projet
- Sélecteur de dossier ouvert sur le dossier actuel (ou son parent existant le plus proche s'il est introuvable)
- Même dossier que l'actuel : rien ne se passe
- Nouveau dossier déjà rattaché à un autre projet : question "Le dossier <chemin> est déjà celui du projet <nom>. Rattacher aussi <projet> à ce dossier ?", Non par défaut. Oui : les deux projets restent dans la liste, sur le même dossier, et leurs historiques sont réunis dans le même dossier de stockage
- Confirmation avant tout changement, qui donne l'ancien et le nouveau dossier, le nombre de sessions déplacées et, s'il y en a, les sessions en cours et la phrase "Les sessions en cours seront déplacées dès que Claude fera une pause : elles s'arrêteront puis reprendront dans le nouveau dossier."
- Après confirmation :
  - le projet est rattaché au nouveau dossier tout de suite : les nouvelles sessions s'y lancent
  - tout le contenu du dossier de stockage de Claude Code de l'ancien dossier suit : historiques des sessions de HAICtor, des sessions lancées ailleurs (terminal, application) et mémoire automatique. Fichier de même nom déjà présent à l'arrivée : jamais écrasé, laissé dans l'ancien dossier avec un message
  - les sessions arrêtées et archivées : historique déplacé tout de suite, sans les lancer
  - les sessions de HAICtor inscrites dans l'application Claude : leur dossier de travail est mis à jour dans le fichier de l'application, pour qu'elle les reprenne dans le nouveau dossier
  - les sessions en cours : voir ci-dessous
- Sessions libres d'un groupe : non concernées (leur dossier est géré par HAICtor)

### Session en cours

- Pause : réponse finie, session inactive, ou question / demande d'autorisation en attente. Jamais pendant que Claude travaille
- Session déjà en pause au moment de la confirmation : déplacée aussitôt
- Session arrêtée sur une question ou une demande d'autorisation : à la reprise, HAICtor envoie de lui-même un message qui dit à Claude que la session a été déplacée vers <nouveau dossier> et lui demande de reposer sa question ou de relancer l'action interrompue. La question revient à l'écran comme une nouvelle question (Claude la repose, ce n'est pas l'ancienne restaurée)
- Sinon, bandeau dans la session : "Cette session sera déplacée vers <nouveau dossier> à la prochaine pause de Claude", avec un bouton "Déplacer maintenant" (arrêt immédiat, travail en cours interrompu, après confirmation)
- À la pause : arrêt, déplacement de l'historique, reprise dans le nouveau dossier avec les mêmes réglages de lancement, sans message à Claude. Le message en file est envoyé après la reprise
- Pastille de la session dans l'arborescence : petit signe "déplacement en attente" jusqu'au déplacement
- HAICtor fermé avant la pause : le déplacement en attente est enregistré et fait au prochain démarrage, avant toute reprise
- Échec du déplacement d'un historique : message avec la session et la raison, la session reste reprenable dans l'ancien dossier, les autres sessions continuent

## Réglages de lancement

- Dans la rubrique de chaque environnement : listes déroulantes Mode de permission, Modèle et Effort, à la place des valeurs en texte
- Choix enregistré tout de suite dans l'environnement (`LaunchOptions`). Il vaut pour les prochaines sessions de cet environnement, pas pour les sessions en cours
- Option "Réglage général" en tête de chaque liste, avec sa valeur entre parenthèses, pour revenir au réglage des nouvelles sessions des Paramètres
  - Choisie dans une des trois listes, elle remet les trois réglages de l'environnement au réglage général (un environnement a ses propres réglages ou aucun)
  - Un choix concret part des réglages actuels de l'environnement, ou du réglage général s'il n'en a pas
- Variables : bouton "Modifier l'environnement" inchangé

## Fichiers d'instructions et dernière session

- Chaque fichier d'instructions de la rubrique Projet est un lien qui l'ouvre dans l'éditeur (comme le panneau Mémoire)
- Aucun fichier : lien "Créer CLAUDE.md" qui crée le fichier vide dans le dossier du projet et l'ouvre
- Dernière session : lien qui la sélectionne dans l'arborescence (son chat ou son historique s'affiche)

## Sécurités conservées et risques

- Une session ne tourne jamais à deux endroits : le contrôle fait avant toute reprise s'applique aussi à la reprise après déplacement
- Fichiers de l'application Claude : mêmes règles que pour les sessions partagées, avec un champ de plus modifié par HAICtor (dossier de travail), seulement pour les sessions qu'il a inscrites
- Risque : session ouverte hors de HAICtor (application, terminal) pendant le déplacement. Son historique (écrit dans la dernière minute, ou processus de Claude Code qui l'a ouverte) est laissé dans l'ancien dossier avec un message
- Risque : Claude ne repose pas la question après la reprise. L'utilisateur voit le message envoyé par HAICtor dans le fil et peut relancer lui-même

## Modifications prévues

- `ItemDetails` : actions Renommer, Déplacer vers, Changer le dossier, liens des fichiers et de la dernière session, réglages de lancement modifiables
- `ItemDetailsPanel` : crayon du titre, bouton "Changer le dossier...", liens, listes déroulantes
- `SidebarViewModel` : action "Changer le dossier" (menu et fiche), "Déplacer vers..." réutilisant `Drop` pour un groupe ou un projet, et déplacement d'un environnement
- `WorkspaceStore` : changement du dossier d'un projet, déplacement d'un environnement vers un autre projet, enregistrement des déplacements en attente, réglages de lancement d'un environnement
- `SessionManager` : déplacement différé à la pause, bandeau, "Déplacer maintenant", reprise des déplacements en attente au démarrage. Réutilise `Move` et `TranscriptMover`
- `IDialogs` / `WpfDialogs` : fenêtre "Déplacer vers..."
- `FrenchCatalog` : nouveaux textes
- Tests HAICtor.Tests : changement de dossier (sessions arrêtées, archivées, en cours, échec, fusion), déplacement différé, déplacement d'un environnement, réglages de lancement
- Cahier des charges principal : renvoi vers ce document dans "Hiérarchie de travail"

## Décisions et questions ouvertes

### Décisions prises

- Toutes les modifications proposées sont retenues, demande de Jean du 2026-11-17
- Les sessions suivent le changement de dossier, une session en cours seulement à la pause de Claude, avec avertissement : demande de Jean
- Branche Git en lecture seule : changer de branche sous des sessions en cours est risqué
- Tout le dossier de stockage de Claude Code suit (mémoire automatique, sessions lancées hors de HAICtor) : le projet garde toute son histoire
- Nouveau dossier déjà rattaché à un autre projet : accepté après confirmation de la fusion, pour éviter une fusion par erreur
- Question ou autorisation en attente : compte comme une pause, la session est déplacée tout de suite et Claude est invité à reposer la question à la reprise
- Sessions inscrites dans l'application Claude : dossier de travail mis à jour, pour que l'application les reprenne au bon endroit

- Session déplacée pendant une pause sans question en attente : aucun message envoyé à Claude à la reprise, il était à l'arrêt et rien n'est interrompu

- Un environnement peut être déplacé vers un autre projet avec ses sessions : demande de Jean
- "Réglage général" vaut pour les trois réglages ensemble : les réglages d'un environnement sont enregistrés en un seul bloc, comme le dernier choix fait pendant une session
- "Déplacer vers..." n'est proposé que s'il existe un autre emplacement possible

Questions ouvertes : aucune
