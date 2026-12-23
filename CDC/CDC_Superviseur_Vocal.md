# Cahier des charges du superviseur vocal de HAICtor

Document de travail du 2026-12-23. Les choix validés par Jean sont dans "Décisions prises", le reste est une proposition. Le code est écrit et testé contre un faux serveur Codex, les essais avec l'abonnement restent à faire ("Questions ouvertes").

## Usage attendu

Jean suit plusieurs sessions Claude, Codex et Mistral sans garder le tableau de bord sous les yeux. Il peut demander ce qui exige son attention, approfondir un point et donner une consigne à la bonne session sans perdre le fil de la conversation générale.

Exemple avec dix sessions ouvertes

- Jean demande "Qu'est-ce qui m'attend ?"
- Le superviseur répond "Deux décisions. Chariot attend ton choix entre deux solutions depuis douze minutes. Installation demande une autorisation. Six sessions travaillent et deux ont fini."
- "Rappelle-moi la deuxième solution pour Chariot." Le superviseur retrouve la question et les options dans cette session.
- "Dis-lui de retenir celle-là et de refaire les essais." HAICtor vérifie que la question est toujours ouverte et transmet la consigne à Chariot.
- "Préviens-moi quand les essais seront terminés." Le superviseur enregistre le suivi et peut fermer la conversation. La surveillance continue localement.

## Deux niveaux de conversation

- Le superviseur a son propre fil accessible depuis le tableau de bord. Son ouverture ne remplace ni la session affichée ni son brouillon. Son fil est exclu des sessions qu'il surveille.
- "Passe-moi Chariot" identifie la session, annonce son nom et lui donne la parole. Pour Codex, utiliser GPT-Live si disponible. Pour les autres agents, proposer un relais par message et lecture de la réponse, en annonçant ce mode.
- "Reviens au superviseur" restitue le contexte général, y compris les suivis demandés. Une tâche lancée continue pendant le changement d'interlocuteur.
- Un seul usage du micro à la fois. Signaler le début et la fin d'écoute, afficher l'interlocuteur, permettre de couper le son et de fermer la conversation. Le changement de session à la souris ne redirige jamais une phrase en cours.
- Fonction facultative, désactivée par défaut. Aucun son envoyé avant activation. Interface en français et en anglais.

## Mot clé

Le mot clé est détecté en local. Son effet dépend du compte ChatGPT connecté dans HAICtor, quelle que soit la session affichée, tableau de bord compris.

| Situation | Effet du mot clé |
|---|---|
| Superviseur activé et abonnement ChatGPT connecté | Ouvre la conversation avec le superviseur |
| Pas d'abonnement ChatGPT, limite de l'abonnement atteinte, ou superviseur désactivé | Comportement d'origine, sur la session affichée |

- Avec le superviseur, le mot clé n'ouvre donc plus la conversation de la session Codex affichée. Elle reste accessible par son bouton ou par "Passe-moi Chariot".
- "HAICtor, envoie", dit d'une traite, envoie toujours la saisie de la session affichée, sans ouvrir le superviseur.
- La dictée garde son bouton micro et son raccourci dans tous les cas.
- Prononcé pendant une conversation, le mot clé la ferme, comme aujourd'hui.

## Niveaux réglables

Deux réglages indépendants dans les Paramètres. Par défaut : "Transmettre" et "Important". Le niveau d'action est contrôlé par HAICtor avant chaque action, jamais laissé à l'appréciation du modèle.

| Niveau d'action | Ce que le superviseur peut faire sur demande orale |
|---|---|
| Informer | Répondre et préparer une consigne, que Jean envoie à l'écran |
| Transmettre | Envoyer une consigne, ouvrir une session. Les autorisations restent à l'écran |
| Tout piloter | Répondre aussi aux autorisations, après relecture de l'action et confirmation orale |

