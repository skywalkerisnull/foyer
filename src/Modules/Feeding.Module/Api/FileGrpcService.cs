using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Models.Solids;
using Feeding.Module.Auth;
using Feeding.Services;
using Foyer;
using Google.Api;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NoFeature("Taking records out has everything, whatever is off. Bringing them in looks at what they are.")]
internal sealed class FileGrpcService(Records records, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes, IFeatures features, Ways ways) : FileService.FileServiceBase
{
    public override async Task<HttpBody> GetExport(GetExportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        var (days, zone) = Span.Read(request.First, request.Last, request.TimeZone, problems);
        problems.Unless(request.Kind != FileKind.Unspecified && Enum.IsDefined(request.Kind), "kind", "Choose what to take out.");
        problems.ThrowIfAny();

        await using var db = await contexts.CreateDbContextAsync(ct);
        // One moment of all the tables.
        await using var still = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        if (request.Kind == FileKind.Everything) return File("application/json", await Everything.WriteAsync(db, records.Now, days, MayClear(context), ct));
        var child = ChildNames.OneOfSeveral(await ChildNames.ReadAsync(db, ct));
        if (request.Kind == FileKind.Workbook)
        {
            List<Table> sheets = [];
            foreach (var kind in Tables.Kinds) sheets.Add(await Tables.ReadAsync(db, kind, days, zone, records.Now, child, ct));
            return File(Excel.ContentType, Excel.Write(sheets, days, zone, records.Now, child));
        }

        var table = await Tables.ReadAsync(db, request.Kind, days, zone, records.Now, child, ct);
        return File(Csv.ContentType, Csv.Of(table.Columns, table.Rows.Select(r => r.Select(Table.Say).ToList())));

        static HttpBody File(string type, byte[] data) => new() { ContentType = type, Data = UnsafeByteOperations.UnsafeWrap(data) };
    }

    public override async Task<GetExportCountsResponse> GetExportCounts(GetExportCountsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        var (days, _) = Span.Read(request.First, request.Last, request.TimeZone, problems);
        problems.ThrowIfAny();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var happened = new Happened(db, days, records.Now);
        var reactions = await happened.Reactions.CountAsync(ct);
        return new()
        {
            Entries = await happened.Feeds.CountAsync(ct) + await happened.Measurements.CountAsync(ct) + await happened.Sleeps.CountAsync(ct) + await happened.Events.CountAsync(ct) + await happened.Doses.CountAsync(ct)
                + await happened.Foods.CountAsync(l => l.MealLogId == null, ct) + await happened.Meals.CountAsync(ct) + reactions,
            Reactions = reactions, Foods = await db.SolidFoods.CountAsync(ct), Medicines = await db.Medicines.CountAsync(ct),
        };
    }

    public override async Task<GetRecordsKeptResponse> GetRecordsKept(GetRecordsKeptRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var still = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        // The household's, as what's cleared out is.
        using var all = WhoseRecords.Everyone();
        await WhoseAsync(db, request.OnlyBabyId, ct);
        var kept = await Kept.ReadAsync(db, records.Now - Clearing.Kept, request.OnlyBabyId, ct);
        // Who did it is for those who may do it.
        if (!MayClear(context)) kept.Cleared.Clear();
        return kept;
    }

    private static bool MayClear(ServerCallContext context) => context.GetHttpContext().User is var person && person.IsAdult() && person.May(FeedingPolicies.Clear);

