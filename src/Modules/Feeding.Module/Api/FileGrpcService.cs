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
        var (days, zone) = Span.Read(request.First, request.Last, request.TimeZone, problems);
        problems.Unless(request.Kind != FileKind.Unspecified && Enum.IsDefined(request.Kind), "kind", "Choose what to take out.");
        problems.ThrowIfAny();

        await using var db = await contexts.CreateDbContextAsync(ct);
        // One moment of all the tables.
        await using var still = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        if (request.Kind == FileKind.Everything) return File("application/json", await Everything.WriteAsync(db, records.Now, days, ct));
        if (request.Kind == FileKind.Workbook)
        {
            List<Table> sheets = [];
            foreach (var kind in Tables.Kinds) sheets.Add(await Tables.ReadAsync(db, kind, days, zone, ct));
            return File(Excel.ContentType, Excel.Write(sheets, days, zone, records.Now));
        }

        var table = await Tables.ReadAsync(db, request.Kind, days, zone, ct);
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
        var happened = new Happened(db, days);
        var reactions = await happened.Reactions.CountAsync(ct);
        return new()
        {
            Entries = await happened.Feeds.CountAsync(ct) + await happened.Measurements.CountAsync(ct) + await happened.Sleeps.CountAsync(ct) + await happened.Events.CountAsync(ct) + await happened.Doses.CountAsync(ct)
                + await happened.Foods.CountAsync(l => l.MealLogId == null, ct) + await happened.Meals.CountAsync(ct) + reactions,
            Reactions = reactions, Foods = await db.SolidFoods.CountAsync(ct), Medicines = await db.Medicines.CountAsync(ct),
        };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<ImportRecordsResponse> ImportRecords(ImportRecordsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        problems.Unless((request.File?.Data.Length ?? 0) <= Most, "file", "That file is over 25 MB.");
        problems.ThrowIfAny();
        var sent = Everything.Read(request.File?.Data.ToByteArray() ?? [], records.Now);
        await using var db = await contexts.CreateDbContextAsync(ct);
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

        async Task PutAsync<T, TKey>(string name, IReadOnlyList<T> rows, Func<T, TKey> same) where T : class, IMadeOnce where TKey : notnull
        {
            if (rows.Count == 0) return;
            var there = (await db.Set<T>().AsNoTracking().IgnoreQueryFilters().ToListAsync(ct));
            // The same record by its number, though its time was corrected since. The rest by what they are: two alike in the file are two, and as many as are missing are brought in.
            var ids = there.Select(r => r.ClientId).OfType<Guid>().ToHashSet();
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
                if (row.ClientId is { } id && !ids.Add(id)) entry.Property(nameof(IMadeOnce.ClientId)).CurrentValue = null;
                db.Add(row);
                kind.Added++;
            }

            answer.Kinds.Add(kind);
        }
    }
}
