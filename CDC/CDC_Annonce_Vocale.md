# Cahier des charges : annonce vocale des attentes et réveil de la dictée

## Objet

Avec plusieurs sessions en parallèle, Jean n'a pas toujours l'œil sur l'écran. La notification Windows dit qu'une session attend, pas pourquoi. L'annonce vocale dit à voix haute, en une phrase, ce que chaque session attend ("Lefebvre chariot veut lancer un script qui supprime le dossier build"). Haiku écrit la phrase, Piper la lit en local. Le tableau de bord gagne en plus un bouton "Fais le point" et deux aides de Haiku sur les cartes "À toi" : niveau de risque d'une autorisation et réponse suggérée. Enfin, un mot clé prononcé démarre la dictée de la session affichée sans toucher au clavier, même fenêtre réduite.

## Principes retenus

- La phrase vient du résumé de fin de tour déjà calculé par Haiku : une ligne de plus, pas d'appel de plus
- Synthèse vocale locale par Piper, voix française, hors ligne, sans quota
- Annonce au même moment et selon les mêmes règles que la notification Windows (`WaitingNotifier`)
- Rien de nouveau dans Claude Code : tout passe par `BackgroundClaude` et ce que HAICtor lit déjà
- Aucune réponse envoyée à la place de Jean : risque et suggestion ne font qu'aider à répondre
- Mot clé détecté en local, sur le poste : rien n'est envoyé hors du poste avant le démarrage de la dictée. La dictée reste celle de Claude Code (CDC_Dictee_Vocale)
- Désactivés par défaut : annonce vocale, usage de Haiku sur le tableau de bord (résumé "Fait / Reste" compris), mot clé ("HAICtor" par défaut)
- Piper, la voix et le modèle du mot clé sont téléchargés à la première activation, pas livrés avec l'installeur
- Un son indique quand parler, à chaque début de dictée (mot clé, touche, bouton micro), un autre quand l'écoute s'arrête

## Existant

- Résumé de fin de tour : `TurnSummarizer` (HAICtor.Core/Chat), appelé par `SessionManager.Summarize` quand Claude cesse de travailler (réponse finie, question, autorisation). Copie jetable de la session (`BackgroundClaudeRequest.Fork`, sans outils), modèle réglé par `AppSettings.TurnSummaryModel` (Haiku par défaut), réponse "DONE:" / "LEFT:" lue par `TurnSummarizer.Parse`, rangée dans `TurnSummary(Done, Left)` et sessions.json
- Délai maximal d'un résumé : 2 min (`TurnSummarizer.RunTimeout`)
- Notifications : `WaitingNotifier` (HAICtor.Core/Notifications) décide quand prévenir (apaisement 1,5 s, au plus 5 s, regroupement, session affichée écartée, une relance après `GetNotifyAgainDelay`). `WaitingNotifications` (HAICtor/Notifications) l'appelle et affiche par `INotificationDisplay`
- Raisons d'attente : `WaitReason` (`Finished`, `Question`, `Permission`)
- Autorisations : `PermissionRequests` (HAICtor.Core/Activity), outil et cible connus
- Dictée : `ChatDictation` (HAICtor.Core/Chat), dictée de Claude Code (`/voice`, mode hold par Espace répétée), états `Idle`, `Recording`, `Waiting`. Démarrage et arrêt par le bouton micro ou le raccourci (Verr. Maj), geste "maintenir" ou "clic / clic" (`DictationGesture`). Permise seulement avec un compte Claude.ai (`AllowsDictation`)
- Tableau de bord : `DashboardViewModel`, `DashboardView`, ouvert par Ctrl+0 (`WindowShortcuts`)
- Piper : absent de HAICtor et du poste

## Phrase à dire (Haiku)

- Le prompt de `TurnSummarizer` demande une troisième ligne "SAY:", une phrase de 20 mots au plus, écrite pour être lue à voix haute, sans chemin complet, sans code, sans Markdown
- Contenu selon la raison :
  - autorisation : ce que Claude veut faire, en clair (outil et cible), ex. "veut lancer un script qui supprime le dossier build"
  - question : la question en une phrase, ex. "vous demande quel format de date garder"
  - réponse finie : pas de phrase de Haiku, HAICtor dit seulement "<session> a fini", sans attendre le résumé
