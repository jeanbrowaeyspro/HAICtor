# Cahier des charges : choix du modèle et changement d'agent en cours de session

## Objet

Choisir le modèle d'une session dans une seule liste, modèles Claude et Mistral mêlés, et pouvoir en changer à tout moment, y compris vers l'autre fournisseur sur une session déjà commencée, sans que l'utilisateur voie la différence au-delà de la réponse du nouvel agent. Complète `CDC_Mistral_Vibe.md`, dont il remplace la règle "fournisseur fixé à la création de la session".

## Principes retenus

- Une seule liste de modèles dans la barre de session : modèles Claude et modèles Mistral (Jean, 2026-12-10).
- Changement de modèle possible sur une session commencée. Vers l'autre fournisseur : la conversation est compactée avec le plus petit modèle du fournisseur précédent, puis le résumé est donné au nouvel agent. L'utilisateur ne voit pas plus que ça la différence (Jean, 2026-12-10).
- Une seule jauge de contexte, qui suit le fournisseur en cours (Jean, 2026-12-10).
- Saisie : "Message à l'agent" au lieu de "Message à Claude" (Jean, 2026-12-10).

## Existant

- Fournisseur enregistré dans la session (`Session.Provider`), fixé à la création ("Nouvelle session" ou "Nouvelle session Mistral").
- Liste des modèles Claude : `SessionCommands.Models` (alias de Claude Code). Liste Mistral : `configOptions` de Vibe, connue seulement une fois la session Vibe ouverte (`VibeSession.OnOptionsChanged`).
- Changement de modèle Claude en cours de session : `/model` tapé dans Claude Code. Mistral : `session/set_config_option`.
- Compactage Claude en arrière-plan avec bascule au message suivant (`BackgroundCompaction`, `CompactionLines`) : résumé écrit dans le .jsonl, reprise sous le même identifiant.
- Historique d'une session Mistral arrêtée : rejoué par Vibe (`session/load`), HAICtor ne lit pas ses fichiers.
- Réglages d'une session : `SessionOptions` (mode, modèle, effort), par session, par environnement et général. Depuis la 2.3.2, une session Claude ignore un modèle ou un effort inconnu de Claude Code.

## Liste des modèles

- Une seule liste, groupée par fournisseur : Claude (Fable, Opus, Sonnet, Haiku), puis Mistral (modèles fournis par Vibe).
- Pastille "Par défaut" sur le modèle des nouvelles sessions (réglage général). Aucun prix affiché dans la liste (Jean, 2026-12-22). "Modèle par défaut", choix laissé à Claude Code, n'est dans la barre que si la session ou le réglage général l'utilise. "Opus 1M" retiré, comme dans Claude Code : un ancien réglage devient Opus (Jean, 2026-12-22).
- Modèles Claude affichés avec leur version ("Opus 5.6"), comme ceux de Mistral (Jean, 2026-12-22). Claude Code ne reçoit que l'alias (`opus`) et choisit lui-même la version : HAICtor affiche la plus haute qui a déjà répondu sur le poste, sinon la plus haute de la liste des tarifs. Après une mise à jour de Claude Code qui change de version, le nom suit à la première réponse du nouveau modèle.
- Familles de modèles Claude : Fable, Opus, Sonnet et Haiku toujours proposées, plus toute autre famille présente dans la table des prix que Claude Code garde dans `.claude.json` (Jean, 2026-12-22). Une famille ainsi trouvée est transmise à Claude Code par son identifiant complet, la version installée pouvant ne pas en avoir l'alias.
- Modèles Mistral proposés seulement si Vibe est installé.
- Liste Mistral lue au démarrage de HAICtor : Vibe lancé en arrière-plan, sans fenêtre, le temps d'une `session/new` dans le dossier de données de HAICtor (seule réponse qui donne les modèles), session supprimée aussitôt (pour qu'elle n'apparaisse ni dans Vibe ni dans l'arborescence), puis Vibe arrêté. Compte Mistral non connecté ou échec : aucun modèle Mistral proposé, rien d'affiché (Jean, 2026-12-10).
- Liste des niveaux de réflexion : celle du fournisseur du modèle choisi.
- Le fournisseur d'une session se déduit de son modèle. Nouvelle session (bouton "+", Ctrl+N, menu "Nouvelle session") : fournisseur du modèle retenu pour elle (dernier choix de l'environnement, sinon réglage général, qui peuvent être un modèle Mistral). L'entrée "Nouvelle session Mistral" disparaît (Jean, 2026-12-10).
- Le dernier choix d'une session, Claude ou Mistral, redevient celui de son environnement : la correction de la 2.3.2 (choix Mistral gardés pour la session seule) est levée, puisque le fournisseur suit désormais le modèle.
## Changement de modèle

