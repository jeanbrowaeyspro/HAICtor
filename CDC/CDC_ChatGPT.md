# Cahier des charges : ChatGPT dans HAICtor

## Objet

Utiliser ChatGPT dans HAICtor à côté de Claude Code et de Mistral Vibe : même arborescence, même fil de chat, mêmes réglages de session quand ils ont un équivalent.

## Principes retenus

- ChatGPT est intégré sous forme de sessions Codex, avec l'abonnement ChatGPT (Jean, 2026-12-23).
- Claude Code et Mistral Vibe restent pilotés comme aujourd'hui.
- Règles déjà retenues pour tout agent : pas de lecture d'écran pour le fil, HAICtor ne modifie pas le poste, textes communs disant "l'agent", liste unique des modèles (`CDC_Choix_Modele_Agent.md`).

## Existant

- Deux fournisseurs : Claude Code (ConPTY, .jsonl, hooks) et Mistral Vibe (ACP, `CDC_Mistral_Vibe.md`).
- Côté HAICtor, à réutiliser : `HAICtor.Core/Providers`, `IRunningSession`, `ISessionConsole`, `ISessionOptionsTarget`, conversion en `TranscriptEntry`.
- Poste (2026-12-23) : Codex CLI 0.180.0 installé, connecté avec le compte ChatGPT.
- Dictée : celle de Claude Code (`/voice`, écran de son terminal, compte Claude.ai obligatoire, `CDC_Dictee_Vocale.md`). Annonce vocale : résumé de fin de tour par une copie jetable de la session Claude (`CDC_Annonce_Vocale.md`). Aucune des deux ne marche telle quelle pour Codex.
- `codex app-server` (marqué expérimental) : JSON-RPC sur stdin / stdout. D'après le schéma généré par la version 0.180.0, non essayé :
  - sessions : `thread/start`, `resume`, `fork`, `list`, `archive`, `delete`, `revert`, `name/set`, `compact/start`
  - tour : `turn/start`, `steer`, `interrupt`, réponse, réflexion et étapes au fil de l'eau
  - autorisations : commande, modification de fichier, question à l'utilisateur
  - compte : connexion, `model/list`, `account/rateLimits/read`, jetons (`thread/tokenUsage/updated`)

## Pilotage

Codex, l'agent de code de ChatGPT, par `codex app-server` : un processus sans fenêtre, sur le modèle de l'intégration Mistral.

## Lancement et cycle d'une session

- Sessions Codex créées hors HAICtor (terminal, application) : listées par `thread/list`, jamais par lecture des fichiers de Codex, rangées par dossier dans le projet correspondant, sinon dans "Non classées".

## Fil de chat

(à rédiger)

## Autorisations et modes

(à rédiger)

## Modèle, compactage, jetons et jauges

(à rédiger)

## Fonctions sans équivalent

(à rédiger)

## Sécurités conservées et risques

- L'interface `app-server` est expérimentale : elle peut changer d'une version de Codex à l'autre.
- Voix de Codex (`thread/realtime`) non essayée : transcription seule, langue française, compte ChatGPT et micro à vérifier. Si l'essai échoue, le choix du moteur de dictée est à reprendre.

## Modifications prévues

(à rédiger)

## Décisions et questions ouvertes

### Décisions prises

- Sessions d'agent Codex (fichiers, commandes, dans un dossier), pas de conversation simple par API (Jean, 2026-12-23).
- Sessions Codex créées hors HAICtor reprises dans l'arborescence, rangées par dossier dans le projet correspondant, sinon dans "Non classées" (Jean, 2026-12-23).
- Première version complète : fil en direct, autorisations, images et fichiers joints, commandes et skills, jetons, jauges du forfait, terminal à la demande, dictée et annonce vocales (Jean, 2026-12-23).
- Dictée d'une session Codex par la voix de Codex, à essayer avant implémentation (Jean, 2026-12-23).
- Annonce vocale d'une session Codex : résumé fait par Codex, sur une copie jetable de la session avec un petit modèle (Jean, 2026-12-23).

### Questions ouvertes

Priorité moyenne :

1. Correspondance des modes d'autorisation HAICtor avec ceux de Codex.
