# Cahier des charges : statistiques d'utilisation

## Objet

Montrer dans HAICtor ce que consomment les sessions : modèle, effort, tokens (entrée, cache, sortie, réflexion), sous-agents, par session, par projet et dans le temps. Relier cette consommation aux jauges 5 h et semaine pour savoir quelle session a fait monter la limite.

## Principes retenus

- Source : les fichiers `.jsonl` de session de Claude Code, déjà lus par HAICtor. Rien à ajouter au relais ni à la configuration de Claude Code
- Chaque réponse n'est comptée qu'une fois (dédoublonnage sur l'identifiant du message : une réponse s'écrit sur plusieurs lignes)
- Statistiques de la session affichée : en bas du volet droit, à la place de la rubrique "Tâches" de l'onglet Sous-agents (les tâches restent affichées dans le chat)
- Vue d'ensemble : fenêtre "Statistiques" indépendante (sans propriétaire, dans la barre des tâches, peut passer derrière la fenêtre principale ou aller sur un autre écran)
- Seuls les tokens et les % des limites sont affichés, jamais un prix ni un montant : toujours faux avec un abonnement (Jean, 2026-12-22)
- Les limites 5 h et semaine restent en %, comme dans l'application Claude, avec l'heure prévue d'atteinte de la limite 5 h quand elle tombe avant la remise à zéro. Pas de nombre de tokens (Jean, 2026-12-22)
- Tout l'historique est compté : tous les `.jsonl` existants, y compris les sessions lancées hors de HAICtor, lus au premier lancement en tâche de fond

## Existant

