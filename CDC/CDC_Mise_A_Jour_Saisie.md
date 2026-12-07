# Cahier des charges : mise à jour qui attend la fin de la saisie

## Objet

Une mise à jour acceptée ferme HAICtor dès qu'aucune session ne travaille. Si Jean est en train d'écrire un message à ce moment-là, HAICtor se ferme sous ses doigts et le texte est perdu. La mise à jour doit aussi attendre la fin de la saisie : elle laisse finir le message, et ne passe outre qu'au bout d'une minute sans aucune modification du texte non envoyé. Le texte non envoyé est remis dans la saisie au redémarrage.

## Principes retenus

- La saisie en cours bloque la mise à jour comme une session au travail
- Une saisie immobile depuis 1 min ne bloque plus : la mise à jour se fait quand même
- Même bandeau d'attente qu'aujourd'hui, texte complété
- Aucun texte non envoyé perdu à la fermeture pour mise à jour
- Rien ne change à la proposition de mise à jour ni au téléchargement

## Existant

- `UpdateService` (HAICtor/Updates) : après "Installer" et le téléchargement, `InstallWhenFree` installe tout de suite si `WorkingSessions()` est vide, sinon demande "Redémarrer maintenant" / "Attendre la fin des tâches" / renoncer (`WorkingSessionsDialog`)
- Attente : minuterie de 2 s (`OnWaitTick`), installation dès que `WorkingSessions()` est vide, bandeau "La mise à jour vers la version {0} attend la fin de {1} session(s) en cours de travail. HAICtor redémarrera ensuite tout seul." avec "Redémarrer maintenant" et "Annuler"
- `WorkingSessions` : sessions qui travaillent ou ont un sous-agent en cours (`SessionManager`)
- Au redémarrage, les sessions arrêtées sur une question sont relancées (`KeepQuestionsForRestart`)
- Texte de la saisie du chat : `ChatViewModel.Draft`, non gardé à la fermeture de HAICtor
- Dictée en cours : `ChatDictation.IsActive`

## Saisie active

- Une saisie est active si une zone contient du texte non envoyé modifié il y a moins de 1 min :
  - saisie du chat d'une session, affichée ou non
  - champ de réponse libre d'une carte "À toi" du tableau de bord
- Une dictée en cours compte comme une saisie active, quel que soit le temps écoulé
- Texte envoyé ou effacé : la zone n'est plus active
- Toute modification (frappe, collage, dictée, suppression) remet le compteur de 1 min à zéro
- Le déplacement du curseur seul ne compte pas comme une modification

## Déroulement

- Après le téléchargement, `InstallWhenFree` regarde les sessions au travail et la saisie active
  - ni l'une ni l'autre : installation tout de suite, comme aujourd'hui
  - sessions au travail : même question qu'aujourd'hui. "Attendre" attend aussi la fin de la saisie
  - saisie active seulement : pas de question, passage direct en attente avec le bandeau
- Pendant l'attente, à chaque relevé (2 s) : installation quand aucune session ne travaille et qu'aucune saisie n'est active
- "Redémarrer maintenant" du bandeau : installation tout de suite, comme aujourd'hui, saisie comprise
- "Annuler" du bandeau : comme aujourd'hui

## Texte gardé au redémarrage

- Avant de fermer HAICtor pour la mise à jour, le texte non envoyé de chaque zone est gardé avec sa session, comme les questions en attente (`KeepQuestionsForRestart`)
- Au redémarrage :
  - texte de la saisie du chat : remis dans la saisie de sa session, curseur à la fin
  - texte d'une carte "À toi" : remis dans le champ de la carte si la question est de nouveau posée, sinon dans la saisie du chat de la session
- Le texte remis n'est pas envoyé : il attend Entrée
- Vaut pour toute fermeture par la mise à jour, forcée ou non ("Redémarrer maintenant" compris)

## Bandeau

- Sessions au travail seulement : texte actuel
- Saisie active seulement : "La mise à jour vers la version {0} attend la fin de votre saisie. HAICtor redémarrera seul 1 min après votre dernière frappe si le message n'est pas envoyé. Votre texte sera remis dans la saisie."
- Les deux : "La mise à jour vers la version {0} attend la fin de {1} session(s) en cours de travail et de votre saisie. Votre texte sera remis dans la saisie."

## Sécurités conservées et risques

- Une saisie oubliée ne bloque pas la mise à jour plus d'une minute après la dernière frappe
- Le texte non envoyé n'est pas perdu : il revient dans la saisie au redémarrage
- Une fenêtre de dialogue ouverte (Paramètres) ne retarde pas la mise à jour : un réglage modifié mais pas encore validé est perdu

## Modifications prévues

- HAICtor.Core/Chat : `ChatViewModel` note l'heure de la dernière modification de `Draft`
- HAICtor.Core/ViewModels : même chose pour le champ de réponse des cartes "À toi"
- HAICtor/Sessions : `SessionManager` donne la saisie active (zones non vides modifiées depuis moins de 1 min, dictée en cours)
- HAICtor/Sessions : `SessionManager` garde le texte non envoyé avant la fermeture pour mise à jour et le remet au redémarrage
- HAICtor/Updates : `UpdateService.InstallWhenFree` et `OnWaitTick` attendent aussi la saisie, `BannerText` selon le cas
- Localization : deux textes de bandeau en français et anglais
- Tests : saisie active ou non selon l'heure, attente puis installation après 1 min, dictée qui bloque, bandeau selon le cas, texte gardé puis remis au redémarrage

## Décisions et questions ouvertes

### Décisions prises

- La saisie en cours bloque une mise à jour en attente, au plus 1 min après la dernière modification (Jean) : laisser finir le message sans qu'un texte oublié bloque la mise à jour indéfiniment
- Texte non envoyé gardé et remis dans la saisie au redémarrage (Jean) : la mise à jour forcée ne fait plus rien perdre
- Une fenêtre de dialogue ouverte (Paramètres) ne retarde pas la mise à jour (Jean) : seules la saisie et la dictée comptent, une fenêtre oubliée ne bloque rien
- Délai de 1 min fixe, pas de réglage dans Paramètres (Jean) : cas rare, 1 min suffit pour finir une phrase

### Questions ouvertes

Aucune.