    [Authorize(Policy = FeedingPolicies.Clear)]
    public override async Task<ClearDeletedResponse> ClearDeleted(ClearDeletedRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        // What someone was given stays given when they're no longer an adult.
        if (!context.GetHttpContext().User.IsAdult()) throw new RpcException(new(StatusCode.PermissionDenied, "Only an adult can clear records out."));
        var problems = new Problems();
        problems.Unless(request.Confirm == "DELETE", "confirm", "Type DELETE.");
        problems.Unless(request.DeletedBefore is { } sent && sent.ToDateTime() <= records.Now - Clearing.Kept, "deleted_before", $"Only what was deleted over {Clearing.Days} days ago can be cleared out.");
        problems.ThrowIfAny();
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        // Not while a file is brought in, which looks at what was deleted too.
        await db.TakeTurnAsync("feeding.import", ct);
        // Every child's: a food nobody else's records point to may have been another's.
        using var all = WhoseRecords.Everyone();
        var whose = await WhoseAsync(db, request.OnlyBabyId, ct);
        var answer = new ClearDeletedResponse();
        foreach (var kind in await new Clearing(db, request.DeletedBefore.ToDateTime(), request.OnlyBabyId).FindAsync(hold: true, ct))
            if (await kind.ClearAsync(ct) is > 0 and var cleared) answer.Kinds.Add(new ClearedKind { Name = Kept.Names[kind.Of], Cleared = cleared });
        if (answer.Kinds.Count > 0) await Kept.NoteAsync(db, new() { Time = records.Now.ToTimestamp(), By = LumenGrpcService.Name(context), Kinds = { answer.Kinds }, Whose = whose }, ct);
        await held.CommitAsync(ct);
        if (answer.Kinds.Count > 0) await changes.NotifyDataChanged();
        return answer;
    }

