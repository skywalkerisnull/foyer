using System.Runtime.CompilerServices;

namespace Foyer.Host.Files;

/// <summary>What's in a store, without what's in it.</summary>
internal sealed record StoredFile(string Name, long Size);

/// <summary>
/// Somewhere files can be kept (ADR-0024). Each of the four passes the same tests, so that whoever runs Foyer can choose any and move from one to another. A name here starts with its home's folder or its part's id (<see cref="HomeFolders"/>).
/// What goes wrong in a store is said by kind alone: its own words may hold an address, an account or a key.
/// </summary>
internal abstract class FileStore
{
    /// <summary>Why a store may be called for no home: a part's files never are (<see cref="PartFiles"/>).</summary>
    protected const string WholeStore = "whether it answers, whose it is and what's in it are asked for every home at once";

    public abstract string Kind { get; }

    public async Task PutAsync(string name, Stream content, string type, CancellationToken ct)
    {
        FileNames.Check(name);
        await TryAsync<object?>(async () =>
        {
            if (content.CanSeek) await KeepAsync(name, content, type, ct);
            else
            {
                // A store has to know how long it is before it takes any of it.
                await using var whole = Spool();
                await content.CopyToAsync(whole, ct);
                whole.Position = 0;
                await KeepAsync(name, whole, type, ct);
            }

            return null;
        }, ct);
    }

    public Task<KeptFile?> OpenAsync(string name, CancellationToken ct)
    {
        FileNames.Check(name);
        return TryAsync(() => ReadAsync(name, ct), ct);
    }

    public Task RemoveAsync(string name, CancellationToken ct)
    {
        FileNames.Check(name);
        return TryAsync<object?>(async () => { await DropAsync(name, ct); return null; }, ct);
    }

    /// <summary>Every file, or those in one folder. What isn't a file of Foyer's isn't among them.</summary>
    public async IAsyncEnumerable<StoredFile> ListAsync(string? folder, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var files = AllAsync(folder is null ? "" : FileNames.Check(folder) + "/", ct).GetAsyncEnumerator(ct);
        while (await TryAsync(async () => await files.MoveNextAsync(), ct))
            if (FileNames.IsOne(files.Current.Name)) yield return files.Current;
    }

    /// <summary>Whether it answers and could take a file, after making what it needs if it may.</summary>
    public Task CheckAsync(CancellationToken ct) => TryAsync<object?>(async () => { await ReadyAsync(ct); return null; }, ct);

    /// <summary>What a file is held in while its size or its sum isn't known. Gone when it's closed.</summary>
    public static FileStream Spool() => new(Path.Combine(Path.GetTempPath(), "foyer-" + Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    /// <param name="content">Can be sought in, and is read from where it is to its end.</param>
    protected abstract Task KeepAsync(string name, Stream content, string type, CancellationToken ct);
    protected abstract Task<KeptFile?> ReadAsync(string name, CancellationToken ct);
    protected abstract Task DropAsync(string name, CancellationToken ct);
    protected abstract IAsyncEnumerable<StoredFile> AllAsync(string prefix, CancellationToken ct);
    protected abstract Task ReadyAsync(CancellationToken ct);

    /// <summary>What's known of a failure that's safe to say: a code, never a message.</summary>
    protected virtual string Why(Exception e) => e.GetType().Name;

    private async Task<T> TryAsync<T>(Func<Task<T>> act, CancellationToken ct)
    {
        try
        {
            return await act();
        }
        catch (Exception e) when (e is not FilesAwayException && !(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            throw new FilesAwayException($"The store \u201c{Kind}\u201d didn't answer as it should: {Why(e)}.");
        }
    }

    /// <summary>A code from outside, kept to what one looks like.</summary>
    protected static string Code(int status, string? code) => $"{status} {new string([.. (code ?? "").Where(char.IsAsciiLetterOrDigit).Take(60)])}".Trim();
}
