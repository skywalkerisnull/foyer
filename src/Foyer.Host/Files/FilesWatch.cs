using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Files;

/// <summary>
/// Looks after the files of the parts that run here (ADR-0024). Every ten minutes while somebody's there: whether the store answers, for the Running Foyer page. Once a day: what the parts' rows name is held against what's there. What's named and isn't
/// there is counted; what's there and isn't named is written down, and removed once it has been for as long as removed files are kept. Neither is done in a store that isn't this Foyer's (<see cref="StoreMark"/>).
/// </summary>
internal sealed class FilesWatch(IServiceProvider services, ChosenStore chosen, StoreMark mark, Homes homes, FirstHome first, ISettings settings, Presence presence, TimeProvider clock, ILogger<FilesWatch> log) : IDueWork
{
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(10), Again = TimeSpan.FromMinutes(1), Between = TimeSpan.FromDays(1);
    private static readonly TimeSpan LookThrough = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (string Store, string Wrong, int Missing, bool Others)> said = [];
    private readonly Dictionary<string, int> missing = [];
    private DateTimeOffset? tidied;

    public const string Job = "files";
    /// <summary>The first that has files: a container has one store for all of its parts'.</summary>
    public string Part { get; } = PartOf(services);
    public string Name => Job;
    public bool OfInstallation => true;
    /// <summary>A store with a great many may have a long list.</summary>
    public TimeSpan Longest => TimeSpan.FromHours(1);

    private static string PartOf(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        return scope.ServiceProvider.GetServices<IFilesInUse>().Select(f => f.Part).Order(StringComparer.Ordinal).First();
    }

    public async Task RunAsync(Moments moments, CancellationToken ct)
    {
        try
        {
            var there = await LookAsync(ct);
            if (there && (tidied is not { } last || clock.GetUtcNow() - last >= Between))
            {
                await TidyAsync(ct);
                tidied = clock.GetUtcNow();
                there = await LookAsync(ct);
            }

            // One that isn't there is waited for, for as long as somebody may be looking.
            if (!presence.IsAway) moments.LookAgainAt(clock.GetUtcNow() + (there ? Look : Again));
            moments.LookAgainAt(tidied + Between);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Couldn't look after the parts' files; trying again in a minute. {Why}", e is FilesAwayException ? e.Message : e.GetType().Name);
            moments.LookAgainAt(clock.GetUtcNow() + Again);
        }
    }

    /// <summary>Whether the store answers and is ours, written down for the front when it's not as it was. True when it is.</summary>
    internal async Task<bool> LookAsync(CancellationToken ct)
    {
        var (wrong, others) = (chosen.Doubt ?? "", false);
        if (chosen.Store is { } store)
        {
            using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limited.CancelAfter(settings.Get(ServerSettings.FilesWait));
            try
            {
                await store.CheckAsync(limited.Token);
                // It answers. A store with no mark yet may have a long list to go through.
                limited.CancelAfter(LookThrough);
                var whose = await mark.LookAsync(limited.Token);
                (wrong, others) = (StoreMark.Words(whose, store.Kind), whose != Whose.Ours);
            }
            catch (FilesAwayException e)
            {
                wrong = e.Message;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                wrong = $"The store \u201c{store.Kind}\u201d took too long.";
            }
        }

        await using var scope = services.CreateAsyncScope();
        foreach (var part in scope.ServiceProvider.GetServices<IFilesInUse>().Select(f => f.Part))
        {
            var now = (chosen.Store?.Kind ?? "", wrong, missing.GetValueOrDefault(part), others);
            if (said.TryGetValue(part, out var before) && before == now) continue;
            await scope.ServiceProvider.GetRequiredService<HomeDbContext>().UpsertAsync(new FilesLookedAtEntity { Part = part, Store = now.Item1, Wrong = now.wrong, Missing = now.Item3, Others = others }, ct);
            said[part] = now;
            if (wrong.Length > 0 && chosen.Store is not null) log.LogWarning("{Part}'s files can't be kept: {Wrong}", part, wrong);
        }

        return wrong.Length == 0;
    }

    internal async Task TidyAsync(CancellationToken ct)
    {
        // The mark is read again each time: the store may have been given to another Foyer since.
        if (chosen.Store is not { } store || await mark.LookAsync(ct) != Whose.Ours) return;
        Dictionary<string, int> notThere = [];
        // A home at a time, each in its own folder.
        foreach (var home in homes.All)
        {
            using var _ = CurrentHome.Be(home);
            await using var scope = services.CreateAsyncScope();
            foreach (var inUse in scope.ServiceProvider.GetServices<IFilesInUse>())
                await Telemetry.RoundAsync(inUse.Part, "look after files", async () =>
                    notThere[inUse.Part] = notThere.GetValueOrDefault(inUse.Part) + await TidyAsync(store, home, inUse, services.GetRequiredKeyedService<IFiles>(inUse.Part), ct));
        }

        foreach (var (part, count) in notThere) missing[part] = count;
    }

    /// <returns>How many its rows name that aren't there.</returns>
    private async Task<int> TidyAsync(FileStore store, Guid home, IFilesInUse inUse, IFiles files, CancellationToken ct)
    {
        // What's named is read first: a file is there before its row, so one that's being added now isn't taken for missing.
        var named = await inUse.NamesAsync(ct);
        var there = new HashSet<string>(StringComparer.Ordinal);
        var own = HomeFolders.Of(home, inUse.Part);
        foreach (var folder in first.Is(home) ? [own, inUse.Part] : (string[])[own])
            await foreach (var file in store.ListAsync(folder, ct)) there.Add(file.Name[(folder.Length + 1)..]);
        var notThere = named.Count(n => !there.Contains(n));

        // One left by a server that stopped between a file and its row, or by a backup that was brought back. From now, however old it is.
        var now = clock.GetUtcNow();
        await inUse.Db.LetFilesGoAsync(there.Where(t => !named.Contains(t)), now, ct);

        var gone = inUse.Db.Set<FileToRemoveEntity>();
        var before = now.AddDays(-settings.Get(ServerSettings.FilesKept));
        foreach (var name in await gone.Where(f => f.Since < before).OrderBy(f => f.Since).Select(f => f.Name).ToListAsync(ct))
        {
            // Its row is held while the file goes, so that whoever puts one by that name again waits, and then does.
            await using var transaction = await inUse.Db.Database.BeginTransactionAsync(ct);
            if (await gone.Where(f => f.Name == name && f.Since < before).ExecuteDeleteAsync(ct) == 0) continue;
            if (!named.Contains(name)) await files.RemoveAsync(name, ct);
            await transaction.CommitAsync(ct);
        }

        return notThere;
    }
}
