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
- `HAICtor.md` ne contient que ce qui vaut pour tout agent. Ce qui nomme un outil ou un modèle propre à un agent reste dans une partie réservée à cet agent.

## Distribution aux agents

- Le fichier d'instructions d'un agent ne contient qu'un renvoi vers `HAICtor.md` et les consignes propres à cet agent. Aucun contenu commun recopié.
- Renvoi exécuté par l'agent quand il le permet, plutôt que demandé en texte : import `@chemin` de Claude Code, hook de début de session de Vibe (comme aujourd'hui).
- Codex : mécanisme à essayer (import, hook ou simple phrase dans `AGENTS.md`).

## Plugins et dépôts

(à rédiger)

## Synchronisation

(à rédiger)

## Reprise de l'existant

(à rédiger)

## Interface

(à rédiger)

## Sécurités conservées et risques

- Aucun fichier d'un agent n'est écrasé sans copie ni sans que l'utilisateur soit prévenu d'une modification faite à la main.
- Jamais d'identifiants ni de clés dans un dépôt.
- Dépôt de plugins partagé avec d'autres personnes : son format n'est pas changé par la reprise.
- HAICtor modifie ici la configuration des agents, ce qu'il évite ailleurs : la fonction est activée par l'utilisateur, désactivée par défaut.

## Modifications prévues

(à rédiger)

## Décisions et questions ouvertes

### Décisions prises

- La source commune est gérée par HAICtor et s'adresse à tout utilisateur, l'application étant publique (Jean, 2026-12-23).
- Renvoi vers `HAICtor.md`, pas de fichier généré avec le contenu : une même chose ne s'écrit pas deux fois (Jean, 2026-12-23).

### Questions ouvertes

Priorité haute :

1. Première version : consignes et règles seules, ou aussi skills et plugins ?
2. Emplacement de la source et dépôt : dépôt de synchronisation actuel, ou dépôt distinct ?
3. Un skill modifié par un agent : comment il revient dans la source.

Priorité moyenne :

4. Plugins activés selon le projet.
5. Synchronisation quand HAICtor est fermé.
6. Mémoire des agents : dans le périmètre ou plus tard.
