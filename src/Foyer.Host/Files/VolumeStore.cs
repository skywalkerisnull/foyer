using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.StaticFiles;

namespace Foyer.Host.Files;

/// <summary>
/// A folder: a Docker volume, as a home server has. A file is written beside the others under a name no file can have, then renamed, so half of one is never seen. Its type is what its name says; one that's anything else has
/// it in a small file beside it.
/// </summary>
internal sealed class VolumeStore(string folder) : FileStore
{
    public const string Name = "volume";
    private const string TypeBeside = "~type", Unfinished = "~unfinished";
    private static readonly FileExtensionContentTypeProvider Types = new();
    private readonly string folder = Path.GetFullPath(folder);

    public override string Kind => Name;

    protected override async Task KeepAsync(string name, Stream content, string type, CancellationToken ct)
    {
        var to = At(name);
        var implied = Implied(name) == type;
        // First, so that a file is never there without the type it's to have.
        if (!implied)
        {
            using var said = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(type));
            await WriteAsync(said, to + TypeBeside, ct);
        }

        await WriteAsync(content, to, ct);
        if (implied) File.Delete(to + TypeBeside);
    }

    protected override async Task<KeptFile?> ReadAsync(string name, CancellationToken ct)
    {
        var at = At(name);
        try
        {
            var type = File.Exists(at + TypeBeside) ? await File.ReadAllTextAsync(at + TypeBeside, ct) : Implied(name);
            var file = new FileStream(at, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return new(file, type, file.Length);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    protected override Task DropAsync(string name, CancellationToken ct)
    {
        var at = At(name);
        try
        {
            File.Delete(at);
            File.Delete(at + TypeBeside);
        }
        catch (DirectoryNotFoundException)
        {
            return Task.CompletedTask;
        }

        // Folders left empty go too, but the outermost: a part's own, or "homes". One that has something in it, or has just been given something, stays.
        for (var up = Path.GetDirectoryName(at)!; Path.GetDirectoryName(up) is { } above && above != folder && up.Length > folder.Length; up = above)
        {
            try
            {
                Directory.Delete(up);
            }
            catch (IOException)
            {
                break;
            }
        }

        return Task.CompletedTask;
    }

    protected override async IAsyncEnumerable<StoredFile> AllAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        var from = new DirectoryInfo(Path.Combine(folder, prefix));
        if (!from.Exists) yield break;
        foreach (var file in from.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            ct.ThrowIfCancellationRequested();
            // Left by a server that stopped in the middle of one.
            if (file.Name.StartsWith(Unfinished, StringComparison.Ordinal))
            {
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) file.Delete();
                continue;
            }

            if (!file.Name.EndsWith(TypeBeside, StringComparison.Ordinal)) yield return new(Path.GetRelativePath(folder, file.FullName).Replace('\\', '/'), file.Length);
        }
    }

    protected override Task ReadyAsync(CancellationToken ct)
    {
        TryOut();
        return Task.CompletedTask;
    }

    /// <summary>Makes the folder if it isn't there, and writes in it: a disk that's read-only shows itself no other way.</summary>
    public void TryOut()
    {
        Directory.CreateDirectory(folder);
        using var _ = new FileStream(Path.Combine(folder, Unfinished + Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    private static string Implied(string name) => Types.TryGetContentType(name, out var type) ? type : "application/octet-stream";

    /// <summary>Its name has been checked, and still nothing is touched outside the folder.</summary>
    private string At(string name) => Path.GetFullPath(Path.Combine(folder, name)) is var at && at.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? at : throw new ArgumentException("That's outside the folder.", nameof(name));

    private static async Task WriteAsync(Stream content, string to, CancellationToken ct)
    {
        var into = Path.GetDirectoryName(to)!;
        for (var tries = 1; ; tries++)
        {
            Directory.CreateDirectory(into);
            var temporary = Path.Combine(into, Unfinished + Path.GetRandomFileName());
            var from = content.Position;
            try
            {
                await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    await content.CopyToAsync(file, ct);
                    file.Flush(flushToDisk: true);
                }

                File.Move(temporary, to, overwrite: true);
                return;
            }
            catch (DirectoryNotFoundException) when (tries < 4)
            {
                // Its folder was empty, and went as another file was removed.
                content.Position = from;
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }
    }
}
