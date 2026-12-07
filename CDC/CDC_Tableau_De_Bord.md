# Cahier des charges : tableau de bord des sessions

## Objet

Avec plusieurs sessions qui travaillent en parallèle, on perd vite le fil : quelle session attend, depuis quand, sur quoi, et où en est chacune. Le tableau de bord rassemble sur un seul écran toutes les sessions vivantes, sous forme de cartes, et permet de répondre aux questions et autorisations sans ouvrir chaque session.

## Principes retenus

- Une vue de la zone centrale, comme une session, pas une fenêtre à part
- Cartes rangées en trois bandes, la plus urgente en haut : "À toi", "En cours", "Terminées, non lues"
- Réponse directe depuis une carte "À toi" (autorisation, choix, réponse courte), sans changer d'écran
- Une ligne "Fait / Reste" par session, résumée en fin de tour
- Rien de nouveau dans Claude Code : état, questions, activité, mémoire et contexte viennent de ce que HAICtor lit déjà
- Sessions affichées : toutes celles lancées dans HAICtor (de projet et libres), pas celles qui tournent seulement dans l'application Claude
- Résumé : modèle au choix dans Paramètres, "Aucun" par défaut (Haiku proposé en tête), voir CDC_Annonce_Vocale
- Relance d'une attente longue par une nouvelle notification
- Pas de filtre

## Existant

- États d'une session : `SessionState` (HAICtor.Core/Model/Session.cs) : `Running`, `WaitingForInput`, `Finished` (réponse finie, pas encore vue), `Idle`, `Ended`. Calculés par `SessionActivity.StateAt` à partir des hooks, du `.jsonl` et de l'écran du terminal
- Questions et choix : `QuestionMenu` (lecture du menu du terminal) et hook de question, affichés en carte dans le chat
- Autorisations : `PermissionRequests` (HAICtor.Core/Activity), fichiers de demande du relais, réponse par `Answer`
- Activité en cours : `WorkingLine` (mot ou tâche, temps écoulé, jetons, tâche suivante), reprise de la ligne d'activité du terminal
- Mémoire par session et jauge de contexte : `ActiveSession`, `SessionBarViewModel`, `StatusLineData`
- Claude Code invisible pour un travail de fond : `BackgroundClaude` (compactage, question rapide `/btw` par `SideQuestions`)
- Pastilles de la barre latérale, pastille orange de la barre des tâches, notification Windows : inchangées

## Accès

- Ligne "Tableau de bord" tout en haut de la barre latérale, au-dessus des groupes, avec la pastille la plus urgente de toutes les sessions
- Raccourci clavier : Ctrl+0
- Sélectionnée, elle affiche le tableau de bord dans la zone centrale à la place d'une session ou d'une fiche

## Bande "À toi"

- Sessions à l'état `WaitingForInput`, triées de la plus ancienne attente à la plus récente
- Grandes cartes, bordure orange, pastille orange clignotante comme dans la barre latérale
- Contenu d'une carte :
  - nom de la session et chemin court (groupe / projet), temps d'attente ("attend 12 min")
  - ligne "Fait" du dernier résumé
  - la question ou la demande d'autorisation en clair (outil et cible pour une autorisation)
  - les mêmes boutons que la carte du chat : autorisation (Oui, Toujours, Non), choix (options, plusieurs si la question le permet), champ de réponse libre court
  - bouton "Ouvrir" : bascule sur la session
- La réponse donnée depuis la carte est la même que depuis le chat : même chemin (`PermissionRequests.Answer`, saisie dans le terminal pour un menu), la carte du chat se ferme aussi
- Après la réponse, la carte passe dans "En cours"

## Bande "En cours"

- Sessions à l'état `Running`, dans l'ordre de la barre latérale (les cartes ne bougent pas d'une mise à jour à l'autre)
- Petites cartes, pastille bleue animée
- Contenu : nom, chemin court, durée du tour, action en cours (`WorkingLine`, "Claude travaille…" sans ligne lisible), mémoire du processus, jauge de contexte en pourcentage

## Bande "Terminées, non lues"

