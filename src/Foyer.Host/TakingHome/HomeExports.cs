using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Foyer.Host.Data;
using Foyer.Host.Files;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.TakingHome;

/// <summary>What's in a copy, as a computer reads it.</summary>
/// <param name="NotOpen">Apps whoever asked can't open, by name. Their records are still in Foyer.</param>
/// <param name="NotRunning">Apps this Foyer doesn't run.</param>
/// <param name="Format">Goes up when a copy made before couldn't be read the same way.</param>
internal sealed record ExportPage(int Format, Guid Home, string Name, DateTimeOffset MadeAt, string Foyer, IReadOnlyList<TakenPart> Parts, IReadOnlyList<string> NotOpen, IReadOnlyList<string> NotRunning)
{
    public const string Page = "foyer.json";
}

/// <summary>
/// Makes the copies that were asked for, in the background, one at a time: each part's share (<see cref="PartCopies"/>) into one zip, which is put where files are kept and is gone once its days are up.
/// It's written to disk as it's made, and never held in memory.
/// </summary>
internal sealed class HomeExports(IServiceScopeFactory scopes, PartCopies parts, ModuleSet modules, [FromKeyedServices(ModuleSet.Home)] IFiles files, ISettings settings, BuildId build, TimeProvider clock, ILogger<HomeExports> log)
{
    private const int MostTries = 3;
    private static readonly TimeSpan Taken = TimeSpan.FromMinutes(3);
    private readonly SemaphoreSlim rung = new(0, 1);

    public static string FileOf(Guid export) => $"exports/{export}.zip";

    /// <summary>One was asked for here. Another container finds it at its next look.</summary>
    public void Ring()
    {
        if (rung.CurrentCount == 0) rung.Release();
    }

    public Task<bool> RungAsync(TimeSpan within, CancellationToken ct) => rung.WaitAsync(within, ct);

    public DateTimeOffset GoesAt(HomeExportEntity export) => (export.DoneAt ?? export.AskedAt).AddDays(settings.Get(HomeSettings.ExportKept));

    /// <summary>Makes what was asked for and lets go of what's had its days, for the home this is done in.</summary>
    public async Task RoundAsync(CancellationToken ct)
    {
        foreach (var old in (await InAsync(db => db.Exports.AsNoTracking().Where(e => e.State != HomeExportEntity.Making).ToListAsync(ct))).Where(e => GoesAt(e) <= clock.GetUtcNow())) await RemoveAsync(old.Id, ct);
        while (await TakeAsync(ct) is { } export) await MakeAsync(export, ct);
    }

    /// <summary>The file first: a row without one is found again, and a file without a row isn't.</summary>
    public async Task RemoveAsync(Guid export, CancellationToken ct)
    {
        if (files.AreKept) await files.RemoveAsync(FileOf(export), ct);
        await InAsync(db => db.Exports.Where(e => e.Id == export).ExecuteDeleteAsync(ct));
    }

    private Task<HomeExportEntity?> TakeAsync(CancellationToken ct) => InAsync(async db =>
    {
        var now = clock.GetUtcNow();
        foreach (var one in await db.Exports.AsNoTracking().Where(e => e.State == HomeExportEntity.Making && (e.TakenUntil == null || e.TakenUntil < now)).OrderBy(e => e.AskedAt).ToListAsync(ct))
        {
            // Of two containers one has it.
            if (await db.Exports.Where(e => e.Id == one.Id && e.State == HomeExportEntity.Making && (e.TakenUntil == null || e.TakenUntil < now))
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.TakenUntil, now + Taken).SetProperty(e => e.Tries, e => e.Tries + 1), ct) == 0) continue;
            one.Tries++;
            return one;
        }

