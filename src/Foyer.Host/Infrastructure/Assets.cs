using System.Collections.Concurrent;
using System.Security.Cryptography;
using Foyer.Host.Parts;
using Microsoft.Extensions.FileProviders;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// The shell's files (<c>/_foyer/</c>) and each part's (<c>/{id}/_assets/</c>), built into their programs. Addresses carry a hash
/// of what's in the file, so a browser keeps one for good and a changed one is another address.
/// </summary>
public sealed class Assets(ModuleSet modules) : IAssets
{
    public const string ShellPath = "/_foyer";

    private readonly ConcurrentDictionary<string, string?> hashes = new(StringComparer.Ordinal);
    private readonly IFileProvider shell = new ManifestEmbeddedFileProvider(typeof(Assets).Assembly, "assets");

    public IEnumerable<(string At, IFileProvider Files)> All =>
        [(ShellPath, shell), .. modules.Here.Where(m => m.Assets is not null).Select(m => ($"/{m.Info.Id}/_assets", m.Assets!))];

    /// <summary>"/_foyer/css/foyer.css" becomes "/_foyer/css/foyer.css?v=3f2a…". One in another container is left as it is, and asked about each time.</summary>
    public string Url(string path) => HashOf(path) is { } hash ? $"{path}?v={hash}" : path;

    /// <summary>Different when the shell's own files are: a page still open then loads the next one whole.</summary>
    public string ShellHash => HashOf($"{ShellPath}/css/foyer.css") + HashOf($"{ShellPath}/js/foyer.js") + HashOf($"{ShellPath}/js/offline.js") + HashOf($"{ShellPath}/js/htmx.min.js");

    /// <summary>The same for a part running here. It's recorded with the part, for whoever draws the page.</summary>
    public string PartHash(ModuleInfo part) => hashes.GetOrAdd(part.Id, _ =>
    {
        if (modules.Here.FirstOrDefault(m => m.Info.Id == part.Id)?.Assets is not { } files) return "";
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(' ', Under("").Order(StringComparer.Ordinal).Select(f => Url($"/{part.Id}/_assets{f}"))))))[..12];

        // All of them: the phone keeps some that no page names.
        IEnumerable<string> Under(string folder) => files.GetDirectoryContents(folder + "/").SelectMany(f => f.IsDirectory ? Under($"{folder}/{f.Name}") : [$"{folder}/{f.Name}"]);
    })!;

    public string CacheControl(HttpRequest request) =>
        request.Path.StartsWithSegments(ShellPath + "/fonts") || (request.Query["v"] is [{ Length: > 0 } asked] && asked == HashOf(request.Path.Value!))
            ? "public, max-age=31536000, immutable"
            : "no-cache";

    /// <summary>What a part of the shell's script is made from.</summary>
    public string Read(string path)
    {
        using var reader = new StreamReader(shell.GetFileInfo(path).CreateReadStream());
        return reader.ReadToEnd();
    }

    private string? HashOf(string path) => hashes.GetOrAdd(path, p =>
    {
        foreach (var (at, files) in All)
        {
            if (!p.StartsWith(at + "/", StringComparison.Ordinal) || files.GetFileInfo(p[at.Length..]) is not { Exists: true } file) continue;
            using var stream = file.CreateReadStream();
            return Convert.ToHexStringLower(SHA256.HashData(stream))[..12];
        }

        return null;
    });
}
