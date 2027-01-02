using System.Diagnostics.CodeAnalysis;
using Azure.Storage;
using Azure.Storage.Blobs;

namespace Foyer.Host.Files;

/// <summary>The store the server's files name, or what's wrong with what they say. Only they say it (ADR-0024): the wrong one, chosen on a page, would lose every picture from sight.</summary>
internal sealed class ChosenStore
{
    public const string Section = "Files", UsualFolder = "/var/lib/foyer/files", UsualBucket = "foyer";
    private static readonly string[] Kinds = [VolumeStore.Name, S3Store.Name, AzureStore.Name, DatabaseStore.Name];

    public ChosenStore(IConfiguration configuration, IServiceProvider services, ILogger<ChosenStore> log)
    {
        var kind = new Said(configuration, Section, UsualFolder, UsualBucket).Read("Store") ?? VolumeStore.Name;
        if (TryMake(kind, configuration, services, out var store, out var doubt)) Store = store;
        else log.LogWarning("Files such as photos can't be kept, so none are offered. {Doubt} docs/getting-started.md says how to choose where they go.", Doubt = doubt);
    }

    /// <summary>One that's there already.</summary>
    internal ChosenStore(FileStore store) => Store = store;

    public FileStore? Store { get; }

    /// <summary>Why there's none, by the name of the variable that's wrong and never what's in it.</summary>
    public string? Doubt { get; }

    public static bool TryMake(string kind, IConfiguration configuration, IServiceProvider services, [NotNullWhen(true)] out FileStore? store, [NotNullWhen(false)] out string? doubt) =>
        TryMake(new(configuration, Section, UsualFolder, UsualBucket), kind, services, out store, out doubt);

    /// <summary>For another place that's said the same way, in a section of its own.</summary>
    internal static bool TryMake(Said said, string kind, IServiceProvider services, [NotNullWhen(true)] out FileStore? store, [NotNullWhen(false)] out string? doubt)
    {
        (store, doubt) = kind.ToLowerInvariant() switch
        {
            VolumeStore.Name => Volume(said),
            S3Store.Name => S3(said),
            AzureStore.Name => Azure(said),
            DatabaseStore.Name => (new DatabaseStore(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<TimeProvider>()), (string?)null),
            _ => (null, $"{said.Variable("Store")} isn't one of {string.Join(", ", Kinds)}."),
        };
        return doubt is null;
    }

    private static (FileStore?, string?) Volume(Said said)
    {
        var folder = said.Read("Folder") ?? said.UsualFolder;
        if (!Path.IsPathRooted(folder)) return (null, $"{said.Variable("Folder")} has to be a whole path.");
        try
        {
            var store = new VolumeStore(folder);
            store.TryOut();
            return (store, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, $"Foyer can't write in the folder for them ({said.Variable("Folder")}, or {said.UsualFolder} without it). It needs a volume there that belongs to user 1654.");
        }
    }

    private static (FileStore?, string?) S3(Said said)
    {
        if (Missing(said, "Endpoint", "AccessKey", "SecretKey") is { } missing) return (null, missing);
        if (!Uri.TryCreate(said.Read("Endpoint"), UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https")) return (null, $"{said.Variable("Endpoint")} isn't an address starting with http:// or https://.");
        return (new S3Store(endpoint, said.Read("Bucket") ?? said.UsualBucket, said.Read("AccessKey")!, said.Read("SecretKey")!, said.Read("Region") ?? S3Store.Usual), null);
    }

    private static (FileStore?, string?) Azure(Said said)
    {
        var container = said.Read("Container") ?? said.UsualBucket;
        if (said.Read("ConnectionString") is { } whole)
        {
            try
            {
                return (new AzureStore(new BlobContainerClient(whole, container, AzureStore.Options)), null);
            }
            catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
            {
                return (null, $"{said.Variable("ConnectionString")} isn't a connection string for Azure Blob Storage.");
            }
        }

        if (Missing(said, "Account", "AccountKey") is { } missing) return (null, $"{missing} {said.Variable("ConnectionString")} does instead.");
        if (!Uri.TryCreate(said.Read("Account"), UriKind.Absolute, out var account) || account.Scheme is not ("http" or "https")) return (null, $"{said.Variable("Account")} isn't an address starting with https://.");
        try
        {
            // Its name is the first piece of its address.
            var at = new BlobUriBuilder(account) { BlobContainerName = container };
            return (new AzureStore(new BlobContainerClient(at.ToUri(), new StorageSharedKeyCredential(at.AccountName, said.Read("AccountKey")), AzureStore.Options)), null);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return (null, $"{said.Variable("Account")} and {said.Variable("AccountKey")} aren't an account's address and its key.");
        }
    }

    private static string? Missing(Said said, params string[] keys) =>
        keys.Where(k => said.Read(k) is null).Select(said.Variable).ToList() is { Count: > 0 } none ? $"{string.Join(" and ", none)} {(none.Count == 1 ? "isn't" : "aren't")} set." : null;

    /// <summary>Where what's said of a place is found, and what it is when nothing is.</summary>
    internal sealed record Said(IConfiguration Configuration, string Section, string UsualFolder, string UsualBucket)
    {
        public string Variable(string key) => $"{Section}__{key}";

        /// <summary>Compose sends a variable that isn't in .env as empty.</summary>
        public string? Read(string key) => Configuration[$"{Section}:{key}"]?.Trim() is { Length: > 0 } said ? said : null;
    }
}

/// <summary>One part's files: under its own id, and never waited for longer than whoever runs Foyer says.</summary>
/// <param name="isOurs">Whether the store is this Foyer's (<see cref="StoreMark"/>). In another's, files are only looked at.</param>
/// <param name="longest">In place of what whoever runs Foyer says, for what nobody is waiting for and may be large.</param>
internal sealed class PartFiles(string part, ChosenStore chosen, ISettings settings, Func<CancellationToken, Task<bool>> isOurs, TimeSpan? longest = null) : IFiles
{
    public bool AreKept => chosen.Store is not null;

    public Task PutAsync(string name, Stream content, string type, CancellationToken ct) => AskAsync<object?>(name, async (store, at, limited) => { await OursAsync(limited); await store.PutAsync(at, content, type, limited); return null; }, ct);
    public Task<KeptFile?> OpenAsync(string name, CancellationToken ct) => AskAsync(name, (store, at, limited) => store.OpenAsync(at, limited), ct);
    public Task RemoveAsync(string name, CancellationToken ct) => AskAsync<object?>(name, async (store, at, limited) => { await OursAsync(limited); await store.RemoveAsync(at, limited); return null; }, ct);

    private async Task OursAsync(CancellationToken ct)
    {
        if (!await isOurs(ct)) throw new FilesAwayException("The store holds files that aren't this Foyer's.");
    }

    private async Task<T> AskAsync<T>(string name, Func<FileStore, string, CancellationToken, Task<T>> ask, CancellationToken ct)
    {
        var at = $"{part}/{FileNames.Check(name)}";
        var store = chosen.Store ?? throw new FilesAwayException("Files aren't kept here.");
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(longest ?? settings.Get(Home.ServerSettings.FilesWait));
        try
        {
            return await ask(store, at, limited.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FilesAwayException($"The store \u201c{store.Kind}\u201d took too long.");
        }
    }
}
