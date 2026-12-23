# Cahier des charges : consignes et compétences communes à tous les agents

## Objet

Faire de HAICtor la source des consignes, des skills et des plugins de l'utilisateur, au lieu des fichiers de Claude Code. Chaque agent (Claude Code, Mistral Vibe, Codex) les reçoit de cette source, et la synchronisation avec GitHub est faite par HAICtor, pas par un agent.

## Principes retenus

- Un fichier `HAICtor.md` reprend le contenu général de `CLAUDE.md`.
- Le fichier d'instructions de chaque agent s'appuie sur `HAICtor.md`, et ses skills et plugins sont chargés en accord avec lui.
- Les agents n'ont pas de lien direct avec GitHub. HAICtor gère la synchronisation.
- HAICtor est public : rien de propre à un utilisateur, à un dépôt ou à une marketplace dans l'application. Chacun a ses consignes et ses dépôts.

## Existant

### Dans HAICtor

- Synchronisation vers un dépôt GitHub privé de l'utilisateur (`HAICtor.Core/Sync`) : `CLAUDE.md`, `settings.json`, `commands`, `skills`, `agents`, `output-styles`, `rules` du dossier de Claude Code, rangés sous `claude/`, plus les réglages de HAICtor sous `haictor/`.
- Publication dans un dépôt de plugins (`PluginRepository`) : commandes seulement, version augmentée, envoi, puis mise à jour par Claude Code.
- Consignes affichées et modifiées : fichiers `CLAUDE.md` seulement (`MemoryScope`).

### Dans les agents (poste de Jean, 2026-12-23, à généraliser)

- Claude Code : source de fait. `CLAUDE.md`, `rules`, marketplaces reliées à GitHub.
- Codex : `AGENTS.md` renvoie vers `CLAUDE.md` et vers un index de chemins des fichiers de Claude.
- Mistral Vibe : un hook de début de session injecte `CLAUDE.md` et `rules`, `skill_paths` vise un dossier de Claude, les plugins sont dans `~/.vibe/plugins`.
- Trois mécanismes différents, tous dépendants de l'organisation de Claude Code.

## Source commune