        return null;
    });

    private async Task MakeAsync(HomeExportEntity export, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var holding = HoldAsync(export.Id, stop);
        try
        {
            if (export.Tries > MostTries) throw new ExportFailedException("It was begun a few times and Foyer stopped each time before it was done.");
            await using var whole = FileStore.Spool();
            await WriteAsync(export, whole, stop.Token);
            var size = whole.Position;
            whole.Position = 0;
            await files.PutAsync(FileOf(export.Id), whole, "application/zip", stop.Token);
            // One that was let go of meanwhile has no row to say so, and its file goes again.
            if (await InAsync(db => db.Exports.Where(e => e.Id == export.Id && e.State == HomeExportEntity.Making)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.State, HomeExportEntity.Ready).SetProperty(e => e.Size, size).SetProperty(e => e.DoneAt, clock.GetUtcNow()), CancellationToken.None)) == 0)
                await files.RemoveAsync(FileOf(export.Id), CancellationToken.None);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // What was being read is never said: only which kind of thing went wrong.
            log.LogWarning("A copy of the home couldn't be made. {Why}", e is FilesAwayException or ExportFailedException ? e.Message : e.GetType().Name);
            var why = e switch { ExportFailedException => e.Message, FilesAwayException => "The place files are kept didn’t answer.", _ => "Something went wrong as it was being made." };
            await InAsync(db => db.Exports.Where(x => x.Id == export.Id && x.State == HomeExportEntity.Making)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, HomeExportEntity.Failed).SetProperty(x => x.Problem, why).SetProperty(x => x.DoneAt, clock.GetUtcNow()), ct));
        }
        finally
        {
            await stop.CancelAsync();
            await holding;
        }
    }

    /// <summary>Keeps others from beginning it too, for as long as it takes. One that was let go of is stopped.</summary>
    private async Task HoldAsync(Guid export, CancellationTokenSource stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(Taken / 3, clock, stop.Token);
                if (await InAsync(db => db.Exports.Where(e => e.Id == export).ExecuteUpdateAsync(s => s.SetProperty(e => e.TakenUntil, clock.GetUtcNow() + Taken), stop.Token)) == 0) await stop.CancelAsync();
            }
        }
        catch (Exception e)
        {
            // Done, or the database is away, which the making of it finds out for itself.
            if (!stop.IsCancellationRequested) log.LogWarning("Couldn't say that a copy is still being made. {Why}", e.GetType().Name);
        }
    }

    internal async Task WriteAsync(HomeExportEntity export, Stream into, CancellationToken ct)
    {
        List<TakenPart> taken = [];
        await using (var zip = await ZipArchive.CreateAsync(into, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct))
        {
            foreach (var part in (string[])[ModuleSet.Home, .. export.Parts])
            {
                try
                {
                    taken.Add(await AddAsync(zip, part, ct));
                }
                catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException && !ct.IsCancellationRequested)
                {
                    log.LogWarning("{Part} didn't give its share of a copy. {Why}", part, e.GetType().Name);
                    throw new ExportFailedException($"{modules.Known.FirstOrDefault(m => m.Id == part)?.Name ?? "Foyer"} didn’t answer.");
                }
            }

            var name = await InAsync(db => db.Households.Where(h => h.Id == CurrentHome.Id).Select(h => h.Name).SingleAsync(ct));
            var page = new ExportPage(1, CurrentHome.Id, name, clock.GetUtcNow(), build.Value, taken, Without(true), Without(false));
            IReadOnlyList<string> Without(bool installed) => [.. modules.Known.Where(m => !export.Parts.Contains(m.Id) && modules.IsInstalled(m.Id) == installed).Select(m => m.Name)];
            await using (var json = await zip.CreateEntry(ExportPage.Page).OpenAsync(ct)) await JsonSerializer.SerializeAsync(json, page, TakenPart.Plain, ct);
            await using var words = await zip.CreateEntry("README.txt").OpenAsync(ct);
            await words.WriteAsync(Encoding.UTF8.GetBytes(ReadMe(page, id => modules.Known.FirstOrDefault(m => m.Id == id)?.Name ?? "Foyer itself")), ct);
        }
    }

    private async Task<TakenPart> AddAsync(ZipArchive zip, string part, CancellationToken ct)
    {
        await using var copy = await parts.OfAsync(part, ct);
        await using var share = await ZipArchive.CreateAsync(copy, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8, ct);
        TakenPart? about = null;
        foreach (var entry in share.Entries)
        {
            await using var from = await entry.OpenAsync(ct);
            if (entry.FullName == TakenPart.Page)
            {
                about = await JsonSerializer.DeserializeAsync<TakenPart>(from, TakenPart.Plain, ct);
                continue;
            }

            var table = entry.FullName.StartsWith(HomesTables.Tables + "/", StringComparison.Ordinal);
            await using var to = await zip.CreateEntry($"{part}/{entry.FullName}", table ? CompressionLevel.Optimal : CompressionLevel.NoCompression).OpenAsync(ct);
            await from.CopyToAsync(to, ct);
        }

        // It's the last that's written, so a share that stops short hasn't got it.
        return about ?? throw new InvalidDataException("It stopped before its end.");
    }

    /// <summary>What's in it and what isn't, for somebody who has never seen Foyer.</summary>
    internal static string ReadMe(ExportPage page, Func<string, string> nameOf)
    {
        var words = new StringBuilder();
        void Say(string line = "") => words.Append(line).Append("\r\n");
        Say($"{page.Name}: a copy of everything it kept in Foyer");
        Say(string.Create(CultureInfo.InvariantCulture, $"Made {page.MadeAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC."));
        Say();
        Say("You don't need Foyer to read it. Each folder is one app's:");
        Say("  tables/     one file for each kind of record, as JSON: a list with one record on each line.");
        Say("  files/      photos and other files, by the names the records have for them.");
        Say("  documents/  papers that were kept with a record. The record has the file's name.");
        Say("Any text editor opens the JSON files, and most spreadsheets can bring them in. Times are in UTC. Amounts of money are in cents where the name ends in cents.");
        Say("foyer.json says the same as this page, for a computer.");
        Say();
        Say("This has your family's records in it. Keep it somewhere only you can open.");
        foreach (var part in page.Parts)
        {
            Say();
            Say($"{nameOf(part.Part)} ({part.Part}/)");
            foreach (var table in part.Tables.Where(t => t.Rows > 0)) Say(string.Create(CultureInfo.InvariantCulture, $"  {table.Name}: {table.Rows}"));
            if (part.Tables.Where(t => t.Rows == 0).Select(t => t.Name).ToList() is { Count: > 0 } empty) Say($"  Nothing in: {string.Join(", ", empty)}");
            if (part.Files > 0) Say(string.Create(CultureInfo.InvariantCulture, $"  Files: {part.Files}"));
            if (part.Missing.Count > 0) Say($"  Files that couldn't be found: {string.Join(", ", part.Missing)}");
            if (part.KeptBack.Count == 0) continue;
            Say("  Not here:");
            foreach (var why in part.KeptBack.GroupBy(l => l.Why)) Say($"    {string.Join("; ", why.Select(l => l.Columns.Count == 0 ? l.Table : $"{l.Table} ({string.Join(", ", l.Columns)})"))}. {why.Key}");
        }

        if (page.NotOpen.Count > 0)
        {
            Say();
            Say($"Closed to whoever asked for this copy, so not in it: {string.Join(", ", page.NotOpen)}. The records are still in Foyer, and somebody who can open {(page.NotOpen.Count == 1 ? "it" : "them")} can take a copy of their own.");
        }

        if (page.NotRunning.Count > 0)
        {
            Say();
            Say($"Not running in this Foyer, so not in this copy: {string.Join(", ", page.NotRunning)}.");
        }

        return words.ToString();
    }

    private async Task<T> InAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }

    /// <summary>In words for whoever asked for it.</summary>
    private sealed class ExportFailedException(string message) : Exception(message);
}

/// <summary>The front's. To be one of what's due once one loop does that (ADR-0030).</summary>
internal sealed class HomeExportsWatch(HomeExports exports, Homes homes, ILogger<HomeExportsWatch> log) : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(GoOnAsync(stoppingToken), stoppingToken);

    private async Task GoOnAsync(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                using var _ = CurrentHome.Be(homes.One);
                await Telemetry.RoundAsync("home", "copies of the home", () => exports.RoundAsync(ct));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Couldn't see to the copies that were asked for; trying again in a minute. {Why}", e.GetType().Name);
            }

            await exports.RungAsync(Look, ct);
        }
    }
}
