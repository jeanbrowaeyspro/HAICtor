# HAICtor

Home Artificial Intelligence Cockpit (très rigoureusement organisé) : client Windows de
[Claude Code](https://docs.claude.com/en/docs/claude-code/overview), écrit en C# / WPF (.NET 10).

- Sessions Claude Code dans un terminal intégré et un chat (Markdown, Mermaid, code coloré, images collées).
- Barre latérale en groupes, projets et sessions, tableau de bord, jauges d'usage et statistiques.
- Réponses aux autorisations, aux questions et aux plans depuis l'interface, file de messages, rappels.
- Synchronisation des réglages entre postes par un dépôt GitHub privé.
- Interface en français ou en anglais.

## Installation

Télécharger `HAICtor-Setup-x.y.z.exe` depuis les [Releases](https://github.com/jeanbrowaeyspro/HAICtor/releases)
et le lancer. Installation par utilisateur, sans droits administrateur. Le .NET 10 Desktop Runtime est téléchargé
s'il manque. HAICtor propose ensuite les mises à jour lui-même.

Ancien HAIC (versions 1.x) : l'installeur le désinstalle et reprend ses réglages et ses données.

## Compilation

```
dotnet build HAICtor.sln -c Release
dotnet test HAICtor.sln -c Release
```

Publication d'une version : [RELEASE.md](RELEASE.md). Historique : [CHANGELOG.md](CHANGELOG.md).

## Licence

[MIT](LICENSE)
