using System.Diagnostics.CodeAnalysis;
using Azure.Storage;
using Azure.Storage.Blobs;
using Foyer.Host.Infrastructure;

namespace Foyer.Host.Files;

/// <summary>The store the server's files name, or what's wrong with what they say. Only they say it (ADR-0024): the wrong one, chosen on a page, would lose every picture from sight.</summary>
internal sealed class ChosenStore
{
    public const string Section = "Files", UsualFolder = "/var/lib/foyer/files", UsualBucket = "foyer";
    private static readonly string[] Kinds = [VolumeStore.Name, S3Store.Name, AzureStore.Name, DatabaseStore.Name];

    public ChosenStore(IConfiguration configuration, IServiceProvider services, ILogger<ChosenStore> log)
    {
        var kind = Read(configuration, "Store") ?? VolumeStore.Name;
        if (TryMake(kind, configuration, services, out var store, out var doubt)) Store = store;
        else log.LogWarning("Files such as photos can't be kept, so none are offered. {Doubt} docs/getting-started.md says how to choose where they go.", Doubt = doubt);
    }

    /// <summary>One that's there already.</summary>
    internal ChosenStore(FileStore store) => Store = store;

    public FileStore? Store { get; }

    /// <summary>Why there's none, by the name of the variable that's wrong and never what's in it.</summary>
    public string? Doubt { get; }

    public static bool TryMake(string kind, IConfiguration configuration, IServiceProvider services, [NotNullWhen(true)] out FileStore? store, [NotNullWhen(false)] out string? doubt)
    {
        (store, doubt) = kind.ToLowerInvariant() switch
        {
            VolumeStore.Name => Volume(Read(configuration, "Folder") ?? UsualFolder),
            S3Store.Name => S3(configuration),
            AzureStore.Name => Azure(configuration),
            DatabaseStore.Name => (new DatabaseStore(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<TimeProvider>()), (string?)null),
            _ => (null, $"{Variable("Store")} isn't one of {string.Join(", ", Kinds)}."),
        };
        return doubt is null;
    }

    private static (FileStore?, string?) Volume(string folder)
    {
        if (!Path.IsPathRooted(folder)) return (null, $"{Variable("Folder")} has to be a whole path.");
        try
        {
            var store = new VolumeStore(folder);
            store.TryOut();
            return (store, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, $"Foyer can't write in the folder for them ({Variable("Folder")}, or {UsualFolder} without it). It needs a volume there that belongs to user 1654.");
        }
    }

