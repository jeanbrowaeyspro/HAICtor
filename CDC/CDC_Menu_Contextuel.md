# Cahier des charges : session HAICtor depuis le menu contextuel de l'Explorateur

## Objet

Clic droit sur un dossier, ou dans le fond d'un dossier, dans l'Explorateur : "Ouvrir une session HAICtor ici" lance une session Claude Code dans ce dossier.

## Comportement

- Entrée posée par l'installeur (HKCU, `Software\Classes\Directory\shell\HAICtor` et `Directory\Background\shell\HAICtor`), retirée à la désinstallation. Commande : `HAICtor.exe --dossier "%V"`.
- Sous Windows 11, l'entrée est dans "Afficher d'autres options" (Maj+F10). Le menu court de Windows 11 n'accepte que les applications empaquetées (MSIX).
- HAICtor déjà ouvert : le lancement dépose le dossier dans `%LOCALAPPDATA%\HAICtor\Echanges\Dossiers`, rappelle la fenêtre et se ferme. HAICtor fermé : il démarre et traite le dossier une fois les déplacements en attente faits.
- Demande de plus de 5 minutes à la reprise : retirée sans session.
- Dossier qui a un projet (casse ignorée) : nouvelle session dans le premier environnement du projet, sélectionnée (Jean, 2026-11-27).
- Dossier sans projet, y compris un sous-dossier d'un projet (Jean, 2026-11-27) : question "Ce dossier n'a pas encore de projet dans HAICtor" avec trois réponses.
  - Créer le projet : nom demandé (nom du dossier proposé), rangé dans le groupe du projet classé le plus proche au-dessus, sinon dans "Non classées".
  - Session libre : session dans le dossier cliqué, projet du dossier rangé dans "Non classées" sans rien demander, comme une session venue de l'application Claude.
  - Annuler : rien n'est créé.
- Dossier introuvable : message d'erreur, aucune session.

## Décisions

- "Session libre" = session dans le dossier cliqué, rangée dans "Non classées" (Jean, 2026-11-27). Une session libre de HAICtor au sens strict tourne dans le dossier caché de son groupe, sans intérêt ici.
- Pas de réglage pour masquer l'entrée du menu.

Questions ouvertes : aucune