    /// <summary>The name of the only one it's for, or nothing for every child.</summary>
    private static async Task<string> WhoseAsync(FeedingContext db, int only, CancellationToken ct)
    {
        if (only == 0) return "";
        var name = (await ChildNames.ReadAsync(db, ct)).FirstOrDefault(b => b.Id == only).Name;
        var problems = new Problems();
        problems.Unless(name is not null, "only_baby_id", "Choose one of the children.");
        problems.ThrowIfAny();
        return name!;
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<ImportRecordsResponse> ImportRecords(ImportRecordsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        var file = request.File?.Data.ToByteArray() ?? [];
        var (_, zone) = Span.Read("", "", request.TimeZone, problems);
        problems.Unless(file.Length <= ways.Get(FeedingSettings.FileSize), "file", ways.FileTooBig);
        problems.ThrowIfAny();
        var sheets = Sheets(file, ref zone);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var sent = sheets is null ? Everything.Read(file, records.Now, await WhoAsync(db, ct)) : null;
        await using var held = await db.Database.BeginTransactionAsync(ct);
        // One file at a time, so that the same one sent twice finds itself there.
        await db.TakeTurnAsync("feeding.import", ct);
        var answer = new ImportRecordsResponse();
        var (used, off) = (features.Here(), new SortedSet<string>(StringComparer.Ordinal));
        if (sent is not null)
        {
            answer.LeftOut.Add(sent.LeftOut);
            answer.Warnings.Add(sent.Warnings);
            answer.Problems.Add(sent.Problems.Take(MostSaid));
            answer.ProblemCount = sent.Problems.Count;
            // Another milk is a food, known here by its name: its number is the other household's.
            var foods = await Names.ReadAsync(db, ct);
            List<FeedingEntry> visits = [];
            foreach (var feed in sent.Feeds)
            {
                if (feed.OtherMilkFoodId is { } theirs && (feed.OtherMilkFoodId = sent.Milks.TryGetValue(theirs, out var called) ? foods.Food(called)?.Id : null) is null)
                {
                    answer.LeftOut.Add($"which milk one feed was of, as there's no food called {(sent.Milks.GetValueOrDefault(theirs) ?? "that")} here");
                    if (!FeedGrpcService.IsFeed(feed) && !NappyGrpcService.IsNappy(feed)) continue;
                }

                feed.MilkDay = LocalTimes.DayOf(feed.DateTime, zone);
                visits.Add(feed);
            }

            await PutAsync("Feeds and nappies", visits, e => (e.DateTime, e.IsBF, e.IsEBM, e.IsIF, e.OtherMilkFoodId, e.WetNappies is not null, e.DirtyNappies is not null));
            await PutAsync("Measurements", sent.Measurements, m => (m.DateTime, m.MeasurementType));
            await PutAsync("Sleeps", sent.Sleeps, s => s.StartTime);
            await PutAsync("Events", sent.Events, e => (e.OccurredAt, e.Title));
            await SayAsync(sent.Medicines);
        }
        else
        {
            var names = await Names.ReadAsync(db, ct);
            var table = new TableFile(names, zone, records.Now);
            problems.Unless(table.Read(sheets!), "file", NotOurs);
            problems.ThrowIfAny();
            var babies = await ChildNames.ReadAsync(db, ct);
            var mine = babies.Single(b => b.Id == WhoseRecords.Baby).Name;
            var others = table.Children.Where(c => !string.Equals(c, mine, StringComparison.OrdinalIgnoreCase)).ToList();
            problems.Unless(!others.Any(o => babies.Any(b => string.Equals(b.Name, o, StringComparison.OrdinalIgnoreCase))), "file", Everything.AnothersFile);
            problems.ThrowIfAny();
            if (others.Count > 0) table.Warnings.Insert(0, $"This file is about {string.Join(", ", others)}, and nobody here is called that. It would be brought in for {mine}.");
            else if (babies.Count > 1 && !table.EveryRowSays) table.Warnings.Insert(0, $"This file doesn't say whose records these are. They'd be brought in for {mine}.");
            var told = table.Told;
            foreach (var feed in table.Feeds) feed.MilkDay = LocalTimes.DayOf(feed.DateTime, zone);
            await PutAsync("Feeds and nappies", table.Visits, e => (told(e.DateTime), e.IsBF, e.IsEBM, e.IsIF, e.WetNappies is not null, e.DirtyNappies is not null));
            // A feed with a nappy is one record here and a row in each of the tables.
            await PutAsync("Feeds", table.Feeds, e => (told(e.DateTime), e.IsBF, e.IsEBM, e.IsIF, e.OtherMilkFoodId), FeedGrpcService.IsFeed);
            await PutAsync("Nappies", table.Nappies, e => (told(e.DateTime), e.WetNappies is not null, e.DirtyNappies is not null), NappyGrpcService.IsNappy);
            await PutAsync("Measurements", table.Measurements, m => (told(m.DateTime), m.MeasurementType));
            await PutAsync("Sleeps", table.Sleeps, s => told(s.StartTime));
            await PutAsync("Events", table.Events, e => (told(e.OccurredAt), e.Title));
            await PutAsync("Doses", table.Doses, d => (told(d.AdministeredAt), names.MedicineKey(d.MedicineId)));
            // What's missing of a meal that's there already goes back into that one.
            Dictionary<MealLog, int> eaten = [];
            await PutAsync("Solids", table.Solids, l => (l.LogDate, told(l.LoggedAt), names.FoodKey(l.FoodId)), there: (row, was) =>
            {
                if (row.MealLog is { } meal && was.MealLogId is { } id) eaten[meal] = id;
            }, fresh: rows =>
            {
                foreach (var row in rows)
                    if (row.MealLog is { } meal && eaten.TryGetValue(meal, out var id)) (row.MealLog, row.MealLogId) = (null, id);
            });
            await PutAsync("Reactions", table.Reactions, r => (told(r.ObservedAt), r.Description));
            answer.LeftOut.Add(table.LeftOut);
            answer.Warnings.Add(table.Warnings);
            answer.Problems.Add(table.Problems.Take(MostSaid));
            answer.ProblemCount = table.Problems.Count;
        }

        // Said before anyone brings it in, too. What's here already is as it was, off or not.
        if (off.Count > 0)
        {
            problems.Add("file", $"There's something in it that can't be brought in while it's turned off. {string.Join(' ', off.Select(Switches.Says))}");
            problems.ThrowIfAny();
        }

        if (!request.Save) return answer;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Longer or larger than the database keeps, which no file made here or by the old app is.
            problems.Add("file", "Nothing was brought in: something in the file is too long or too large to keep.");
            problems.ThrowIfAny();
        }

        await held.CommitAsync(ct);
        await changes.NotifyDataChanged();
        return answer;

        // Which medicines they have, of those there are here. What's been said here already stays: it may be newer, and a limit is never changed unasked.
        async Task SayAsync(IReadOnlyList<Everything.Had> had)
        {
            if (had.Count == 0) return;
            await db.TakeTurnAsync("feeding.medicines", ct);
            var here = (await db.Medicines.OrderBy(m => m.Id).Select(m => new { m.Id, m.Name }).ToListAsync(ct)).GroupBy(m => MedicineNames.Key(m.Name)).ToDictionary(g => g.Key, g => g.First().Id);
            var said = await db.MedicinesForBabies.Select(f => f.MedicineId).ToHashSetAsync(ct);
            var onlyOne = await MedicineGrpcService.OnlyOneAsync(db, ct);
            var kind = new ImportedKind { Name = "Medicines given" };
            foreach (var (name, row) in had)
            {
                if (!here.TryGetValue(MedicineNames.Key(name), out var id)) answer.LeftOut.Add($"whether {name} is given, as there's no medicine of that name here");
                else if (!said.Add(id)) kind.AlreadyThere++;
                // Left unsaid, so that it isn't offered by limits that aren't theirs.
                else if (onlyOne && (row.IntervalHours is not null || row.MaxDosesPerPeriod is not null || row.Notes is not null)) answer.LeftOut.Add($"whether {name} is given, as it has limits or notes for this child alone: set those as the medicine's own first");
                else
                {
                    db.Add(new Models.Medications.MedicineForBaby { MedicineId = id, Given = row.Given, IntervalHours = row.IntervalHours, MaxDosesPerPeriod = row.MaxDosesPerPeriod, PeriodHours = row.PeriodHours, Notes = row.Notes, CreatedAt = records.Now });
                    kind.Added++;
                }
            }

            if (kind.Added > 0) off.UnionWith(used.Off(Switches.Medicines));
            if (kind.Added + kind.AlreadyThere > 0) answer.Kinds.Add(kind);
        }

        async Task PutAsync<T, TKey>(string name, IReadOnlyList<T> rows, Func<T, TKey> same, Func<T, bool>? among = null, Action<T, T>? there = null, Action<List<T>>? fresh = null) where T : class, IMadeOnce, IOfABaby where TKey : notnull
        {
            if (rows.Count == 0) return;
            var all = (await db.Set<T>().AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).ToListAsync(ct)).Where(among ?? (_ => true)).ToList();
            var baby = WhoseRecords.Baby;
            HashSet<Guid> others;
            using (WhoseRecords.Everyone()) others = [.. await db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]).Where(r => r.ClientId != null && r.BabyId != baby).Select(r => r.ClientId!.Value).ToListAsync(ct)];
            // The file doesn't say whose it is, but these records are here already, and they're another child's.
            problems.Unless(!rows.Any(r => r.ClientId is { } id && others.Contains(id)), "file", Everything.AnothersFile);
            problems.ThrowIfAny();
            // The same record by its number, though its time was corrected since. The rest by what they are: two alike in the file are two, and as many as are missing are brought in.
            var ids = all.Select(r => r.ClientId).OfType<Guid>().ToHashSet();
            var taken = ids.ToHashSet();
            var known = rows.Select(r => r.ClientId).OfType<Guid>().Where(ids.Contains).ToHashSet();
            var left = all.Where(r => r.ClientId is not { } id || !known.Contains(id)).GroupBy(same).ToDictionary(g => g.Key, g => new Queue<T>(g));
            var kind = new ImportedKind { Name = name };
            var added = new List<T>();
            foreach (var row in rows)
            {
                if (row.ClientId is { } number && known.Remove(number))
                {
                    kind.AlreadyThere++;
                    continue;
                }

                if (left.GetValueOrDefault(same(row)) is { Count: > 0 } alike)
                {
                    there?.Invoke(row, alike.Dequeue());
                    kind.AlreadyThere++;
                    continue;
                }

                added.Add(row);
            }

            fresh?.Invoke(added);
            foreach (var row in added)
            {
                // Its own number here, and nothing of the other household's.
                var entry = db.Entry(row);
                (entry.Property(nameof(IRecord.Id)).CurrentValue, entry.Property(nameof(IRecord.UpdatedAt)).CurrentValue, entry.Property("DeletedAt").CurrentValue) = (0, null, null);
                entry.Property(nameof(IRecord.CreatedAt)).CurrentValue = records.Now;
                if (row.ClientId is { } id && !taken.Add(id)) entry.Property(nameof(IMadeOnce.ClientId)).CurrentValue = null;
                db.Add(row);
            }

            kind.Added = added.Count;
            foreach (var row in added) off.UnionWith(used.Off(OfRow(row)));
            answer.Kinds.Add(kind);
        }
    }

    /// <summary>What a record is of. A feed with a nappy is of both, and vitamin D or formula on it too.</summary>
    private static IEnumerable<string> OfRow(object row) => row switch
    {
        FeedingEntry e => new[] { (FeedGrpcService.IsFeed(e), Switches.Feeds), (NappyGrpcService.IsNappy(e), Switches.Nappies), (e.VitaminDAdministered, Switches.VitaminD), (e.IsIF, Switches.Formula) }.Where(o => o.Item1).Select(o => o.Item2),
        SleepSession => [Switches.Sleep], BaseMeasurement => [Switches.Measurements], Models.Events.BabyEvent => [Switches.Events], Models.Medications.MedicationDose => [Switches.Medicines],
        SolidFoodLog or MealLog or FoodReaction => [Switches.Solids],
        _ => throw new ArgumentException($"Say what a {row.GetType().Name} is of.", nameof(row)),
    };

    /// <summary>Whose the records are to be, and which others there are here.</summary>
    private static async Task<Everything.Who> WhoAsync(FeedingContext db, CancellationToken ct)
    {
        var all = await db.Babies.IgnoreQueryFilters([FeedingContext.Deleted]).Select(b => new { b.Id, b.ClientId }).ToListAsync(ct);
        return new(all.Single(b => b.Id == WhoseRecords.Baby).ClientId, [.. all.Where(b => b.Id != WhoseRecords.Baby).Select(b => b.ClientId).OfType<Guid>()], await ChildNames.ReadAsync(db, ct), WhoseRecords.Baby);
    }

    /// <summary>Of the rows that can't be brought in. The rest are counted.</summary>
    private const int MostSaid = 50;
    private const string NotOurs = "This isn't a file of records. Choose one that was taken out here or in the old app.";

    /// <summary>The tables in it, told by its first bytes; null for JSON. A workbook says which time zone it's in.</summary>
    private static IReadOnlyList<Grid>? Sheets(byte[] file, ref TimeZoneInfo zone)
    {
        var start = file.AsSpan(file.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0).TrimStart(" \t\r\n"u8);
        if (start.StartsWith("{"u8) || start.StartsWith("["u8)) return null;
        var problems = new Problems();
        problems.Unless(start.Length > 0, "file", "That file is empty.");
        problems.Unless(file.Length <= TableFile.Most, "file", "That file is over 5 MB. Take out fewer days at a time.");
        // The Excel of before 2007, and any that has a password.
        problems.Unless(!start.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]), "file", "That's an old Excel file, or it has a password. Save it as .xlsx without one, and choose that.");
        problems.ThrowIfAny();
        List<Grid> sheets = [];
        try
        {
            if (start.StartsWith("PK"u8))
            {
                (sheets, var said) = Excel.Read(file);
                if (LocalTimes.TryZone(said, out var its)) zone = its;
            }
            else if (TableFile.Csv(file) is { } table) sheets.Add(table);
            else problems.Add("file", $"That CSV file can't be read: it has over {TableFile.MostRows:N0} rows, or a quotation mark that's never closed.");
        }
        catch (InvalidDataException e)
        {
            problems.Add("file", e.Message);
        }

        problems.Unless(sheets.Sum(s => s.Rows.Count) <= TableFile.MostRows + 20, "file", $"That file has over {TableFile.MostRows:N0} rows. Take out fewer days at a time.");
        problems.ThrowIfAny();
        return sheets;
    }
}