    private static (FileStore?, string?) S3(IConfiguration configuration)
    {
        if (Missing(configuration, "Endpoint", "AccessKey", "SecretKey") is { } missing) return (null, missing);
        if (!Uri.TryCreate(Read(configuration, "Endpoint"), UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https")) return (null, $"{Variable("Endpoint")} isn't an address starting with http:// or https://.");
        return (new S3Store(endpoint, Read(configuration, "Bucket") ?? UsualBucket, Read(configuration, "AccessKey")!, Read(configuration, "SecretKey")!, Read(configuration, "Region") ?? S3Store.Usual), null);
    }

    private static (FileStore?, string?) Azure(IConfiguration configuration)
    {
        var container = Read(configuration, "Container") ?? UsualBucket;
        if (Read(configuration, "ConnectionString") is { } whole)
        {
            try
            {
                return (new AzureStore(new BlobContainerClient(whole, container, AzureStore.Options)), null);
            }
            catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
            {
                return (null, $"{Variable("ConnectionString")} isn't a connection string for Azure Blob Storage.");
            }
        }

        if (Missing(configuration, "Account", "AccountKey") is { } missing) return (null, $"{missing} {Variable("ConnectionString")} does instead.");
        if (!Uri.TryCreate(Read(configuration, "Account"), UriKind.Absolute, out var account) || account.Scheme is not ("http" or "https")) return (null, $"{Variable("Account")} isn't an address starting with https://.");
        try
        {
            // Its name is the first piece of its address.
            var at = new BlobUriBuilder(account) { BlobContainerName = container };
            return (new AzureStore(new BlobContainerClient(at.ToUri(), new StorageSharedKeyCredential(at.AccountName, Read(configuration, "AccountKey")), AzureStore.Options)), null);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return (null, $"{Variable("Account")} and {Variable("AccountKey")} aren't an account's address and its key.");
        }
    }

    private static string? Missing(IConfiguration configuration, params string[] keys) =>
        keys.Where(k => Read(configuration, k) is null).Select(Variable).ToList() is { Count: > 0 } none ? $"{string.Join(" and ", none)} {(none.Count == 1 ? "isn't" : "aren't")} set." : null;

    private static string Variable(string key) => $"{Section}__{key}";

    /// <summary>Compose sends a variable that isn't in .env as empty.</summary>
    private static string? Read(IConfiguration configuration, string key) => configuration[$"{Section}:{key}"]?.Trim() is { Length: > 0 } said ? said : null;
}

/// <summary>One part's files, of the home it's asked in: under the home's name and its own id (<see cref="HomeFolders"/>), and never waited for longer than whoever runs Foyer says.</summary>
/// <remarks>
/// A name is looked for in the home's own folder and, for the first home alone, under the part's id, where it was before. For this release a first home's file is still written there, so that the version before
/// finds it; another home's is never anywhere but in its own folder.
/// </remarks>
/// <param name="isOurs">Whether the store is this Foyer's (<see cref="StoreMark"/>). In another's, files are only looked at.</param>
internal sealed class PartFiles(string part, ChosenStore chosen, ISettings settings, Func<CancellationToken, Task<bool>> isOurs, FirstHome first) : IFiles
{
    public bool AreKept => chosen.Store is not null;

    public Task PutAsync(string name, Stream content, string type, CancellationToken ct)
    {
        // Whichever home it is and wherever it goes today, it has to fit in the home's folder.
        FileNames.Check($"{HomeFolders.Of(CurrentHome.Id, part)}/{FileNames.Check(name)}");
        return AskAsync<object?>(name, async (store, places, limited) =>
        {
            await OursAsync(limited);
            await store.PutAsync(places[0], content, type, limited);
            // One by that name anywhere else would be read in place of this one, by this release or the next.
            foreach (var other in places.Skip(1)) await store.RemoveAsync(other, limited);
            return null;
        }, ct);
    }

    public Task<KeptFile?> OpenAsync(string name, CancellationToken ct) => AskAsync(name, async (store, places, limited) =>
    {
        foreach (var place in places)
            if (await store.OpenAsync(place, limited) is { } file) return file;
        return null;
    }, ct);

    public Task RemoveAsync(string name, CancellationToken ct) => AskAsync<object?>(name, async (store, places, limited) =>
    {
        await OursAsync(limited);
        foreach (var place in places) await store.RemoveAsync(place, limited);
        return null;
    }, ct);

    /// <summary>Where this home's file of that name may be, the one that's written first.</summary>
    private List<string> Places(string name)
    {
        var home = CurrentHome.Id;
        var before = $"{part}/{FileNames.Check(name)}";
        var own = $"{HomeFolders.Of(home, part)}/{name}";
        List<string> places = [];
        if (first.Is(home)) places.Add(before);
        // A name too long to be in a home's folder was never put in one.
        if (FileNames.IsOne(own)) places.Add(own);
        return places;
    }

    private async Task OursAsync(CancellationToken ct)
    {
        if (!await isOurs(ct)) throw new FilesAwayException("The store holds files that aren't this Foyer's.");
    }

    private async Task<T> AskAsync<T>(string name, Func<FileStore, List<string>, CancellationToken, Task<T>> ask, CancellationToken ct)
    {
        // A part's files are a home's. Only looking after the whole store is the installation's (FileStore.WholeStore).
        WayOut.Home("files");
        var places = Places(name);
        var store = chosen.Store ?? throw new FilesAwayException("Files aren't kept here.");
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(settings.Get(Home.ServerSettings.FilesWait));
        try
        {
            return await ask(store, places, limited.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FilesAwayException($"The store \u201c{store.Kind}\u201d took too long.");
        }
    }
}