- Même fournisseur : comme aujourd'hui (`/model` pour Claude, `set_config_option` pour Mistral), sans compactage.
- Autre fournisseur, résumé lancé en arrière-plan dès le choix du modèle (tour en cours : à la fin du tour). Pastille verte pulsée sur la barre pendant le résumé. Le message tapé entre-temps est retenu et part au nouvel agent dès que le résumé est prêt (Jean, 2026-12-10) :
  1. Résumé de la conversation par le plus petit modèle du fournisseur précédent : Haiku pour Claude, le plus petit modèle proposé par Vibe pour Mistral (Mistral Large 4 tant que c'est le seul).
  2. Le résumé est donné au nouvel agent comme début de conversation, sans s'afficher comme un message de l'utilisateur.
  3. Le fil reste à l'écran sans rechargement visible ni retour en arrière de la position de lecture.
- Fil à l'écran : HAICtor garde sa propre copie du fil Mistral à mesure qu'il arrive (entrées du fil converties), sous le dossier de données de HAICtor. Une session arrêtée ou passée par Mistral s'affiche sans lancer Vibe. Une session Vibe créée hors de HAICtor, sans copie, reste rejouée par Vibe (`session/load`) (Jean, 2026-12-10).
- Retour vers Claude : la session Claude précédente est reprise sous le même identifiant, résumé écrit dans son .jsonl comme pour la bascule de compactage (groupe d'onglets Claude in Chrome et Remote Control gardés).
- Réglage absent chez le nouveau fournisseur : valeur la plus proche. Plan devient Manuel, "Très haut" et "Max" deviennent High. Le réglage choisi reste mémorisé et revient au retour vers un fournisseur qui l'a (Jean, 2026-12-10).

## Jauge et barre de session

- Une seule jauge de contexte : Claude (lecture actuelle) ou Mistral (`usage_update`), selon l'agent en cours.
- Quota du forfait Vibe déplacé avec les jauges du compte (à côté des jauges 5 h et semaine de Claude), hors de la barre de session (Jean, 2026-12-10).
- Combos de la barre : bloc "Dernière activité" gardé à gauche, largeur réduite à son texte (Jean, 2026-12-10).

## Sécurités conservées et risques

- Une session ne tourne jamais à deux endroits : l'ancien agent est arrêté avant que le nouveau reçoive le premier message.
- Un résumé en échec : la session reste sur l'ancien agent, bandeau d'échec comme pour le compactage.
- Le résumé fait perdre le détail de la conversation (comme tout compactage).

## Modifications prévues

- `Session` : fournisseur en cours (déduit du modèle), identifiants Claude et Vibe gardés tous les deux, parties du fil dans l'ordre (Claude, Mistral...) pour l'affichage.
- `SessionCommands` / barre de session : liste unique groupée par fournisseur, niveaux de réflexion du fournisseur choisi, correspondance des réglages absents.
- Lecture de la liste Mistral au démarrage (`ExternalTools`, client ACP) : `session/new` puis suppression de la session, Vibe arrêté.
- `SessionManager` : changement de fournisseur (résumé en arrière-plan, arrêt de l'ancien agent, lancement du nouveau avec le résumé, message retenu), nouvelle session lancée selon le fournisseur du modèle.
- Résumé : Claude par `BackgroundCompaction` avec Haiku, Mistral par une session Vibe d'arrière-plan sur le plus petit modèle. Retour vers Claude par `CompactionLines` sous le même identifiant.
- Copie du fil Mistral : écrite par `VibeSession` à mesure, relue pour l'affichage d'une session arrêtée.
- `SidebarViewModel` : entrée "Nouvelle session Mistral" supprimée. `WorkspaceStore` : dernier choix Mistral de nouveau retenu par l'environnement.
- `SessionBar.xaml` : jauge du forfait Vibe retirée (vers `UsageBar`), largeur de "Dernière activité" réduite. `ChatView.xaml` / `FrenchCatalog.cs` : "Message to the agent".
- Tests : liste unique, correspondance des réglages, changement de fournisseur avec un faux `vibe-acp`, copie du fil.

## Décisions et questions ouvertes

### Décisions prises

- Liste unique de modèles, changement de fournisseur en cours de session par résumé du plus petit modèle du fournisseur précédent (Jean, 2026-12-10).
- Une seule jauge de contexte, quota Vibe avec les jauges du compte (Jean, 2026-12-10).
- "Dernière activité" à gauche, largeur réduite (Jean, 2026-12-10).
- "Message à l'agent" dans la saisie (Jean, 2026-12-10).
- Fournisseur d'une nouvelle session déduit du modèle retenu pour elle, plus d'entrée "Nouvelle session Mistral" (Jean, 2026-12-10).
- Liste des modèles Mistral lue au démarrage de HAICtor par un Vibe en arrière-plan (Jean, 2026-12-10).
- Changement de fournisseur : résumé lancé dès le choix du modèle, message suivant retenu jusqu'au résumé prêt (Jean, 2026-12-10).
- Fil Mistral : copie gardée par HAICtor pour l'affichage, sans dépendre du format des fichiers de Vibe ni le relancer. Remplace pour les sessions de HAICtor la relecture par `session/load` (Jean, 2026-12-10).
- Réglage absent chez le nouveau fournisseur : valeur la plus proche, réglage choisi rétabli au retour (Jean, 2026-12-10).

### Questions ouvertes

Questions ouvertes : aucune