- Le nom court de la session est ajouté par HAICtor devant la phrase, pas par Haiku
- `TurnSummary` gagne un champ `Say`, non gardé dans sessions.json (sert à l'annonce du moment seulement)
- "SAY" absente ou illisible : "Fait / Reste" gardés, annonce par le texte fixe

## Niveau de risque d'une autorisation (Haiku)

- Pour une attente d'autorisation, le même appel ajoute une ligne "RISK:" avec un mot : `read`, `write` ou `delete`
  - `read` : lecture seule (lire, chercher, lister, consulter une page)
  - `write` : création ou modification de fichiers, commande qui change quelque chose
  - `delete` : suppression, écrasement, réécriture d'historique git, envoi vers l'extérieur (push, mail, publication)
- Badge sur la carte "À toi" : "Lecture" (gris), "Écriture" (orange), "Suppression" (rouge)
- L'annonce vocale ajoute "sans risque" pour `read` et "attention, suppression" pour `delete`
- Badge absent tant que le résumé n'est pas arrivé, ou si la ligne manque
- Le badge ne change rien aux boutons Oui / Toujours / Non

## Réponse suggérée (Haiku)

- Pour une attente de question, le même appel ajoute une ligne "SUGGEST:" :
  - question à choix : le libellé de l'option que Claude recommanderait
  - question libre : une réponse courte (15 mots au plus)
- Carte "À toi" : l'option suggérée est soulignée, ou le champ de réponse libre est pré-rempli, texte sélectionné pour être remplacé d'une frappe
- Jamais envoyée sans clic ni Entrée de Jean
- Pas de suggestion pour une autorisation ni pour une réponse finie

## Lecture par Piper

- Piper et une voix française téléchargés à la première activation dans le dossier de données de HAICtor (environ 25 Mo pour le programme, 60 Mo pour la voix), avec une barre de progression dans Paramètres
- Une phrase = un appel de Piper, son produit en WAV, joué par HAICtor
- File d'attente : une annonce à la fois, dans l'ordre d'arrivée. Une annonce dont la session n'attend plus au moment de la lire est retirée
- Volume et voix réglables. Bouton "Écouter" dans Paramètres pour essayer
- Piper absent ou en échec : pas de son, aucune fenêtre, une ligne dans le journal

## Moment de l'annonce

- Même décision que la notification Windows : `WaitingNotifier` donne les sessions à signaler, regroupées, session affichée dans la fenêtre active écartée
- La notification Windows part comme aujourd'hui, sans attendre Haiku
- L'annonce attend la ligne "SAY" de chaque session, au plus 20 s après la notification. Au-delà : texte fixe de la raison d'attente
- Plusieurs sessions : "Deux sessions vous attendent. Lefebvre chariot veut ... HAICtor vous demande ..." (trois phrases au plus, puis "et N autres")
- Relance après le délai de `GetNotifyAgainDelay` : la phrase précédée de "Toujours en attente depuis 12 minutes"
- Jamais pendant une dictée en cours (`ChatDictation` en `Recording`) : l'annonce attend la fin de la dictée
- Jamais quand le micro est pris par une autre application (visio) : l'annonce est abandonnée, la notification Windows suffit
- Jamais pendant le mode "Ne pas déranger" de Windows

## Bouton "Fais le point" (tableau de bord)

- Bouton en haut du tableau de bord, visible seulement si un modèle de résumé est choisi, raccourci Ctrl+Maj+0 depuis toute la fenêtre
- HAICtor envoie à un Claude Code invisible (`BackgroundClaude`, modèle du résumé, sans session reprise, sans outils) l'état de toutes les cartes : nom, bande, raison et temps d'attente, "Fait / Reste", action en cours
- Réponse : deux ou trois phrases à dire, ex. "Deux sessions vous attendent, la plus ancienne depuis 14 minutes : Lefebvre chariot pour une suppression. Trois travaillent, Optix finit sa compilation."
- Affichée sous le bouton jusqu'au prochain appui, et lue par Piper si l'annonce vocale est activée (sinon Piper n'est pas téléchargé)
- Tableau vide : "Aucune session en cours" lu sans appeler Haiku
- Pendant le calcul : bouton grisé avec la pastille de fond verte pulsée. Échec ou délai dépassé (30 s) : rien de dit, aucun message

## Réveil de la dictée par mot clé

- HAICtor écoute le micro en continu et repère un mot clé ("HAICtor" par défaut), par une reconnaissance locale hors ligne, sans rien enregistrer ni envoyer
- Mot clé reconnu :
  - HAICtor démarre la dictée de la session affichée dans la zone centrale, comme un "clic" du bouton micro
  - fenêtre réduite ou derrière une autre : HAICtor revient d'abord au premier plan, sur la session qui était affichée
  - le son de début de dictée indique quand parler (section suivante)
  - la dictée s'arrête seule après un silence de 5 s (détection de voix locale), ou sur le mot "Stop", ou au clic du bouton micro
  - le son de fin de dictée indique que l'écoute est finie
  - le texte arrive dans la saisie et attend Entrée, comme une dictée à la main
- Envoi à la voix : le mot clé suivi de "Envoie" ("Hector, envoie"), dit d'une traite à tout moment, envoie la saisie sans toucher au clavier. Pendant une dictée (mot clé ou à la main), il l'arrête, attend le texte, retire les mots de la commande de la saisie puis envoie. "Envoie" seul ne fait rien
- Pas de réveil :
  - pendant une annonce de Piper (évite que HAICtor se réveille lui-même)
  - pendant une dictée déjà en cours
  - quand le micro est pris par une autre application (visio)
  - quand aucune session n'est affichée (tableau de bord à l'écran)
  - quand la session affichée ne permet pas la dictée (compte non Claude.ai, Claude Code arrêté) : son d'échec, aucune fenêtre
- Pastille dans la barre d'état quand l'écoute est active (micro ouvert), cliquable pour la couper jusqu'au prochain démarrage de HAICtor
- Moteur de reconnaissance local : Vosk (paquet NuGet, licence Apache 2.0), petit modèle français hors ligne (environ 40 Mo), téléchargé à l'activation comme la voix de Piper
- Reconnaissance limitée par une grammaire aux seuls mots attendus (mot clé, "Stop", mot clé suivi de "Envoie") plus un mot "inconnu" qui absorbe le reste : moins de faux réveils, charge faible
- Le mot clé s'écrit avec des mots du vocabulaire du modèle : "HAICtor" est reconnu comme "hector", prononciation à valider sur le poste

## Sons de début et de fin de dictée

- Aujourd'hui, rien n'indique quand commencer à parler : Claude Code met plusieurs secondes à écouter après l'appui
- Un son court joue quand Claude Code écoute vraiment, c'est-à-dire au premier "listening…" lu à l'écran (`ChatDictation`, passage de `_listened` à vrai), pas à l'appui
- Même son pour les trois façons de démarrer : mot clé, touche de la dictée, bouton micro
- Son de fin, court et plus aigu, quand l'écoute s'arrête (passage de `Recording` à `Waiting`), quelle que soit la cause : silence, "Stop", touche, bouton micro. Utile surtout avec le mot clé, où la dictée s'arrête seule
- Son d'échec, plus grave, si la dictée ne démarre pas (délai dépassé, micro refusé, compte sans dictée)
- Sons nets et bien audibles (pleine amplitude, notes d'environ 0,5 s), distincts de celui des notifications Windows, joués par HAICtor sans Piper ni téléchargement, au volume réglé dans les Paramètres
- Indépendant de l'annonce vocale : marche même si l'annonce est désactivée

## Paramètres

- "Sons de début et de fin de dictée" : case, cochée par défaut (n'a d'effet que si on dicte)
- "Volume des sons" : curseur, 100 % par défaut, grisé si les sons sont décochés. Le son de début est rejoué à chaque réglage
- "Réveil de la dictée par mot clé" : case, décochée par défaut
- "Mot clé" : "HAICtor" par défaut, champ libre refusé s'il contient un mot hors du vocabulaire de Vosk
- "Sensibilité" : curseur (moins de faux réveils / moins de mots manqués)
- "Envoi à la voix" : case, décochée par défaut
- "Annonce vocale" : Aucune / Attentes seulement / Attentes et fins de tour. Aucune par défaut
- "Voix" : voix françaises de Piper proposées, une par défaut
- "Volume" : curseur
- "Modèle du résumé de fin de tour" : "Aucun" par défaut (Haiku jusqu'ici), Haiku proposé en tête de liste
- "Niveau de risque des autorisations" : case, décochée par défaut
- "Réponse suggérée" : case, décochée par défaut
- Modèle du résumé sur "Aucun" : pas de "Fait / Reste", de phrase sur mesure, de risque ni de suggestion. L'annonce lit le texte fixe et "Fais le point" est masqué
- Un réglage déjà enregistré sur un poste garde sa valeur : seul le défaut d'une installation neuve change
- Synchronisés entre postes comme les autres réglages (dépôt GitHub privé). Piper, la voix et le modèle du mot clé ne le sont pas : chaque poste les télécharge à l'activation

## Comportement général

- Bilingue : prompt en anglais avec réponse dans la langue de l'interface, textes fixes dans `FrenchCatalog.cs`, voix anglaise si l'interface est en anglais
- Thème clair et sombre pour les badges et le bouton
- Aucune fenêtre ouverte par Piper ni par le lecteur de son

## Risques

- Coût : la phrase, le risque et la suggestion ne coûtent que quelques jetons de plus dans l'appel existant. "Fais le point" coûte un appel par appui
- Délai de Haiku (quelques secondes) : annonce décalée après la notification, au plus 20 s
- Risque classé par Haiku : il peut se tromper, d'où un badge d'information seulement, jamais de réponse automatique
- Détection du micro pris par une autre application : se fait par une clé de registre Windows non documentée, à valider sur le poste
- Piper : source et licence du programme et de la voix à vérifier avant de le livrer
- Vosk ne connaît pas "HAICtor" : reconnu par un mot proche ("hector"), faux réveils possibles sur ce prénom
- Écoute continue du micro : charge processeur à mesurer (quelques % visés), faux réveils dans un atelier bruyant ou pendant une conversation
- Micro partagé entre la détection de HAICtor et la dictée de Claude Code : la détection se met en pause pendant la dictée, à valider sur le poste
- Retour au premier plan depuis l'arrière-plan : Windows peut le refuser à une application qui n'a pas la main (bouton qui clignote dans la barre des tâches), à valider sur le poste. La dictée démarre quand même
- Démarrage de la dictée sans geste maintenu : le mode hold de Claude Code demande une Espace répétée, HAICtor la tient jusqu'à la fin de parole détectée
- Format des `.jsonl` non documenté par Anthropic : la copie jetable peut changer avec une version de Claude Code (risque déjà présent pour le résumé)

## Modifications prévues

- HAICtor.Core/Chat : `TurnSummarizer` (prompt, lecture de "SAY", "RISK", "SUGGEST"), `TurnSummary` (champs `Say`, `Risk`, `Suggestion`)
- HAICtor.Core/Notifications : ajout d'un annonceur qui reçoit les alertes de `WaitingNotifier`, attend les phrases, compose le texte et gère la file
- HAICtor.Core : interface `ISpeech` (faux dans les tests), point de situation du tableau de bord (prompt, appel, lecture de la réponse)
- HAICtor/Notifications : `WaitingNotifications` relié à l'annonceur, contrôles dictée, micro et "Ne pas déranger"
- HAICtor : lecteur Piper (lancement caché, WAV, lecture), téléchargement du programme et de la voix
- HAICtor : écoute du micro et détection du mot clé, de "Stop" et "Envoie", fin de parole, interface `IWakeWord` (faux dans les tests)
- HAICtor.Core/Chat : `ChatDictation` démarrée par le mot clé, arrêt sur fin de parole, signale le début d'écoute, la fin d'écoute et l'échec
- HAICtor : pastille d'écoute dans la barre d'état, lecture des trois sons de dictée (fichiers WAV dans `Ressources\`)
- HAICtor.Core/Settings : `AppSettings.TurnSummaryModel` vide par défaut, nouveaux réglages de la voix et du mot clé
- HAICtor.Core/ViewModels et HAICtor/Panels : badge de risque, suggestion sur la carte "À toi", bouton "Fais le point"
- HAICtor/Dialogs : réglages de l'annonce vocale
- `WindowShortcuts` : Ctrl+Maj+0
- Localization : textes français et anglais
- Tests : lecture des nouvelles lignes, composition des annonces, file, attente de 20 s, faux `ISpeech`, cas sans réveil avec un faux `IWakeWord`

## Décisions et questions ouvertes

### Décisions prises

- Phrase écrite par Haiku dans l'appel du résumé de fin de tour : pas d'appel de plus, la copie jetable connaît déjà le contexte du tour
- Piper en local : voix naturelle, hors ligne, sans quota
- Même moment et mêmes règles que la notification Windows : un seul mécanisme de décision, pas d'annonce pour la session déjà sous les yeux
- Risque et suggestion en information seulement : Jean garde la main sur chaque réponse
- Réveil de la dictée par mot clé dans ce cahier des charges (demande de Jean) : il complète l'annonce vocale pour dicter sans clavier
- Mot clé reconnu en local : le micro n'envoie rien hors du poste tant que la dictée n'a pas démarré
- Piper, voix et modèle du mot clé téléchargés à la première activation (Jean) : installeur inchangé pour qui ne s'en sert pas
- Désactivés par défaut : annonce vocale, Haiku sur le tableau de bord (résumé compris), mot clé (Jean)
- Mot clé "HAICtor" par défaut (Jean)
- Son de début de dictée pour les trois façons de démarrer (Jean) : on ne sait pas aujourd'hui quand commencer à parler. Joué au début réel de l'écoute, pas à l'appui, sinon il annoncerait trop tôt
- Moteur du mot clé : Vosk (Jean). Français, hors ligne, mot clé modifiable sans entraînement
- Annonce qui attend la phrase de Haiku 20 s au plus, puis texte fixe (Jean) : la phrase sur mesure vaut quelques secondes de décalage, la notification Windows part sans attendre
- Fin de tour annoncée par une phrase simple "<session> a fini" (Jean) : la phrase complète reste pour les questions et autorisations, qui demandent une action
- Micro pris par une autre application : annonce abandonnée, pas reportée (Jean). La notification Windows et la carte du tableau de bord restent, et un report lâcherait plusieurs annonces d'un coup à la fin de l'appel
- Mot clé pour la session affichée seulement (Jean). Rien quand le tableau de bord est à l'écran, pour l'instant
- Mot clé écouté aussi fenêtre réduite ou derrière une autre (Jean) : HAICtor revient au premier plan, sinon il faudrait cliquer dessus d'abord
- Son de fin de dictée en plus de celui du début (Jean) : dit quand l'écoute est finie, surtout utile quand la dictée s'arrête seule sur un silence
- Raccourci de "Fais le point" : Ctrl+Maj+0 (Jean), à côté de Ctrl+0 qui ouvre le tableau de bord
- Envoi à la voix par "Envoie" gardé, case décochée par défaut (Jean) : va au bout de l'usage sans clavier
- Envoi par le mot clé suivi de "Envoie", à tout moment, au lieu de "Envoie" seul dans les 5 s après la dictée (Jean, 2026-12-07) : un seul envoi réussi sur 9 dictées, la fenêtre de 5 s après un son de fin peu audible ne se trouvait pas
- Silence de fin de dictée porté de 1,5 s à 5 s (Jean, 2026-12-07) : 1,5 s coupait la phrase à chaque respiration
- Sons de dictée plus forts et plus longs, avec un volume réglable (Jean, 2026-12-07) : les sons d'origine étaient inaudibles

### Questions ouvertes

Priorité basse
1. Choix de la voix française par défaut (à écouter avant de trancher)
2. Mot clé dit quand le tableau de bord est à l'écran : que faire (rien pour l'instant) ?