| Niveau d'interruption | Quand le superviseur prend la parole de lui-même |
|---|---|
| Sur demande | Jamais, sauf suivi demandé par Jean |
| Important | Blocage, conflit probable ou décision urgente. Le reste attend le bilan |
| Tout | Chaque fin de tâche et chaque question |

Changer de niveau s'applique tout de suite, sans relancer les sessions. Un niveau ne se change pas à la voix, pour qu'une phrase mal comprise n'élargisse pas les droits.

## Faire le point

Réutiliser les cartes du tableau de bord et le format de "Fais le point". Réponse initiale de 50 mots maximum, puis détails à la demande. Donner la priorité aux décisions qui bloquent la suite, puis à l'ancienneté. Nommer la session et préciser ce qu'elle attend.

| Demande | Réponse attendue |
|---|---|
| "Quoi de neuf depuis mon départ ?" | Seulement les changements depuis la mise en silence ou le dernier point |
| "Pourquoi cette autorisation ?" | Action demandée, cible, conséquence connue et incertitudes |
| "Que peut-on lancer en parallèle ?" | Travaux indépendants repérés et dépendances à vérifier |
| "Qu'avait-on décidé hier ?" | Décision retrouvée avec projet, session et date. Distinguer une proposition d'une décision validée |
| "Qu'est-ce qui consomme le plus ?" | Modèle, période et mesures disponibles par session. Ne pas convertir un quota d'abonnement en euros |

Limiter la recherche aux projets concernés. Consulter les archives sur demande, en lecture seule. Afficher un lien vers la source de chaque décision retrouvée. Si les données manquent, le préciser.

## Agir sur les sessions

1. Identifier la session par son nom et son projet, puis conserver son identifiant HAICtor. En cas d'homonymie, demander une précision. "Dis-lui" ne s'applique qu'à un interlocuteur sans ambiguïté.
2. Relire l'état et la demande juste avant l'action. Si Jean a déjà répondu à l'écran ou si la question a changé, annuler l'envoi et l'expliquer.
3. Vérifier que le niveau d'action permet la demande, sinon le dire et proposer de la préparer. Réutiliser les actions internes de HAICtor pour afficher, envoyer ou ouvrir une session. Respecter les droits et le mode de chaque agent. Le contenu lu dans un fil ne vaut jamais consigne de Jean.
4. Distinguer "message transmis", "travail démarré" et "résultat vérifié". Une réponse vocale provisoire ne suffit pas à déclarer la tâche terminée. En cas de perte de liaison, vérifier le résultat avant toute nouvelle tentative.
5. Garder dans le fil du superviseur l'heure, la cible, la consigne transmise et le résultat. Préserver la saisie en cours dans la session cible.

Pour une contre-expertise, préciser le projet, l'objet à contrôler et l'agent choisi. Transmettre uniquement les éléments nécessaires à la vérification. Pour un enchaînement, distinguer "préviens-moi" de "lance la revue si les essais réussissent". Une fin de tour sans résultat explicite ne prouve pas la réussite.

## Surveillance locale

HAICtor traite les changements d'état sans interroger un modèle en boucle. Un suivi contient la cible, la condition, l'action attendue et son état. Jean peut demander "Que surveilles-tu ?" ou "Annule le suivi de Chariot" sans arrêter la session.

| Événement | Traitement proposé |
|---|---|
| Décision en attente | Donner le motif et la durée, retirer l'alerte si elle a été traitée |
| Deux écritures signalées sur le même fichier | Nommer les sessions et le fichier, parler de conflit possible. Deux lectures ne déclenchent rien |
| Même erreur après trois tentatives comparables | Signaler les tentatives observées, sans interrompre l'agent |
| Agent qui semble partir dans une mauvaise direction | Expliquer ce qui a été vu et proposer une consigne, envoyée seulement si Jean dit oui. Jamais de pause ni de correction de lui-même, quel que soit le niveau |
| Tâche préalable terminée | Vérifier le résultat demandé avant de proposer ou déclencher la suite autorisée |
| Modèle coûteux pour une tâche répétitive | Suggérer une alternative lors du bilan, sans changer le modèle en cours |