- Sessions à l'état `Finished`
- Petites cartes, pastille grise, depuis quand ("il y a 20 min")
- Contenu : nom, chemin court, ligne "Reste" du dernier résumé
- Ouvrir la session la fait passer en `Idle`, elle quitte le tableau de bord (comportement actuel de l'état)

## Résumé "Fait / Reste"

- À chaque fin de tour d'une session, un Claude Code invisible (`BackgroundClaude`, modèle choisi dans Paramètres, copie jetable de la session comme `/btw`, sans outils) produit deux lignes courtes : "Fait" (ce que le tour a fait) et "Reste" (ce qui reste à faire ou ce qui attend l'utilisateur)
- Le résumé est gardé avec la session (sessions.json) et réaffiché au redémarrage de HAICtor
- Pendant le calcul, la carte garde le résumé précédent
- En cas d'échec ou de délai dépassé : pas de ligne, aucun message
- Réglage dans Paramètres : liste "Modèle du résumé de fin de tour", avec "Aucun (pas de résumé)" puis les modèles de la liste des sessions (`SessionOptions.Models`, sans "Modèle par défaut"). "Aucun" par défaut
- "Aucun" : aucun appel, les cartes n'ont pas de ligne "Fait" ni "Reste"

## Relance d'une attente longue

- Une session qui reste à l'état `WaitingForInput` plus longtemps que le délai de relance renvoie une notification Windows, avec le même texte que la première et le temps d'attente
- Sur la carte "À toi", le temps d'attente passe en gras rouge au-delà du délai
- Réglage dans Paramètres : "Relancer une attente après (min)", 10 par défaut, 0 pour ne jamais relancer
- Une seule relance par attente. Une nouvelle attente de la même session repart de zéro

## Comportement général

- Mise à jour en direct, au même rythme que les pastilles de la barre latérale
- Sessions lancées dans HAICtor seulement, de projet et libres. Une session de l'application Claude y entre dès qu'elle est reprise dans HAICtor
- Pas de filtre : toutes les sessions sur un seul écran
- Bandes vides masquées, tableau vide : une phrase "Aucune session en cours"
- Clic sur une carte hors boutons : ouvre la session
- Sessions `Idle` et `Ended` absentes du tableau de bord
- Mise en page en grille qui s'adapte à la largeur de la zone centrale
- Bilingue, thème clair et sombre comme le reste de l'application

## Risques

- Coût du résumé : un appel par fin de tour, qui consomme du quota 5 h et semaine (peu avec Haiku, davantage avec un autre modèle)
- Réponse depuis la carte à un menu du terminal : le menu peut avoir changé entre l'affichage et le clic, même risque que la carte du chat
- Format des `.jsonl` et de la ligne d'activité non documentés par Anthropic : peuvent changer avec une version de Claude Code

## Modifications prévues

- HAICtor.Core : modèle de vue du tableau de bord (liste des cartes par bande, tri, temps d'attente), résumé de fin de tour (déclenché quand Claude cesse de travailler : réponse finie, question ou autorisation, calcul précédent abandonné, appel `BackgroundClaude`, stockage)
- HAICtor/Sidebar : ligne "Tableau de bord" en tête, pastille agrégée
- HAICtor/Panels : vue `DashboardView` (grille, trois bandes, modèles de carte), réutilisation des contrôles de question et d'autorisation du chat
- HAICtor.Core/Notifications : relance d'une attente longue
- HAICtor/Settings : modèle du résumé de fin de tour, délai de relance
- Localization : textes français et anglais
- Raccourci Ctrl+0 dans `WindowShortcuts`

## Décisions et questions ouvertes

### Décisions prises

- Vue dans la zone centrale avec trois bandes et réponse directe depuis les cartes : demandé par Jean (combinaison du tableau de bord et de la file "À moi de jouer")
- Résumé "Fait / Reste" : modèle au choix dans Paramètres, "Aucun" possible. D'abord Haiku par défaut, puis "Aucun" par défaut (Jean, 2026-12-07 : tout usage de Haiku sur le tableau de bord désactivé par défaut)
- Relance d'une attente longue dans ce cahier des charges
- Sessions lancées dans HAICtor seulement, sessions libres comprises : HAICtor n'a l'état en direct que de celles-là
- Bande "En cours" dans l'ordre de l'arbre : les cartes restent à leur place, on les retrouve d'un coup d'œil
- Pas de filtre pour l'instant : le but est de tout voir sur un écran, à ajouter si le tableau devient chargé

- Une seule relance par attente : rappeler sans harceler, la carte en rouge et la pastille orange suffisent ensuite

### Questions ouvertes

Questions ouvertes : aucune
