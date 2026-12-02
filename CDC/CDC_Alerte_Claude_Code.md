# Cahier des charges : alerte de changement de Claude Code

## Objet

HAICtor lit l'écran, les sorties de commande, les fichiers .jsonl, les hooks et la barre d'état de Claude Code. Une nouvelle version peut changer ces formats et rendre des fonctions de HAICtor inopérantes sans que rien ne le montre : aujourd'hui l'écart n'est écrit que dans le journal. L'alerte prévient Jean, dans l'application, quand une version non validée est installée ou quand une fonction ne marche plus.

## Principes retenus

- Réglage dans Paramètres, désactivé par défaut, réservé à Jean (outil de maintenance, pas une fonction pour tout utilisateur)
- Deux états seulement : désactivé, activé. Pas de niveau intermédiaire
- Rien de nouveau dans Claude Code : tout vient de ce que HAICtor lit déjà (version, écarts de format)
- Cinq points : réglage, bandeau, détail par fonction, contrôle de santé au démarrage, dédoublonnage

## Existant

- `ClaudeCodeVersion` (HAICtor.Core/ClaudeCode) : lit `claude --version` au démarrage, compare à `ClaudeCodeFormat.ValidatedVersion` (2.1.327), écrit dans le journal (avertissement si plus récente), propriété `IsNewerThanValidated`
- `FormatDrift` (HAICtor.Core/ClaudeCode) : `Report(what, detail)`, un seul avertissement par type d'écart, journal seulement
- Signalements actuels : `HookActivity`, `SessionActivity`, `StatusFile`, `TerminalMenu`, `ClaudeExtensions` (plugin list, mcp list), `SessionTranscript`, `TranscriptUsageReader`
- La version apparaît dans À propos
- Réglages : `AppSettings` (HAICtor.Core/Settings), fenêtre `SettingsContent`
- Procédure de mise à jour après changement : `RESTE_A_FAIRE.md`, section "Nouvelle version de Claude Code"

## Réglage

- Case "Prévenir quand Claude Code change" dans Paramètres, décochée par défaut
- Décochée : aucun bandeau, aucun contrôle de santé, le journal reste comme aujourd'hui

## Bandeau

- Bande fermable en haut de la zone centrale, visible quelle que soit la session ou la vue affichée
- Texte court : version installée, nombre de familles de fonctions touchées, bouton "Détail"
- Affiché seulement si au moins une famille est dégradée. Une version plus récente sans écart ni contrôle en échec n'affiche rien (elle reste visible dans À propos et le journal)
- Claude Code absent ou muet à `--version` : bandeau d'erreur ("Claude Code introuvable ou muet"), toutes les familles dégradées
- Fermer le bandeau le masque jusqu'au prochain démarrage de HAICtor, sauf nouvel écart (voir Dédoublonnage)

## Détail par fonction

- Panneau ouvert par "Détail" : une ligne par famille de fonctions de HAICtor (environ dix), état "OK" ou "dégradé", et ce qui n'a pas été reconnu
- Familles prévues : barre d'état, questions et menus, retour arrière, autorisations, activité et état des sessions, historique de session, statistiques, extensions (plugins et connecteurs), compte et usage
- Chaque appel à `FormatDrift.Report` est rattaché à une famille. Un écart non rattaché va dans une ligne "Autre"
- Bouton "Copier le rapport" : copie dans le presse-papier la version installée, la version validée, les familles dégradées et les textes non reconnus (jamais de contenu privé, comme `FormatDrift`), à coller dans une session pour corriger
- Bouton "Relancer le contrôle" (voir section suivante)

## Contrôle de santé au démarrage

- Lancé une fois au démarrage de HAICtor, relançable par un bouton du panneau de détail
- Vérifie que les commandes et fichiers lus par HAICtor répondent dans le format attendu : `claude --version`, `claude plugin list`, `claude mcp list`, dossier et lignes des .jsonl, présence du relais de HAICtor (hook et barre d'état injectés par `--settings`). La réception réelle du hook et de la barre d'état n'est observable que par les écarts de `FormatDrift`, rattachés à leur famille
- Un contrôle en échec marque sa famille "dégradée" dans le panneau

## Dédoublonnage par version

- Aucune mémoire entre deux démarrages : tant que le problème existe, le bandeau revient à chaque démarrage (contrôle de santé en échec, écart constaté)
- Le bandeau fermé reste fermé jusqu'au prochain démarrage, sauf si un écart jamais vu depuis le démarrage est signalé : il se rouvre
- Passer `ValidatedVersion` à la version installée (procédure de `RESTE_A_FAIRE.md`) ne supprime que la mention "plus récente" : un écart réel continue d'alerter

## Sécurités conservées et risques

- Les replis des lecteurs (terminal, valeur précédente) et le journal ne changent pas : l'alerte s'ajoute
- Réglage décoché : aucune commande claude supplémentaire, donc aucun coût pour un utilisateur normal
- Risque de faux positif : un contrôle trop strict alerterait sans panne réelle. Chaque contrôle ne teste que ce que HAICtor lit réellement
- Le rapport copié ne contient ni message, ni chemin, ni jeton

## Modifications prévues

- `AppSettings` et `SettingsContent` : case "Prévenir quand Claude Code change", fichier de langue (français et anglais)
- `FormatDrift` : chaque signalement porte une famille de fonctions, événement "nouvel écart" pour rouvrir le bandeau, liste des écarts de la session
- Nouveau type (HAICtor.Core/ClaudeCode) : familles de fonctions et leur état (OK, dégradé, raison), construit à partir de `FormatDrift` et du contrôle de santé
- Nouveau contrôle de santé (HAICtor.Core/ClaudeCode) : commandes et fichiers lus, réception du hook et de la barre d'état, lancé au démarrage et par bouton
- `ClaudeCodeVersion` : état "Claude Code absent ou muet" exposé au bandeau
- Interface (HAICtor) : bandeau en haut de la zone centrale, panneau de détail, boutons "Relancer le contrôle" et "Copier le rapport"
- Tests : familles et rattachement des écarts, bandeau (affiché, masqué, rouvert), contrôle de santé, rapport sans contenu privé
- `RESTE_A_FAIRE.md` : ajouter l'alerte aux signes d'une version non validée

## Décisions et questions ouvertes

### Décisions prises

- Désactivé par défaut, pour Jean seul. Deux états seulement
- Alerte en bandeau fermable en haut de la zone centrale : visible partout, sans cacher la session
- Détail par une dizaine de familles de fonctions : lisible d'un coup d'oeil et peu coûteux à entretenir
- Contrôle de santé au démarrage et par bouton manuel : pas de commande claude lancée à chaque session
- Bandeau de retour à chaque démarrage tant que la version validée n'est pas mise à jour : pas de fichier de mémoire à gérer, et l'alerte ne s'oublie pas

- Bandeau affiché seulement si une famille est dégradée : une version plus récente sans écart n'alerte pas
- Claude Code absent ou muet : bandeau d'erreur, toutes les familles dégradées
- Un nouvel écart pendant la session rouvre le bandeau fermé
- Bouton "Copier le rapport" dans le panneau de détail

### Questions ouvertes

Questions ouvertes : aucune
