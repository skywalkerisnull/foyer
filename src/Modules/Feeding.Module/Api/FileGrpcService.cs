using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Module.Auth;
using Feeding.Services;
using Foyer;
using Google.Api;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member)]
internal sealed class FileGrpcService(Records records, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes) : FileService.FileServiceBase
{
    public const int Most = 25 * 1024 * 1024;

    public override async Task<HttpBody> GetExport(GetExportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        var zone = TimeZoneInfo.Utc;
        problems.Unless(request.TimeZone.Length == 0 || LocalTimes.TryZone(request.TimeZone, out zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        problems.Unless(request.Kind != FileKind.Unspecified && Enum.IsDefined(request.Kind), "kind", "Choose what to take out.");
        var (first, last) = (Day(request.First, "first") ?? new(2000, 1, 1), Day(request.Last, "last") ?? new(2200, 1, 1));
        problems.Unless(first <= last, "first", "Start before the end.");
        problems.Unless(request.Kind != FileKind.Everything || request.First.Length + request.Last.Length == 0, "first", "Everything is from the beginning until now.");
        problems.ThrowIfAny();

        await using var db = await contexts.CreateDbContextAsync(ct);
        if (request.Kind == FileKind.Everything)
        {
            // One moment of all the tables.
            await using var still = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            return new() { ContentType = "application/json", Data = UnsafeByteOperations.UnsafeWrap(await Everything.WriteAsync(db, records.Now, ct)) };
        }

        var (from, to) = (LocalTimes.StartOf(first, zone), LocalTimes.StartOf(last.AddDays(1), zone));
        var (columns, rows) = request.Kind switch
        {
            FileKind.Feeds => ((string[])["When", "Breast", "Minutes", "Expressed", "Expressed mL", "Formula", "Formula mL", "Attachment", "Vitamin D", "Notes"],
                (await db.FeedingEntries.AsNoTracking().Where(e => e.DateTime >= from && e.DateTime < to).OrderBy(e => e.DateTime).ThenBy(e => e.Id).ToListAsync(ct)).Where(FeedGrpcService.IsFeed).Select(FeedGrpcService.ToContract)
                .Select(f => (string[])[When(f.Time.ToDateTime()), Yes(f.Breast), f.HasBreastMinutes ? Text(f.BreastMinutes) : "", Yes(f.Ebm), f.HasEbmMl ? Text(f.EbmMl) : f.EbmNote, Yes(f.Formula), f.HasFormulaMl ? Text(f.FormulaMl) : f.FormulaNote, f.Attachment, Yes(f.VitaminD), f.Notes])),
            FileKind.Nappies => ((string[])["When", "Wet", "Dirty", "Bowels", "Colour", "Notes"],
                (await db.FeedingEntries.AsNoTracking().Where(e => e.DateTime >= from && e.DateTime < to).OrderBy(e => e.DateTime).ThenBy(e => e.Id).ToListAsync(ct)).Where(NappyGrpcService.IsNappy)
                .Select(e => (string[])[When(e.DateTime), Text(e.WetNappies), Text(e.DirtyNappies), Text(e.Bowels), e.NappiesColour ?? "", e.ClinicalComments ?? ""])),
            FileKind.Sleeps => ((string[])["Fell asleep", "Woke", "Minutes"],
                (await db.SleepSessions.AsNoTracking().Where(s => s.StartTime >= from && s.StartTime < to).OrderBy(s => s.StartTime).ToListAsync(ct))
                .Select(s => (string[])[When(s.StartTime), s.EndTime is { } end ? When(end) : "", s.EndTime is { } woke ? Text((int)Math.Round((woke - s.StartTime).TotalMinutes)) : ""])),
            FileKind.Solids => ((string[])["Day", "Logged", "Food", "Meal", "Meal of the day", "Notes"],
                (await db.SolidFoodLogs.AsNoTracking().Where(l => l.LogDate >= first && l.LogDate <= last).OrderBy(l => l.LogDate).ThenBy(l => l.LoggedAt).ThenBy(l => l.Id)
                    // A food that has been deleted since was still given.
                    .Select(l => new { l.LogDate, l.LoggedAt, l.MealType, l.Notes, Food = db.SolidFoods.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).First(f => f.Id == l.FoodId), Meal = db.MealLogs.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).Where(m => m.Id == l.MealLogId).Select(m => db.Meals.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).First(x => x.Id == m.MealId).Name).FirstOrDefault() }).ToListAsync(ct))
                .Select(l => (string[])[Date(l.LogDate), When(l.LoggedAt), l.Food.Name, l.Meal ?? "", Text(l.MealType), l.Notes ?? ""])),
            FileKind.Reactions => ((string[])["When", "What was seen", "How bad", "Foods", "Suspected", "Notes"],
                (await db.FoodReactions.AsNoTracking().Where(r => r.ReactionDate >= first && r.ReactionDate <= last).OrderBy(r => r.ReactionDate).ThenBy(r => r.ObservedAt)
                    .Select(r => new { Row = r, Foods = db.FoodReactions.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).Where(x => x.Id == r.Id).SelectMany(x => x.SuspectedFoods).Select(f => f.Name).ToList() }).ToListAsync(ct))
                .Select(r => (string[])[When(r.Row.ObservedAt), r.Row.Description, Text<Feeding.Models.Solids.ReactionSeverity>(r.Row.Severity), string.Join(", ", r.Foods.Order(StringComparer.CurrentCultureIgnoreCase)), r.Row.SuspectedCause ?? "", r.Row.Notes ?? ""])),
            FileKind.Doses => ((string[])["When", "Medicine", "Notes"],
                (await db.MedicationDoses.AsNoTracking().Where(d => d.AdministeredAt >= from && d.AdministeredAt < to).OrderBy(d => d.AdministeredAt)
                    .Select(d => new { d.AdministeredAt, d.Notes, Name = db.Medicines.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).First(m => m.Id == d.MedicineId).Name }).ToListAsync(ct))
                .Select(d => (string[])[When(d.AdministeredAt), d.Name, d.Notes ?? ""])),
            FileKind.Measurements => ((string[])["When", "Weight kg", "Length cm", "Head cm", "Temperature °C", "Notes"],
                (await db.Measurements.AsNoTracking().Where(m => m.DateTime >= from && m.DateTime < to && m.MeasurementType != "Sleep").OrderBy(m => m.DateTime).ThenBy(m => m.Id).ToListAsync(ct)).Select(MeasurementGrpcService.ToContract)
                .Select(m => (string[])[When(m.Time.ToDateTime()), m.HasWeightKg ? Figure(m.WeightKg) : "", m.HasLengthCm ? Figure(m.LengthCm) : "", m.HasHeadCm ? Figure(m.HeadCm) : "", m.HasTemperatureC ? Figure(m.TemperatureC) : "", m.Notes])),
            _ => ((string[])["When", "Kind", "What", "Notes"],
                (await db.Events.AsNoTracking().Where(e => e.OccurredAt >= from && e.OccurredAt < to).OrderBy(e => e.OccurredAt).ToListAsync(ct))
                .Select(e => (string[])[When(e.OccurredAt), e.Category.ToString(), e.Title, e.Notes ?? ""])),
        };
        return new() { ContentType = Csv.ContentType, Data = UnsafeByteOperations.UnsafeWrap(Csv.Of(columns, rows)) };

        DateOnly? Day(string sent, string field)
        {
            if (sent.Length == 0) return null;
            if (DateOnly.TryParseExact(sent, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and <= 2200) return day;
            problems.Add(field, "Enter a date.");
            return null;
        }

        string When(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<ImportRecordsResponse> ImportRecords(ImportRecordsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        problems.Unless((request.File?.Data.Length ?? 0) <= Most, "file", "That file is over 25 MB.");
        problems.ThrowIfAny();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var sent = Everything.Read(request.File?.Data.ToByteArray() ?? [], records.Now, await WhoAsync(db, ct));
        await using var held = await db.Database.BeginTransactionAsync(ct);
        // One file at a time, so that the same one sent twice finds itself there.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('feeding.import'))", ct);
        var answer = new ImportRecordsResponse { LeftOut = { sent.LeftOut } };
        await PutAsync("Feeds and nappies", sent.Feeds, e => (e.DateTime, e.IsBF, e.IsEBM, e.IsIF, e.WetNappies is not null, e.DirtyNappies is not null));
        await PutAsync("Measurements", sent.Measurements, m => (m.DateTime, m.MeasurementType));
        await PutAsync("Sleeps", sent.Sleeps, s => s.StartTime);
        await PutAsync("Events", sent.Events, e => (e.OccurredAt, e.Title));
        if (!request.Save) return answer;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Longer or larger than the database keeps, which nothing Everything made can be.
            problems.Add("file", "Nothing was brought in: something in the file is too long or too large to keep.");
            problems.ThrowIfAny();
        }

        await held.CommitAsync(ct);
        await changes.NotifyDataChanged();
        return answer;

        async Task PutAsync<T, TKey>(string name, IReadOnlyList<T> rows, Func<T, TKey> same) where T : class, IMadeOnce, IOfABaby where TKey : notnull
        {
            if (rows.Count == 0) return;
            var there = await db.Set<T>().AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).ToListAsync(ct);
            var baby = WhoseRecords.Baby;
            HashSet<Guid> others;
            using (WhoseRecords.Everyone()) others = [.. await db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]).Where(r => r.ClientId != null && r.BabyId != baby).Select(r => r.ClientId!.Value).ToListAsync(ct)];
            // The file doesn't say whose it is, but these records are here already, and they're another child's.
            problems.Unless(!rows.Any(r => r.ClientId is { } id && others.Contains(id)), "file", Everything.AnothersFile);
            problems.ThrowIfAny();
            // The same record by its number, though its time was corrected since. The rest by what they are: two alike in the file are two, and as many as are missing are brought in.
            var ids = there.Select(r => r.ClientId).OfType<Guid>().ToHashSet();
            var taken = ids.ToHashSet();
            var known = rows.Select(r => r.ClientId).OfType<Guid>().Where(ids.Contains).ToHashSet();
            var left = there.Where(r => r.ClientId is not { } id || !known.Contains(id)).GroupBy(same).ToDictionary(g => g.Key, g => g.Count());
            var kind = new ImportedKind { Name = name };
            foreach (var row in rows)
            {
                if (row.ClientId is { } number && known.Remove(number))
                {
                    kind.AlreadyThere++;
                    continue;
                }

                if (left.GetValueOrDefault(same(row)) is > 0 and var n)
                {
                    left[same(row)] = n - 1;
                    kind.AlreadyThere++;
                    continue;
                }

                // Its own number here, and nothing of the other household's.
                var entry = db.Entry(row);
                (entry.Property(nameof(IRecord.Id)).CurrentValue, entry.Property(nameof(IRecord.UpdatedAt)).CurrentValue, entry.Property("DeletedAt").CurrentValue) = (0, null, null);
                entry.Property(nameof(IRecord.CreatedAt)).CurrentValue = records.Now;
                if (row.ClientId is { } id && !taken.Add(id)) entry.Property(nameof(IMadeOnce.ClientId)).CurrentValue = null;
                db.Add(row);
                kind.Added++;
            }

            answer.Kinds.Add(kind);
        }
    }

    /// <summary>Whose the records are to be, and which others there are here.</summary>
    private static async Task<Everything.Who> WhoAsync(FeedingContext db, CancellationToken ct)
    {
        var all = await db.Babies.IgnoreQueryFilters([FeedingContext.Deleted]).Select(b => new { b.Id, b.ClientId }).ToListAsync(ct);
        return new(all.Single(b => b.Id == WhoseRecords.Baby).ClientId, [.. all.Where(b => b.Id != WhoseRecords.Baby).Select(b => b.ClientId).OfType<Guid>()]);
    }

    private static string Yes(bool so) => so ? "Yes" : "";
    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Text<T>(T? choice) where T : struct, Enum => choice?.ToString() ?? "";
    private static string Date(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Figure(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
}
