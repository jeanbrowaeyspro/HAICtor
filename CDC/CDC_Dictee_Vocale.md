# Cahier des charges : dictée vocale dans la saisie

## Objet

Dicter un message à la souris : un bouton micro à droite de la zone de saisie de HAICtor déclenche la dictée de Claude Code (`/voice`). Le texte dicté arrive dans la zone de saisie de HAICtor, où on le relit et le corrige avant de l'envoyer.

## Principes retenus

- Pas de reconnaissance vocale propre à HAICtor : la dictée est celle de Claude Code (micro capté par Claude Code, transcription par les serveurs d'Anthropic)
- Le texte dicté n'est jamais envoyé seul à Claude : il est repris dans la saisie de HAICtor (solution "relecture")
- Les réglages de dictée sont passés à la session par `--settings` (`ClaudeSessionSettings`), sans toucher aux réglages de l'utilisateur
- Geste du bouton et langue de la dictée réglables dans les réglages de HAICtor

## Existant

- Saisie : `TextBox InputBox` (`HAICtor/Chat/ChatView.xaml`), liée à `Draft`. Le texte part vers Claude Code à l'envoi seulement (`ActiveSession.SendTextAsync`) : la saisie de Claude Code reste vide le reste du temps
- Lecture de l'écran de Claude Code : `TerminalScreen.Read` (`HAICtor.Core/Activity`), à partir des lignes de l'émulateur (`ActiveSession.ScreenRows`), avec la position du texte atténué (`ScreenRow.DimStart`). La ligne de saisie (`InputRow`) et la suggestion atténuée sont déjà lues
- Réglages de session : `ClaudeSessionSettings.Json` (barre d'état, hooks), fichier passé par `--settings`
- Dictée de Claude Code (doc officielle, version 2.1.330) :
  - réglage `voice` : `enabled`, `mode` (`hold` ou `tap`), `autoSubmit`
  - mode hold : touche maintenue (Espace par défaut), maintien détecté par la répétition des frappes. Relâche : la transcription s'insère au curseur et attend Entrée, sauf `autoSubmit`
  - mode tap : un appui démarre, un second arrête et envoie si le texte fait 3 mots ou plus
  - langue : réglage `language`, anglais s'il est vide
  - compte Claude.ai obligatoire : indisponible avec une clé API, Bedrock, Vertex, Foundry

## Essai du 2026-11-23 (pseudo-console de HAICtor, invisible)

- Mode tap, Espace envoyé une fois : "● REC · tap to send" en bas à droite, "▁" (niveau du micro) dans la saisie. Second Espace : arrêt, "No speech detected." (aucune parole pendant l'essai)
- Mode hold, Espace envoyé toutes les 40 ms pendant 4 s : enregistrement pendant l'envoi, arrêt environ 1 s après le dernier espace, "No speech detected.". Aucun espace parasite laissé dans la saisie
- Texte tapé dans la saisie de Claude Code : relu tel quel sur la ligne "❯". Ctrl+U la vide (Claude Code affiche alors "ctrl+y to paste deleted text")
- Essai avec parole, mode hold : "listening…" en bas à droite pendant le maintien, aussi pendant un tour de Claude (la dictée démarre pendant un tour). Les deux fois "No speech detected.", niveau du micro presque nul
- Même poste, Terminal Windows lancé par Jean, `/voice hold` : la dictée marche ("M'entends-tu?" transcrit, avec la langue de dictée en anglais). Claude Code n'apparaît pas non plus dans la liste Windows des programmes qui ont utilisé le micro, cette liste ne prouve donc rien. L'échec vient de l'essai lancé par Claude (pseudo-console ou contexte de lancement), cause à départager
- Même essai en pseudo-console, lancé par Jean depuis son Terminal : la dictée marche. La pseudo-console n'est pas en cause, l'échec venait du contexte de lancement des essais de Claude (sans effet sur HAICtor, lancé par l'utilisateur)
  - le texte s'écrit au fil de la parole sur la ligne "❯", en clair (pas atténué), environ 4 s après le début pour la première phrase, suivi d'un caractère de niveau du micro (▁ à █)
  - au relâchement, les derniers mots arrivent en moins de 0,3 s, "listening…" et le caractère de niveau disparaissent : c'est le texte final
  - ponctuation et majuscules ajoutées par la transcription ("Où es-tu, Claude? M'entends-tu?")
- Dictée de 30 s, même lancement : texte sur 4 lignes d'écran. Les lignes suivantes commencent par deux espaces sous le "❯", la coupure se fait entre deux mots et l'espace de la coupure n'est pas affichée. Au relâchement, la transcription corrige encore la ponctuation du texte déjà affiché ("quelque chose, je" devient "quelque chose. Je")
- Texte tapé sur 3 lignes d'écran : chaque Ctrl+U n'efface qu'une ligne d'écran, en partant de la fin. Il faut autant de Ctrl+U que de lignes. Échap ne vide pas la saisie

## Fonctionnement

1. Bouton micro (icône Segoe) à droite de la saisie, dans la `Grid` de `InputBox`
2. Début de la dictée : HAICtor envoie Espace toutes les 40 ms à la pseudo-console, le bouton passe au rouge
   - geste "maintenir" (par défaut) : tant que le bouton est enfoncé
   - geste "clic / clic" : du premier au second clic
3. Affichage en direct : à chaque changement de l'écran de Claude Code, HAICtor relit sa saisie et remplace le passage dicté dans `InputBox`, au curseur de départ, avec une espace de séparation si besoin
   - texte sur plusieurs lignes d'écran : toutes les lignes entre les deux traits, raccordées par une espace
   - le caractère de niveau du micro (▁ à █) en fin de texte est retiré et affiché par le bouton micro
   - les corrections de la transcription (ponctuation, mots) remplacent le texte déjà affiché
   - `InputBox` est en lecture seule pendant la dictée, pour qu'une frappe n'entre pas en conflit avec le passage réécrit
4. Fin de la dictée : HAICtor arrête l'envoi d'Espace, le bouton montre une attente. L'affichage en direct continue jusqu'au texte final ("listening…" et caractère de niveau disparus), ou jusqu'au message "No speech detected." (passage dicté retiré)
5. Texte final : HAICtor vide la saisie de Claude Code (un Ctrl+U par ligne d'écran, jusqu'à ce que la saisie soit vide), puis rend `InputBox` modifiable, curseur à la fin du passage dicté
6. Le texte est relu, corrigé, puis envoyé comme un message tapé
7. Dictée possible aussi pendant un tour de Claude : le texte arrive dans la saisie de HAICtor de la même façon

## Réglages HAICtor

- Geste du bouton micro : "maintenir" (par défaut) ou "clic / clic"
- Langue de la dictée : français par défaut, passée à la session par le réglage `language`
- Raccourci clavier de la dictée : Verr. Maj par défaut. Même geste que le bouton (maintenir la touche, ou appui / appui). Actif quand la fenêtre de HAICtor a le focus, pas dans les autres applications

## Cas de refus et d'erreur

- Bouton grisé tant que Claude Code n'écoute pas la saisie (`IsInputReady` faux) ou si un menu remplace la saisie
- Compte sans dictée (clé API, Bedrock, Vertex, Foundry) : bouton grisé, bulle d'aide "la dictée demande un compte Claude.ai"
- Micro refusé par Windows ou absent : message de Claude Code relayé en bas de la saisie
- "No speech detected." : rien n'est inséré, le bouton revient au repos
- Délai dépassé sans texte final : passage dicté retiré de `InputBox`, saisie de Claude Code vidée

## Risques

- Texte de Claude Code lu à l'écran : dépend de son affichage, qui peut changer d'une version à l'autre (comme les autres lectures de `TerminalScreen`)
- Espace répétée : si la dictée est coupée côté Claude Code, les espaces s'écrivent dans sa saisie. Ctrl+U en fin de dictée les efface
- Texte sur plusieurs lignes d'écran : l'espace de la coupure n'est pas affichée, HAICtor la remet. Si une coupure tombe entre deux caractères sans espace (mot plus long qu'une ligne), une espace de trop apparaît, à corriger à la relecture
- Son envoyé aux serveurs d'Anthropic
- Verr. Maj : Windows bascule le verrouillage des majuscules à chaque appui. HAICtor doit l'empêcher ou le rétablir à la fin de la dictée, sinon la saisie passe en majuscules (à vérifier à l'essai)
- Le réglage `language` règle aussi la langue des réponses de Claude : la langue de dictée choisie dans HAICtor s'applique donc aussi aux réponses dans les sessions de HAICtor

## Modifications prévues

- `ClaudeSessionSettings.Json` : objet `voice` (`enabled`, `mode` hold, `autoSubmit` false)
- `TerminalScreen` : lecture de la dictée (enregistrement en cours, texte en cours sur une ou plusieurs lignes, niveau du micro, texte final, "No speech detected.")
- `ActiveSession` : démarrage / arrêt de la dictée (envoi répété d'Espace), vidage de la saisie
- `ChatViewModel` : état de la dictée, remplacement en direct du passage dicté dans `Draft`, saisie en lecture seule pendant la dictée
- `ChatView.xaml` : bouton micro, états repos / enregistrement (avec niveau du micro) / attente / grisé
- Réglages HAICtor : geste du bouton, langue de la dictée, raccourci clavier (valeurs et écran des réglages)
- Fenêtre principale : raccourci de dictée, sans basculer le verrouillage des majuscules
- Détection du compte sans dictée (mode de connexion de la session)
- Catalogue des textes (français, anglais)
- Tests : lecture de l'écran de dictée (`TerminalScreenTests`), états du bouton

## Décisions et questions ouvertes

### Décisions prises

- Solution "relecture" : le texte dicté passe par la saisie de HAICtor (demande de Jean)
- Mode hold avec Espace répétée, pas le mode tap : le mode tap envoie seul le message dès 3 mots
- Réglages de dictée par `--settings` de la session : les réglages de l'utilisateur ne changent pas
- Geste du bouton réglable dans HAICtor (Jean). "Maintenir" par défaut : c'est le geste du mode hold de Claude Code
- Langue de la dictée réglable dans HAICtor, français par défaut (Jean) : sans réglage, Claude Code transcrit en anglais
- Dictée possible aussi pendant un tour de Claude (Jean)
- Compte sans dictée : bouton grisé avec explication, pas masqué (Jean)
- Texte affiché en direct dans la saisie de HAICtor pendant la dictée, corrigé au fur et à mesure (Jean). Délai de la transcription de Claude Code : premier texte environ 4 s après le début, puis par morceaux toutes les 0,3 à 0,7 s
- Raccourci clavier réglable dans HAICtor, Verr. Maj par défaut (Jean). Il suit le geste réglé pour le bouton

Questions ouvertes : aucune
