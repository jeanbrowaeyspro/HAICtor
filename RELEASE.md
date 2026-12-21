# Publier une version de HAICtor

La publication suit le mode commun des applications de Jean (skill `publication-versions`) : numérotation
`X.Y.n` (essai) / `X.Y` (livraison), branches `essai` et `main`, script commun `Publier.ps1` lancé par
`publier.cmd` à la racine, configuré par `publication.json`. Seules les particularités de HAICtor sont données
ici.

- Numéro source unique : `HaictorVersion` dans `Versions.props` (`X.Y.n` pour un essai, `X.Y` ou `X.Y.0` pour une
  livraison, étiquette au même format, la 2.9 a été étiquetée `v2.9`), repris par HAICtor.exe, HAICtor.Relay.exe et
  l'installeur.
- Construction sur le poste : `build\Construire.ps1` (appelé par `publication.json`) publie HAICtor et le relais
  en .NET normal (pas d'AOT : le linker C++ n'est pas installé sur le poste), injecte le dépôt de mise à jour
  (`HAICTOR_UPDATE_REPOSITORY`, lu sur le remote) et compile l'installeur Inno Setup dans `build\publication`.
- Contrôle avant publication : `publier.cmd -Verifier` (contrôles, tests, construction, rien n'est étiqueté,
  poussé ni publié).

## Tests

- Pendant le développement : seulement les classes de tests du sujet traité, par exemple
  `dotnet test tests/HAICtor.Tests -c Release --filter "FullyQualifiedName~SessionManagerTests"`.
- Suite complète (`dotnet test HAICtor.sln -c Release`, 30 s environ) : une seule fois par publication, sur le
  dernier commit, avant l'étiquette. C'est la commande `controles` de `publication.json`. Pas de nouvelle série
  pour le commit de version (`Versions.props` et `CHANGELOG.md` seuls), ni sur un commit déjà passé.
- Un test qui attend un délai réel (relecture des fichiers toutes les 2 s, `PromptAcknowledgeDelay` de 10 s) se
  corrige en écrivant dans le test ce que Claude Code écrirait (hook, `.jsonl`), pas en allongeant l'attente.

## Mise à jour

- Dépôt public : HAICtor lit les Releases sans authentification. La construction injecte seulement le nom du
  dépôt (`HaictorUpdateRepository`) dans l'exe.
- La recherche ne lit qu'une Release : la dernière version normale, ou la dernière publication préversions
  comprises si la case "Inclure les versions d'essai" des Paramètres est cochée (décochée par défaut).

## Icône

`src\HAICtor\Ressources\HAICtor.ico` se régénère avec `python src\HAICtor\Ressources\make_icon.py` (Pillow).

## Installeur en local (facultatif)

`build\Construire.ps1` refait la publication complète. À la main, avec Inno Setup 6.3 ou plus :

```
dotnet publish src/HAICtor/HAICtor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
ISCC.exe /DAppVersion=<numéro de Versions.props> /DSourceDir=publish installer\HAICtor.iss
```
