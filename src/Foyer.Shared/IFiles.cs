using System.Text.RegularExpressions;

namespace Foyer;

/// <summary>
/// Files a part keeps, such as pictures (ADR-0024), wherever whoever runs Foyer has chosen to. Each part has its own, asked for by its id: <c>[FromKeyedServices("mise")] IFiles</c>. It can't name another's.
/// Only its own rows say which files it has, so a file is put before its row is written, and is left to <see cref="IFilesInUse"/> to be removed. What can't be done just now throws <see cref="FilesAwayException"/>.
/// </summary>
public interface IFiles
{
    /// <summary>False when it hasn't been set up, or not rightly: nothing that needs a file is offered then. It's the same for as long as Foyer runs.</summary>
    bool AreKept { get; }

    /// <summary>Keeps a file in place of any there by that name. It's there whole or not at all.</summary>
    Task PutAsync(string name, Stream content, string type, CancellationToken ct);

    /// <summary>To read once and dispose of; null when there's none by that name.</summary>
    Task<KeptFile?> OpenAsync(string name, CancellationToken ct);

    /// <summary>One that isn't there is no matter.</summary>
    Task RemoveAsync(string name, CancellationToken ct);
}

/// <param name="also">What's to be disposed of with it.</param>
public sealed class KeptFile(Stream content, string type, long size, IDisposable? also = null) : IAsyncDisposable
{
    public Stream Content { get; } = content;
    public string Type { get; } = type;
    public long Size { get; } = size;

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync();
        also?.Dispose();
    }
}

/// <summary>Where files are kept isn't answering, or won't have it. The message is for whoever runs Foyer, and has nothing secret in it.</summary>
public sealed class FilesAwayException(string message) : Exception(message);

/// <summary>What a file may be called: pieces of small letters, digits, hyphens and single dots, a slash between. The same everywhere, so a file can be moved from any store to any other, and never out of its folder.</summary>
public static partial class FileNames
{
    public const int Longest = 200;

    public static bool IsOne(string? name) => name is { Length: > 0 and <= Longest } && Whole().IsMatch(name);

    public static string Check(string? name) => IsOne(name) ? name! : throw new ArgumentException("A file can't be called that.", nameof(name));

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*(\.[a-z0-9-]+)*(/[a-z0-9][a-z0-9-]*(\.[a-z0-9-]+)*)*\z")]
    private static partial Regex Whole();
}