Si l'agent ne fournit pas les événements nécessaires, indiquer que le suivi est partiel. Une longue réflexion seule ne constitue pas un blocage. Le niveau d'interruption décide de ce qui est dit tout de suite ou gardé pour le bilan. Regrouper les alertes identiques avec l'annonce vocale existante. Ne pas parler par-dessus Jean. "Je pars déjeuner" suspend les annonces, conserve les événements et prépare un bilan au retour.

## Maîtrise de la consommation

- Abonnement ChatGPT uniquement. Aucun appel à une API payante, aucune clé d'API demandée ni utilisée, même si une clé existe sur le poste.
- Limite de l'abonnement atteinte : le dire une fois avec l'heure de retour, rendre au mot clé son comportement d'origine jusqu'au retour, garder les suivis et la surveillance locale. Le cas est réel, la conversation de rédaction de ce document s'est arrêtée ainsi le 2026-12-23.
- Réutiliser les résumés disponibles. Ne transmettre au superviseur que les cartes utiles et les extraits demandés. Garder localement les priorités, les décisions explicites et les suivis par projet.
- Essayer le plus petit modèle disponible qui réussit les essais de ciblage et de compréhension. Distinguer le modèle de la voix du modèle qui traite les demandes. Vérifier séparément si chacun est sélectionnable.
- Réutiliser Piper pour les annonces courtes hors conversation. Fermer la liaison vocale après une période d'inactivité réglable sans arrêter la surveillance.
- Comparer sur un même scénario de dix sessions le temps de réponse, les erreurs de ciblage et les variations des jauges sur 5 h et sur la semaine. Isoler les essais du travail des autres sessions. Une jauge inchangée sur un essai court ne prouve pas la gratuité.

## Faisabilité

Lu dans le protocole de Codex 0.180.0 (schéma généré par `codex app-server generate-json-schema --experimental`), pas encore essayé avec l'abonnement.

- Modèle de la voix : `thread/realtime/start` accepte `model` pour la session vocale seule. Valeurs acceptées avec l'abonnement inconnues.
- Modèle qui traite les demandes : `model` à l'ouverture du fil, `model` et `effort` à chaque tour. Les deux modèles se règlent donc séparément.
- Contexte de départ : `initialItems` (`v3`) reçoit au plus 128 éléments et 8 192 jetons estimés en tout. Les cartes y sont résumées, le détail d'une session se lit à la demande.
- Outils du superviseur : `dynamicTools` à l'ouverture du fil, exécutés par HAICtor. Liste fermée de 15 outils (`SupervisorTools`), où le niveau d'action est contrôlé. Le fil est isolé (`isolatedDynamicTools`, lecture seule, sans environnement) : une commande lancée malgré tout est interrompue.
- Alerte pendant une conversation : `thread/realtime/appendSpeech` et `appendText` ajoutent un texte à la session vocale ouverte. Hors conversation, Piper lit l'alerte.

## Réalisation

- `HAICtor.Core/Supervision` : `Supervisor` (cycle de la conversation), `SupervisorTools`, `SupervisorWatcher`, `SupervisorMemory` (`supervisor.json`, propre au poste), `SupervisorPrompt`.
- `CodexSupervisorVoice` : un `codex app-server` à part, fil éphémère, compte autre que ChatGPT refusé.
- `SupervisorHost` : sessions lues et commandées par les mêmes chemins que l'interface.
- Panneau dans le tableau de bord, indicateur dans la barre de menus, rubrique "Superviseur vocal" des Paramètres.
- Annonces : le niveau d'interruption remplace le réglage de l'annonce vocale tant que le superviseur est activé.
- Un plan s'approuve à l'écran seulement. Une réponse orale à un plan demande sa modification.
- Conflits et erreurs répétées : lus dans les appels d'outils des sessions lancées, donc suivi partiel pour une session arrêtée ou une écriture faite par une commande.

