using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Transcripts;

/// <summary>Image renvoyée par un outil (bloc image d'un résultat, en base64) : capture d'un outil MCP, image lue.</summary>
public sealed record ToolImage(string MediaType, string Data)
{
    /// <summary>Images d'un bloc tool_result ({"type": "image", "source": {"type": "base64", ...}}).</summary>
    internal static IReadOnlyList<ToolImage> Of(JsonElement block) =>
        block.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? content.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object && Text(item, "type") == "image"
                               && item.TryGetProperty("source", out var source) && Text(source, "type") == "base64")
                .Select(item => item.GetProperty("source"))
                .Where(source => Text(source, "data") is { Length: > 0 })
                .Select(source => new ToolImage(Text(source, "media_type") ?? "image/png", Text(source, "data")!))
                .ToList()
            : [];

    public string Extension => MediaType switch
    {
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        _ => ".png",
    };

    public byte[] Bytes() => Convert.FromBase64String(Data);

    /// <summary>Écrit l'image dans <paramref name="directory"/> (créé), sous un nom tiré de son contenu : écrite une seule fois.</summary>
    public string SaveIn(string directory)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(Data)))[..16].ToLowerInvariant();
        var path = Path.Combine(directory, name + Extension);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(path, Bytes());
        }
        return path;
    }
}
