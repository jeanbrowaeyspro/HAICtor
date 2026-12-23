using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Providers.Common;

/// <summary>Mémoire que Claude Code a constituée pour un projet : nom affiché et dossier.</summary>
public sealed record ProjectMemory(string Name, string Folder, int Files);

/// <summary>
/// Reprise de la mémoire de Claude Code dans la mémoire commune : un sous-dossier et une section de l'index par projet.
/// Les fichiers de Claude Code ne sont jamais modifiés, et rien de déjà présent dans la mémoire commune n'est remplacé.
/// </summary>
public sealed partial class CommonMemory(CommonSource source, string projectsRoot)
{
    private const string IndexName = "MEMORY.md";

    private const string Header = "# Memory\n\nShared by all agents. One line per memory, in the section of its project. Memories that hold everywhere go in General.\n\n## General\n";

    private string Index => Path.Combine(source.MemoryDirectory, IndexName);

    /// <summary>Projets qui ont une mémoire, triés par nom.</summary>
    public IReadOnlyList<ProjectMemory> Existing()
    {
        if (!Directory.Exists(projectsRoot))
            return [];
        return Directory.EnumerateDirectories(projectsRoot)
            .Select(project => (Project: project, Memory: Path.Combine(project, "memory")))
            .Where(item => Directory.Exists(item.Memory))
            .Select(item => new ProjectMemory(NameOf(item.Project), item.Memory, Files(item.Memory).Count))
            .Where(memory => memory.Files > 0)
            .OrderBy(memory => memory.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> Files(string folder) => Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories).ToList();

    /// <summary>Nom du dossier de travail lu dans une session du projet, sinon nom du dossier de stockage.</summary>
    private static string NameOf(string project)
    {
        foreach (var session in Directory.EnumerateFiles(project, "*.jsonl").Take(3))
        {
            try
            {
                using var reader = new StreamReader(new FileStream(session, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                for (var i = 0; i < 20 && reader.ReadLine() is { } line; i++)
                {
                    using var document = TryParse(line);
                    if (document?.RootElement is { ValueKind: JsonValueKind.Object } root && Text(root, "cwd") is { Length: > 0 } folder)
                        return Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : folder;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        return Path.GetFileName(project);
    }

    /// <summary>Crée la mémoire commune si elle manque, et y ajoute la mémoire des projets donnés.</summary>
    public void Import(IEnumerable<ProjectMemory> memories)
    {
        Directory.CreateDirectory(source.MemoryDirectory);
        var index = new StringBuilder(File.Exists(Index) ? File.ReadAllText(Index).ReplaceLineEndings("\n").TrimEnd() + "\n" : Header);
        foreach (var memory in memories)
        {
            // Dossier de stockage repris tel quel : deux projets de même nom ne se mélangent pas.
            var folder = Path.GetFileName(Path.GetDirectoryName(memory.Folder)!);
            var target = Path.Combine(source.MemoryDirectory, folder);
            if (Directory.Exists(target))
                continue;
            var listed = "";
            foreach (var file in Files(memory.Folder))
            {
                var relative = Path.GetRelativePath(memory.Folder, file);
                if (relative.Equals(IndexName, StringComparison.OrdinalIgnoreCase))
                {
                    listed = RelativeLink().Replace(File.ReadAllText(file).ReplaceLineEndings("\n"), match => $"]({folder}/{match.Groups[1].Value})");
                    continue;
                }
                var copy = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
            // Les titres de l'index du projet passent sous le sien.
            index.Append($"\n## {memory.Name}\n\n").Append(Title().Replace(listed, "### ").Trim()).Append('\n');
        }
        File.WriteAllText(Index, index.ToString(), new UTF8Encoding(false));
    }

    /// <summary>Lien vers un fichier du même dossier, pas une adresse ni une ancre.</summary>
    [GeneratedRegex(@"\]\((?!#|/|[A-Za-z][A-Za-z0-9+.\-]*:)([^)]+)\)")]
    private static partial Regex RelativeLink();

    [GeneratedRegex(@"^#{1,3} ", RegexOptions.Multiline)]
    private static partial Regex Title();
}