- Contenu : `HAICtor.md`, règles par domaine, skills, plugins.
- Skills au format `SKILL.md`.
- Emplacement local : `%USERPROFILE%\.haictor\`, à côté des dossiers des agents et lisible par eux.
- `HAICtor.md` ne contient que ce qui vaut pour tout agent. Ce qui nomme un outil ou un modèle propre à un agent reste dans une partie réservée à cet agent.

## Distribution aux agents

- Le fichier d'instructions d'un agent ne contient qu'un renvoi vers `HAICtor.md` et les consignes propres à cet agent. Aucun contenu commun recopié.
- Renvoi exécuté par l'agent quand il le permet, plutôt que demandé en texte : import `@chemin` de Claude Code, hook de début de session de Vibe (comme aujourd'hui).
- Codex : mécanisme à essayer (import, hook ou simple phrase dans `AGENTS.md`).

## Plugins et dépôts

Hors première version : skills, plugins et marketplaces restent comme aujourd'hui.

## Synchronisation

- Source commune dans le dépôt privé de synchronisation, sous `haictor/`, avec la même liste blanche et le même contrôle des secrets que le reste (`ConfigSelection`, `SecretScanner`).
- HAICtor ouvert : synchronisation comme aujourd'hui.
- HAICtor fermé : les agents lisent les fichiers locaux, les changements partent au lancement suivant.
- Commande `sync` ajoutée aux commandes de pilotage (`PilotCommands`) : synchronise sans fenêtre et affiche le résultat dans la console.
- Aucune tâche planifiée.

## Reprise de l'existant

1. L'utilisateur active la fonction.
2. Un agent propose le découpage : `HAICtor.md`, règles par domaine, partie propre à chaque agent.
3. L'utilisateur relit et valide. Sans validation, rien ne change.
4. Les fichiers d'origine sont sauvegardés, puis remplacés par les renvois.

## Interface

- Paramètres, onglet "Synchronisation" : activation de la source commune (désactivée par défaut), état de chaque agent présent (renvoi en place, absent, modifié à la main), désactivation avec retour aux fichiers d'origine.
- Activation : ouverture de la session qui propose le découpage, puis validation.
- Vue des consignes globales : `HAICtor.md` et les règles, modifiables.

## Sécurités conservées et risques

- Aucun fichier d'un agent n'est écrasé sans copie ni sans que l'utilisateur soit prévenu d'une modification faite à la main.
- Jamais d'identifiants ni de clés dans un dépôt.
- Dépôt de plugins partagé avec d'autres personnes : son format n'est pas changé par la reprise.
- HAICtor modifie ici la configuration des agents, ce qu'il évite ailleurs : la fonction est activée par l'utilisateur, désactivée par défaut.

## Essais de la première version

Principe : un mot témoin, inventé pour l'essai, écrit à un seul endroit. Un agent qui le restitue a bien lu la source.

| Essai | Manipulation | Réussi si |
|---|---|---|
| Chargement | Mot témoin dans `HAICtor.md`, nouvelle session de chaque agent dans un dossier vide, question "quel est le mot témoin ?" | Les trois répondent, sans avoir cherché eux-mêmes le fichier à la demande |
| Source unique | Mot témoin changé dans `HAICtor.md` seul, nouvelles sessions | Les trois donnent le nouveau mot, l'ancien n'existe plus nulle part |
| Règle par domaine | Autre mot témoin dans la règle du code automate, question sur un fichier ST, puis session sans rapport | La règle est lue dans le premier cas, pas chargée dans le second |
| Partie propre à un agent | Mot témoin dans la partie réservée à Claude | Claude le connaît, pas les autres |
| Hors HAICtor | Application fermée, sessions lancées au terminal | Mêmes réponses |
| Reprise sans perte | Avant et après la bascule, liste des consignes comparée ligne à ligne | Aucune consigne perdue ni en double |
| Retour arrière | Désactivation de la fonction | Les fichiers d'origine de chaque agent sont rétablis à l'identique |
| Commande | HAICtor fermé, règle modifiée puis `sync` | Le changement est dans le dépôt, aucune fenêtre ouverte |
| Second poste | Synchronisation puis activation sur une machine vierge | Le premier essai y réussit |

- Sessions d'essai en ligne de commande sans fenêtre (`claude -p`, `codex exec`, `vibe -p`), lancées après accord de l'utilisateur.
- Les essais automatiques de HAICtor travaillent sur des dossiers temporaires, jamais sur la configuration du poste.
- Mots témoins retirés après les essais.

## Modifications prévues

- `HAICtor.Core/Sync` : source commune dans la liste blanche.
- `HAICtor.Core/Providers` : par agent, mise en place, contrôle et retrait du renvoi (un même contrat pour les trois).
- `HAICtor.Core/Memory` : `HAICtor.md` parmi les consignes affichées.
- `HAICtor.Core/Requests/PilotCommands` et `HAICtor/App` : commande `sync`.
- Paramètres : partie "source commune" et textes dans les deux langues.

## Après la première version

### Skills et plugins

- Chaque agent est configuré pour lire le dossier de la source (marketplace locale, chemin de skills), sans copie.
- Distribués à tous les agents : skills, commandes, serveurs MCP, et aussi hooks et sous-agents, adaptés à chaque agent quand c'est possible.
- Un agent qui corrige un skill le modifie directement dans la source.
- HAICtor détecte la modification et la publie automatiquement (version augmentée, envoi).
- Dépôt de plugins d'une équipe : source supplémentaire au format inchangé, distribuée aux trois agents, publication comprise.
- Plugins actifs choisis par projet dans HAICtor, pour les trois agents. Projet sans choix : liste par défaut définie une fois par l'utilisateur.
- Plugins de tiers (catalogue officiel, etc.) : eux aussi installés, mis à jour et distribués par HAICtor.

### Mémoire

- Mémoire commune dans la source, lue et écrite par tous les agents, synchronisée.
- Mémoire déjà constituée par Claude : reprise dans la source à l'activation, après validation de l'utilisateur.

### Ménage

- Retrait des mécanismes actuels de Vibe et Codex liés aux skills, puis suppression du dépôt local `claude-plugins`.

## Décisions et questions ouvertes

### Décisions prises

- Première version : consignes et règles seules. Skills et plugins restent comme aujourd'hui (Jean, 2026-12-23).
- La source commune est gérée par HAICtor et s'adresse à tout utilisateur, l'application étant publique (Jean, 2026-12-23).
- Renvoi vers `HAICtor.md`, pas de fichier généré avec le contenu : une même chose ne s'écrit pas deux fois (Jean, 2026-12-23).
- La source des consignes et des skills n'est jamais dans le dépôt de développement de HAICtor (Jean, 2026-12-23).
- La source commune est rangée dans le dépôt privé de synchronisation de l'utilisateur (Jean, 2026-12-23).
- À l'activation, un agent propose le découpage du `CLAUDE.md` existant entre partie commune et partie propre à Claude, l'utilisateur valide. Rien n'est remplacé sans son accord (Jean, 2026-12-23).
- Synchronisation au prochain lancement de HAICtor, plus une commande `sync`, sans tâche planifiée (Jean, 2026-12-23).
- Source locale dans `%USERPROFILE%\.haictor\` (Jean, 2026-12-23).
- Le dépôt local `claude-plugins` sera supprimé une fois ses plugins repris par la source commune et vérifiés, donc après la première version (Jean, 2026-12-23).
- Après la première version, dans ce même cahier des charges : les points de la section "Après la première version" (Jean, 2026-12-23).

### Questions ouvertes

Questions ouvertes : aucune.
