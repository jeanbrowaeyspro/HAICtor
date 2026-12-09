# Publier une version de HAICtor

## Numérotation

| Version | Numéro | Étiquette | Branche | Release GitHub |
|---|---|---|---|---|
| Essai | `X.Y.n` (n > 0) | `vX.Y.n` | `essai` | préversion |
| Livraison | `X.Y` (`X.Y.0`) | `vX.Y` | `main` | normale |

- Numéro source unique : `HaictorVersion` dans `Versions.props` (`X.Y.n` pour un essai, `X.Y.0` pour une livraison),
  repris par HAICtor.exe, HAICtor.Relay.exe et l'installeur. Il monte dès la première modification après une
  publication, une seule fois.
- Les versions se comparent indice par indice : 0.0.9 < 0.0.10 < 0.1.
- HAICtor ne propose les versions d'essai que si la case "Inclure les versions d'essai" des Paramètres est cochée
  (décochée par défaut).

## Étapes

1. Sur la branche (`essai` ou `main`), `Versions.props` porte le numéro à publier et `CHANGELOG.md` a sa rubrique
   (`## [0.0.2] - AAAA-MM-JJ`), tout est commité et poussé, la compilation et les tests passent sur le poste. Le
   workflow ne lance aucun test : ce contrôle local est le seul.
2. Version d'essai : sur la branche `essai`, lancer depuis le poste

   ```
   powershell -ExecutionPolicy Bypass -File publier-essai.ps1
   ```

   Le script fait les contrôles du workflow, compile HAICtor et le relais (relais en .NET normal, pas en natif :
   le linker C++ de l'AOT n'est pas installé sur le poste), construit l'installeur avec Inno Setup dans
   `build\essai`, pousse `essai` et l'étiquette `vX.Y.n`, puis crée la préversion. À la fin, la mise à jour est
   disponible tout de suite. Le workflow ne part pas sur une étiquette d'essai.
3. Livraison : sur `main`, créer et pousser l'étiquette, puis lancer le workflow à la main (le push de l'étiquette
   ne le déclenche pas sur ce dépôt, les livraisons 2.0, 2.2 et 2.3 sont toutes parties ainsi) :

   ```
   git tag v0.1
   git push origin v0.1
   gh workflow run Release --ref v0.1
   ```

   Vérifier une seule fois que le run existe (`gh run list --limit 1`), sans l'attendre (règle de Jean, skill
   `haictor:haictor-projet`). Le workflow `Release` (onglet Actions du dépôt) vérifie que l'étiquette correspond à `Versions.props` et que
   `CHANGELOG.md` a la rubrique, compile HAICtor (relais natif), construit `HAICtor-Setup-0.1.0.exe` et crée la
   Release avec l'installeur en pièce jointe et la rubrique du CHANGELOG comme notes.
4. Vérifier la Release, puis installer ou laisser HAICtor proposer la mise à jour au démarrage.

Après le push de main, de essai et de l'étiquette, s'arrêter là : ne pas suivre le workflow (ni `gh run watch`, ni
`gh release view`, ni suivi en arrière-plan), le suivi se fait à part. Dire seulement que main, essai et l'étiquette sont
poussés.

Une étiquette n'est jamais republiée : en cas d'échec, corriger, monter `Versions.props` à l'indice suivant
(rubrique du CHANGELOG comprise) et pousser la nouvelle étiquette.

## Tests

- Pendant le développement : seulement les classes de tests du sujet traité, par exemple
  `dotnet test tests/HAICtor.Tests -c Release --filter "FullyQualifiedName~SessionManagerTests"`.
- Suite complète (`dotnet test HAICtor.sln -c Release`, 30 s environ) : une seule fois par publication, sur le dernier
  commit, avant l'étiquette. Pas de nouvelle série pour le commit de version (`Versions.props` et `CHANGELOG.md`
  seuls), ni sur un commit déjà passé.
- Un test qui attend un délai réel (relecture des fichiers toutes les 2 s, `PromptAcknowledgeDelay` de 10 s) se
  corrige en écrivant dans le test ce que Claude Code écrirait (hook, `.jsonl`), pas en allongeant l'attente.

## Mise à jour

- Dépôt public : HAICtor lit les Releases sans authentification. Le workflow injecte seulement le nom du dépôt
  (`HaictorUpdateRepository`) dans l'exe.

## Icône

`src\HAICtor\Ressources\HAICtor.ico` se régénère avec `python src\HAICtor\Ressources\make_icon.py` (Pillow).

## Installeur en local (facultatif)

Avec Inno Setup 6.3 ou plus :

```
dotnet publish src/HAICtor/HAICtor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
ISCC.exe /DAppVersion=<numéro de Versions.props> installer\HAICtor.iss
```

X
