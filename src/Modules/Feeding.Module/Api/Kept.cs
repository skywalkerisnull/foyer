using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Foyer;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Feeding.Module.Api;

/// <summary>How much is kept, whatever the days.</summary>
internal static class Kept
{
    /// <summary>What each kind of record is called where they're counted.</summary>
    public static readonly IReadOnlyDictionary<System.Type, string> Names = new Dictionary<System.Type, string>
    {
        [typeof(FeedingEntry)] = "Feeds and nappies", [typeof(SleepSession)] = "Sleeps", [typeof(BaseMeasurement)] = "Measurements", [typeof(BabyEvent)] = "Events", [typeof(MedicationDose)] = "Doses",
        [typeof(FoodReaction)] = "Reactions", [typeof(SolidFoodLog)] = "Foods eaten", [typeof(MealLog)] = "Meals eaten", [typeof(FoodPlan)] = "Planned meals", [typeof(Models.Solids.Meal)] = "Meals", [typeof(SolidFood)] = "Foods",
        [typeof(Models.Medications.Medicine)] = "Medicines",
    };

    internal const string Noted = "ClearedOut:";
    /// <summary>A later version may have said more, and then been gone back from.</summary>
    private static readonly Google.Protobuf.JsonParser ReadPast = new(Google.Protobuf.JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    /// <summary>One for each time, and none is ever changed. Saved with what it's about, or not at all.</summary>
    public static async Task NoteAsync(FeedingContext db, PastClearing cleared, CancellationToken ct)
    {
        var at = cleared.Time.ToDateTime();
        db.AppSettings.Add(new() { Key = Noted + at.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture), Value = Google.Protobuf.JsonFormatter.Default.Format(cleared), CreatedAt = at, UpdatedAt = at });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// What the home's own rows take up, in every table of Feeding's that's a home's. Not the size of a table: that's every home's together, and says how much there is of others'. Nor the indexes, which are shared as well.
    /// SQL by hand isn't narrowed by itself, so it names the home.
    /// </summary>
    internal static async Task<long> SizeAsync(FeedingContext db, CancellationToken ct)
    {
        var quoted = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
        var tables = db.Model.GetEntityTypes().Where(t => t.IsKeptApart()).Select(t => t.GetTableName()!).Distinct().Order(StringComparer.Ordinal);
#pragma warning disable EF1002 // The tables' names, from the model. The home is a parameter.
        return await db.Database.SqlQueryRaw<long>($"""SELECT COALESCE(SUM(size), 0)::bigint AS "Value" FROM ({string.Join(" UNION ALL ", tables.Select(t => $"SELECT SUM(pg_column_size(t)) AS size FROM {quoted.DelimitIdentifier(t)} t WHERE t.{HomesApart.Column} = {{0}}"))}) each""", CurrentHome.Id).SingleAsync(ct);
#pragma warning restore EF1002
    }

    public static async Task<GetRecordsKeptResponse> ReadAsync(FeedingContext db, DateTime before, int only, CancellationToken ct)
    {
        var old = (await new Clearing(db, before, only).FindAsync(hold: false, ct)).ToDictionary(k => k.Of);
        DateTime? last = null;
        GetRecordsKeptResponse kept = new()
        {
            DeletedBefore = before.ToTimestamp(), DaysKept = Clearing.Days,
            Kinds =
            {
                await CountAsync<FeedingEntry>(), await CountAsync<SleepSession>(), await CountAsync<BaseMeasurement>(), await CountAsync<BabyEvent>(), await CountAsync<MedicationDose>(), await CountAsync<FoodReaction>(),
                await CountAsync<SolidFoodLog>(), await CountAsync<MealLog>(), await CountAsync<FoodPlan>(), await CountAsync<Models.Solids.Meal>(), await CountAsync<SolidFood>(), await CountAsync<Models.Medications.Medicine>(),
            },
            SizeBytes = await SizeAsync(db, ct),
        };
        kept.Cleared.Add((await db.AppSettings.AsNoTracking().Where(s => s.Key.StartsWith(Noted)).OrderByDescending(s => s.Key).Select(s => s.Value).ToListAsync(ct)).Select(ReadPast.Parse<PastClearing>));
        if (last is { } at) kept.LastWriteTime = at.ToTimestamp();
        return kept;

        async Task<KindKept> CountAsync<T>() where T : class, IRecord
        {
            var all = await db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]).GroupBy(_ => 1).Select(g => new
            {
                Kept = g.Count(r => !r.IsDeleted), Deleted = g.Count(r => r.IsDeleted), Made = g.Max(r => (DateTime?)r.CreatedAt), Changed = g.Max(r => r.UpdatedAt), Gone = g.Max(r => EF.Property<DateTime?>(r, "DeletedAt")),
            }).SingleOrDefaultAsync(ct);
            foreach (var when in (DateTime?[])[all?.Made, all?.Changed, all?.Gone]) if (last is null || when > last) last = when;
            return new() { Name = Names[typeof(T)], Kept = all?.Kept ?? 0, Deleted = all?.Deleted ?? 0, Clearable = old[typeof(T)].Ids.Count, Held = old[typeof(T)].Held };
        }
    }
}