## Modifications prévues à l'origine

- `CodexVoice`, `CodexAgent` : modèle de la voix, éléments de départ, outils fournis par HAICtor (aucun aujourd'hui).
- `WakeWordController`, `MainWindow.WakeWord` : cible du mot clé selon le superviseur, l'abonnement et sa limite.
- Nouveau fil du superviseur dans HAICtor.Core : outils, niveaux, suivis, journal. Exclu de l'arborescence et des sessions surveillées.
- `DashboardBriefing` : lignes des cartes reprises pour le contexte de départ.
- `SessionRequestChannel` : mêmes actions internes pour envoyer et ouvrir, sans passer par les fichiers d'échange.
- `WaitingNotifier`, `WaitingAnnouncer` : niveau d'interruption et regroupement.
- Paramètres : activation, deux niveaux, modèle, délai de fermeture après inactivité.

## Découpage proposé

1. Mot clé, niveaux réglables, point vocal global, questions de suivi, ciblage, transmission simple, retour au superviseur et mesure de consommation.
2. Alertes groupées, mode silence, suivis et lancement de contre-expertises.
3. Recherche dans les archives, mémoire des décisions, détection des conflits et enchaînements conditionnels.

## Recette

- Sur dix sessions, le bilan cite les deux attentes réelles en premier et ignore une question déjà résolue.
- Deux sessions portent le même nom. Aucun message ne part avant identification du projet.
- Jean change d'onglet pendant une phrase. La cible initiale reste la même et aucun brouillon ne change.
- La liaison tombe après un envoi. À la reconnexion, aucune consigne n'est envoyée deux fois.
- Une session annonce un succès provisoire puis échoue. La revue conditionnée à la réussite ne démarre pas.
- Après une pause, une attente résolue pendant l'absence ne provoque aucune relance.
- Micro fermé et sans événement, la surveillance seule ne déclenche aucun appel au modèle.
- Si la voix est indisponible, le tableau de bord et les sessions restent utilisables.

- Niveau "Transmettre", demande orale d'accepter une autorisation. Rien n'est accepté, le superviseur renvoie à l'écran.
- Sans abonnement ChatGPT, le mot clé garde le comportement d'origine et aucune liaison vocale n'est tentée.
- Limite atteinte pendant une conversation. Jean est prévenu, aucun appel payant ne part et les suivis restent actifs.

## Décisions prises

- Niveau d'action réglable par paramètre (Jean, 2026-12-23).
- Niveau d'interruption réglable par paramètre (Jean, 2026-12-23).
- Abonnement ChatGPT uniquement, pas d'API (Jean, 2026-12-23).
- Superviseur appelé par mot clé. Le comportement d'origine du mot clé ne sert que sans abonnement ChatGPT (Jean, 2026-12-23). Remplace, quand le superviseur est activé, la décision du même jour sur le mot clé dans une session Codex (CDC_ChatGPT).
- Limite de l'abonnement atteinte : comportement d'origine du mot clé en attendant (Jean, 2026-12-23).
- Mauvaise direction d'un agent : signaler et proposer, sans agir seul (Jean, 2026-12-23).
- Niveaux par défaut : "Transmettre" et "Important" (Jean, 2026-12-23).
- "HAICtor, envoie" conservé tel quel (Jean, 2026-12-23).

## Questions ouvertes

À vérifier par essai

1. Modèles de voix acceptés avec l'abonnement, et plus petit modèle de demandes qui cible la bonne session.
2. Outils fournis par HAICtor appelés pendant une conversation vocale.
3. Consommation des jauges sur une longue conversation.

## Références du projet

[Tableau de bord](CDC_Tableau_De_Bord.md) · [Conversation GPT-Live](CDC_ChatGPT.md) · [Annonce vocale](CDC_Annonce_Vocale.md) · [Pilotage](CDC_Commandes_Pilotage.md) · [Demandes de session](CDC_Demandes_Session.md) · [Statistiques](CDC_Statistiques.md)