- Lecture des fichiers de session : `HAICtor.Core/Transcripts` (`TranscriptMonitor`, `TranscriptTailReader`, `TranscriptLocator`). Emplacement : `<config>\projects\<dossier encodé>\<id>.jsonl`, `<config>` = `CLAUDE_CONFIG_DIR` de la session, sinon `%USERPROFILE%\.claude`
- Sous-agents : `<id session>\subagents\agent-<id>.jsonl` et `.meta.json` (type d'agent, modèle), `SubagentFiles`
- Chaque réponse du `.jsonl` porte : `model`, `usage.input_tokens`, `cache_creation_input_tokens`, `cache_read_input_tokens`, `output_tokens`, `output_tokens_details.thinking_tokens`, `service_tier`, `speed`. L'effort n'est pas sur la réponse : il est pris sur la ligne `api-request` qui la précède (`output_config.effort`)
- Jauges 5 h et semaine de Claude lues toutes les 60 s par `AccountUsagePoller` et celles de ChatGPT toutes les 5 min par `CodexReading` et sur notification des sessions Codex
- Affichage des jauges : `UsageBar` (HAICtor/Panels)
- Volet droit : `TabControl RightPanel` (MainWindow.xaml), onglets Sous-agents, Commandes, Changements, Mémoire, Terminal. Largeur réglable par séparateur, jamais repliable
- Onglet Sous-agents (`SubagentsPanel`) : liste des sous-agents, puis rubrique "Tâches" en bas, presque toujours vide ("Aucune tâche."). Les mêmes tâches s'affichent déjà dans le chat (`ChatTaskList`)
- Limites de l'abonnement : le service d'utilisation ne donne que des pourcentages, aucune limite en tokens n'est publiée par Anthropic

## Statistiques d'une session

Panneau en bas du volet droit (onglet Sous-agents), à la place de la rubrique "Tâches". Suit la session affichée, mis à jour à chaque réponse.

- Tokens : entrée, cache lu, cache écrit, sortie, dont réflexion. Taux de lecture du cache (cache lu / entrée totale)
- Modèle et effort : répartition des tokens par modèle et par effort quand ils ont changé en cours de session
- Sous-agents : nombre, tokens et modèle de chacun, total ajouté à celui de la session
- Part des jauges : % de la fenêtre 5 h et de la semaine attribués à la session (voir "Estimation des limites")

## Estimation des limites

- Estimation mesurée : HAICtor rapproche le coût au tarif de l'API des réponses d'une période (une par remise à zéro) et la hausse du % de la jauge sur la même période, et en déduit des dollars par point de %. Plus fidèle à la montée de la jauge qu'une somme brute de tokens
- L'estimation s'affine au fil des relevés. Elle sert à la part des jauges de chaque session et à la courbe de la fenêtre Statistiques, jamais affichée elle-même

## Tarifs des modèles

- Ne servent qu'à l'estimation des limites et à la part des jauges d'une session
- Tarifs de l'API par modèle et par type de token, relus en ligne une fois par jour dans la liste publique de LiteLLM (GitHub), modèles de Claude et de Mistral. La dernière liste lue est gardée sur le poste (`model-prices.json`), et un modèle qui en disparaît garde son dernier tarif
- Secours : tarifs inscrits dans le code de HAICtor, hors ligne avant toute lecture ou pour un modèle absent de la liste. Modèle absent des deux : pas compté dans la part des jauges, tokens comptés quand même
- Un tarif ajouté ou changé s'applique à tout l'historique, le coût étant calculé à la lecture

## Volet droit repliable

- Chevron vers la droite (police d'icônes) au bout de la rangée d'onglets du volet droit : replie le volet entier vers la droite
- Volet replié : fine bande à droite avec un chevron vers la gauche. Un clic sur la bande le déplie. Ouvrir le terminal du volet le déplie aussi
- Titres des onglets du volet en 13 pt : les cinq onglets et le chevron tiennent sur une rangée à la largeur par défaut
- État et largeur gardés au redémarrage

## Fenêtre Statistiques

Ouverte par un clic sur les jauges en bas de la fenêtre et depuis le menu.

- Dans le temps : 30 jours, 12 semaines ou 12 mois, barres empilées en jetons bruts par modèle utilisé (nom affiché dérivé de l'identifiant, tarif connu ou non), rangés du plus consommé au moins consommé. Couleur mémorisée par modèle dans la base (`model_colors`) et gardée d'un affichage à l'autre, sauf si un modèle plus consommé de la même période l'a déjà : deux modèles d'un même graphique n'ont la même couleur que s'il en compte plus que les 10 de la palette
- Deux graphiques avec chacun une courbe Claude et une courbe ChatGPT. Le graphique 5 h porte sur 1, 3 ou 7 jours (boutons propres). Celui de la semaine suit la période du haut (30 jours, 12 semaines, 12 mois) et marque les remises à zéro de chaque forfait dans sa couleur. Au survol, chaque valeur est accompagnée de son heure de relevé
- Rubrique "Détail", repliée par défaut :
  - Par groupe / projet / environnement, selon l'arborescence de HAICtor
  - Par modèle et par effort : répartition des tokens, tokens de sortie moyens par tour pour chaque niveau d'effort
  - Sessions les plus lourdes : classement, double-clic pour ouvrir la session

## Historique des jauges 5 h et semaine

- Chaque jauge reçue est enregistrée séparément avec le fournisseur, l'heure, le pourcentage consommé et l'heure de remise à zéro. Une notification partielle de Codex ne redonne pas de date aux anciennes valeurs
- Courbes de la fenêtre Statistiques coupées quand deux relevés sont à plus de 15 min (65 min au-delà de 30 jours, où il ne reste qu'un relevé par heure), relevé isolé marqué d'un point
- Prévision à côté de la jauge 5 h (barre du bas), au rythme de la dernière demi-heure : "Limite atteinte vers 16:40", masquée si elle tombe après la remise à zéro. Les relevés seuls suffisent, sans attendre l'estimation en dollars
- Seuls les relevés Claude servent aux estimations en pointillés, à la prévision et à la part de chaque session. L'historique ChatGPT commence au premier relevé enregistré

## Stockage et rattachement

- Base SQLite `%LOCALAPPDATA%\HAICtor\stats.db` (Microsoft.Data.Sqlite)
- Une ligne par réponse (identifiant du message, session, sous-agent, heure, modèle, effort, tokens par type), totaux calculés par requête
- Textes des conversations (messages de l'utilisateur et textes de Claude du fil principal, sans résultats d'outils ni sous-agents) gardés dans la même base, avec un index plein texte FTS5, pour la recherche de la barre latérale. Une base d'une version antérieure relit tout l'historique une fois pour les indexer
- Lecture incrémentale : position lue gardée par fichier `.jsonl`, seule la suite est lue. Premier lancement : tout l'historique en tâche de fond, sans bloquer l'interface
- Dossiers lus : `%USERPROFILE%\.claude\projects` et le `CLAUDE_CONFIG_DIR` de chaque environnement qui en définit un
- Rattachement d'une session : par son dossier de travail, au projet de HAICtor qui a ce dossier. Aucun projet : rubrique "Autres dossiers", par dossier
- Relevés des jauges : détaillés 30 jours, puis un par heure. Les tokens des réponses sont gardés sans limite

## Risques

- Format des `.jsonl` non documenté par Anthropic : peut changer avec une version de Claude Code. Champ absent : compté à 0, jamais d'erreur
- Limite estimée en dollars par point de % : imprécise les premiers jours, et fausse si Anthropic change le calcul des jauges
- Part des jauges d'une session : approchée quand plusieurs sessions tournent en même temps (répartie au prorata du coût au tarif de l'API)
- Sessions de l'application Claude ou d'un autre poste : elles font monter la jauge sans `.jsonl` sur ce poste, l'estimation en tient compte mal

## Modifications prévues

- `HAICtor.Core/Stats` (nouveau) : lecture des réponses dans les `.jsonl` (réutilise `TranscriptJson`, `SubagentFiles`), base SQLite, requêtes de regroupement, table des tarifs, estimation de la limite, prévision 5 h
- `UsageTracker` / `AccountUsagePoller` : chaque relevé enregistré dans la base
- `SubagentsPanel` : rubrique "Tâches" remplacée par le panneau de statistiques de la session
- `UsageBar` : prévision 5 h, clic qui ouvre la fenêtre Statistiques
- Fenêtre `StatisticsWindow` (nouvelle) et entrée de menu
- `MainWindow` : volet droit repliable, état gardé dans les réglages
- Traductions (`FrenchCatalog`) des nouveaux textes

## Décisions et questions ouvertes

### Décisions prises

- Statistiques de session en bas du volet droit, à la place de "Tâches" : rubrique jamais utilisée, tâches déjà visibles dans le chat
- Fenêtre "Statistiques" pour la vue d'ensemble : ne prend pas de place quand on ne s'en sert pas
- "Valeur API" en euros et taux dollar / euro retirés (Jean, 2026-12-22)
- Heure prévue d'atteinte de la limite 5 h affichée, nombres de tokens (limite et restants) retirés : moins parlants que le % (Jean, 2026-12-22)
- Historique complet : les statistiques sont utiles dès le premier jour
- Panneau de session : tokens et cache, modèle et effort, sous-agents, part des jauges
- Limite estimée par mesure en dollars par point de % (coût au tarif de l'API) : seule voie sans limite publiée, et la jauge suit le coût, pas le volume brut
- Tarifs lus en ligne chaque jour (LiteLLM), table du code en secours : à jour dès la sortie d'un modèle, rien à régler (Jean, 2026-12-22). La page de tarifs d'Anthropic, officielle, n'a pas été retenue : tableau de documentation, sans Mistral
- Fenêtre Statistiques : temps, arborescence, modèle et effort, sessions les plus lourdes, courbe des jauges
- Relevés des jauges gardés, courbe et prévision de l'heure d'atteinte de la limite 5 h
- SQLite : regroupements rapides sur des mois d'historique
- Sessions hors projet comptées sous "Autres dossiers", par dossier
- Relevés des jauges détaillés 30 jours puis un par heure, tokens gardés sans limite
- Bouton de repli au bout des onglets du volet droit, bande fine pour déplier
- Graphique dans le temps en jetons bruts par modèle utilisé, une couleur mémorisée par modèle, plus de liste figée de familles ni de colonnes Équivalent / Valeur API dans le graphique (2.9.2, 2026-12-21). Couleurs distinctes dans un même graphique au-delà de 10 modèles rencontrés (revue de code, 2026-12-21)

### Questions ouvertes

Questions ouvertes : aucune
