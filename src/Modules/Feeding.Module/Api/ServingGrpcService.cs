using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Solids;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using MealRow = Feeding.Models.Solids.Meal;

namespace Feeding.Module.Api;

/// <summary>What was eaten. A food on its own is one kind of row and a meal another, so an id says which.</summary>
[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Solids)]
internal sealed partial class ServingGrpcService(Records records, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes, IFeatures features, Ways ways, IZones zones) : ServingService.ServingServiceBase
{
    private const string What = "Serving";
    private const int Most = 40;

    public override async Task<ListServingsResponse> ListServings(ListServingsRequest request, ServerCallContext context)
    {
        var (first, last) = Days.Range(request.First, request.Last);
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        return new()
        {
            Servings =
            {
                await ReadAsync(db.SolidFoodLogs.Where(l => l.LogDate >= first && l.LogDate <= last && (request.ShowDeleted || !l.IsDeleted)),
                    db.MealLogs.Where(l => l.LogDate >= first && l.LogDate <= last && (request.ShowDeleted || !l.IsDeleted)), context.CancellationToken, request.WithMilk),
            },
        };
    }

    public override async Task<GetServingResponse> GetServing(GetServingRequest request, ServerCallContext context) => new() { Serving = await OneAsync(request.Id, context.CancellationToken, request.ShowDeleted) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateServingsResponse> CreateServings(CreateServingsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        var id = problems.ClientId(request.ClientId);
        problems.ThrowIfAny();
        IReadOnlyList<AlsoFor.Child> children;
        await using (var db = await contexts.CreateDbContextAsync(ct)) children = await AlsoFor.ReadAsync(db, request.AlsoFor, ct);
        for (var again = true; ; again = false)
        {
            var made = new Dictionary<int, List<Serving>>();
            foreach (var child in children) made[child.Id] = await BeforeAsync(child.Id, id, ct);
            var left = children.Where(c => made[c.Id].Count == 0).ToList();
            try
            {
                if (left.Count > 0)
                    foreach (var (child, servings) in await MakeAsync(request, id, left, left.Count == children.Count, ct)) made[child] = servings;
                return new() { Milk = await MilkAsync(id, ct), Servings = { made[children[0].Id] }, Also = { children.Skip(1).Select(c => new ServingsOfChild { BabyId = c.Id, Servings = { made[c.Id] } }) } };
            }
            catch (DbUpdateException e) when (again && id is not null && e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // The same one arrived twice at once: what the other made is there now.
            }
        }
    }

    /// <summary>Which of the rows made from an id is the feed: more than there can be of foods.</summary>
    private const int MilkRow = 1000;

    private async Task<Feed?> MilkAsync(Guid? id, CancellationToken ct)
    {
        if (id is null) return null;
        var its = (Guid?)Nth(id.Value, MilkRow);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var entry = await db.FeedingEntries.IgnoreQueryFilters([FeedingContext.Deleted]).AsNoTracking().SingleOrDefaultAsync(e => e.ClientId == its, ct);
        return entry is null ? null : (await FeedGrpcService.NamedAsync(db, [FeedGrpcService.ToContract(entry)], ct))[0];
    }

    /// <summary>What this id made for one child the last time it was sent, deleted since or not.</summary>
    private async Task<List<Serving>> BeforeAsync(int baby, Guid? id, CancellationToken ct)
    {
        if (id is null) return [];
        var its = For(id.Value, baby);
        var ids = Enumerable.Range(0, Most).Select(n => (Guid?)Nth(its, n)).ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        using (WhoseRecords.Everyone())
        {
            var problems = new Problems();
            problems.Unless(!await db.SolidFoodLogs.IgnoreQueryFilters([FeedingContext.Deleted]).AnyAsync(l => ids.Contains(l.ClientId) && l.BabyId != baby, ct)
                && !await db.MealLogs.IgnoreQueryFilters([FeedingContext.Deleted]).AnyAsync(l => ids.Contains(l.ClientId) && l.BabyId != baby, ct), "client_id", "That id was used for something else.");
            problems.ThrowIfAny();
        }

        using var whose = WhoseRecords.Of(baby);
        return await ReadAsync(db.SolidFoodLogs.Where(l => ids.Contains(l.ClientId)), db.MealLogs.Where(l => ids.Contains(l.ClientId)), ct);
    }

    /// <summary>The id each child's rows are made from. The child of the request has the one that was sent, as before there could be others.</summary>
    private static Guid For(Guid id, int baby) => baby == WhoseRecords.Baby ? id : Nth(id, -baby);

    /// <param name="children">Those it isn't recorded for yet.</param>
    /// <param name="first">Nothing was made of this id before, so its new foods weren't either.</param>
    private async Task<Dictionary<int, List<Serving>>> MakeAsync(CreateServingsRequest request, Guid? id, IReadOnlyList<AlsoFor.Child> children, bool first, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var problems = new Problems();
        var now = records.Now;
        var at = problems.Time(request.Time, "time", now);
        var zone = problems.Zone(request.TimeZone);
        var notes = problems.Notes(request.Notes, null, 500);
        problems.Unless(Enum.IsDefined(request.MealOfDay), "meal_of_day", "Choose a meal of the day.");

        var (foodIds, mealIds) = (request.FoodIds.Distinct().ToList(), request.MealIds.Distinct().ToList());
        var foods = await db.SolidFoods.Where(f => foodIds.Contains(f.Id)).ToListAsync(ct);
        problems.Unless(foods.Count == foodIds.Count, "food_ids", "Choose from the foods there are.");
        var meals = await db.Meals.Include(m => m.Components).Where(m => mealIds.Contains(m.Id)).ToListAsync(ct);
        problems.Unless(meals.Count == mealIds.Count, "meal_ids", "Choose from the meals there are.");
        problems.Unless(meals.All(m => m.Components.Count > 0), "meal_ids", "There's nothing in that meal.");

        var added = Called(request.NewFoods, problems);
        problems.Unless(foodIds.Count + mealIds.Count + added.Count > 0, "food_ids", "Choose what was eaten.");
        problems.Unless(foodIds.Count + mealIds.Count + added.Count <= Most, "food_ids", $"Choose {Most} or fewer.");
        var milk = await MilkOfAsync(db, request.Milk, at, problems, ct);
        problems.ThrowIfAny();

        var others = children.Where(c => c.Id != WhoseRecords.Baby).ToList();
        AlsoFor.RefusePutAway(others, features);
        await AskAsync(db, others, [.. foodIds, .. meals.SelectMany(m => m.Components).Select(c => c.FoodId)], added, LocalTimes.DayOf(at, zone), request.AlsoIfReacted, ct);

        foreach (var food in await NamedAsync(db, added, first ? id : null, now, ct))
            if (!foods.Contains(food)) foods.Add(food);

        var (date, clock) = (LocalTimes.DayOf(at, zone), LocalTimes.ToLocal(at, zone));
        var meal = request.MealOfDay == MealOfDay.Unspecified ? ways.Meals.At(TimeOnly.FromDateTime(clock)) : request.MealOfDay.ToStored();
        var rows = new Dictionary<int, (List<SolidFoodLog> Foods, List<MealLog> Meals)>();
        // All of it for all of them, or none.
        await using (var held = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (var child in children)
            {
                var (its, n) = (id is { } sent ? For(sent, child.Id) : (Guid?)null, 0);
                using var whose = WhoseRecords.Of(child.Id);
                var given = foods.Select(f => Given(f, Next(), at, date, meal, notes, now)).ToList();
                var had = meals.Select(m => Given(m, Next(), at, date, meal, notes, now)).ToList();
                db.AddRange(given);
                db.AddRange(had);
                if (milk is not null && child.Id == WhoseRecords.Baby)
                {
                    milk.ClientId = id is { } from_ ? Nth(from_, MilkRow) : null;
                    db.Add(milk);
                }

                await db.SaveChangesAsync(ct);
                rows[child.Id] = (given, had);

                Guid? Next() => its is { } from ? Nth(from, n++) : null;
            }

            await held.CommitAsync(ct);
        }

        await changes.NotifyDataChanged();
        var made = new Dictionary<int, List<Serving>>();
        foreach (var (child, (given, had)) in rows)
        {
            using var whose = WhoseRecords.Of(child);
            var (foodRows, mealRows) = (given.Select(l => l.Id).ToList(), had.Select(l => l.Id).ToList());
            made[child] = await ReadAsync(db.SolidFoodLogs.Where(l => foodRows.Contains(l.Id)), db.MealLogs.Where(l => mealRows.Contains(l.Id)), ct);
        }

        return made;
    }

    /// <summary>About the others only: ticking a child's name is quickly done, and what the child of the form ate has been eaten.</summary>
    private static async Task AskAsync(FeedingContext db, IReadOnlyList<AlsoFor.Child> others, IReadOnlyList<int> foods, List<(string Name, bool Allergen)> added, DateOnly day, IEnumerable<string> yes, CancellationToken ct)
    {
        var asked = new List<AlsoFor.Asked>();
        foreach (var child in others)
        {
            using var whose = WhoseRecords.Of(child.Id);
            var book = await FoodBook.OpenAsync(db, day, ct);
            // What's typed may be a food there is, or something new that's called after one.
            var (text, about) = book.Question([.. foods, .. added.SelectMany(a => FoodRules.OnlyNamedIn(a.Name, [], book.All, book.Reacted)).Select(f => f.Id),
                .. added.Select(a => FoodNames.Find(a.Name, book.All)).OfType<SolidFood>().Select(f => f.Id)]);
            asked.Add(new(child, text, about));
        }

        AlsoFor.Ask("food_ids", null, [], asked, yes);
    }

    private static List<(string Name, bool Allergen)> Called(IEnumerable<NewFood> sent, Problems problems)
    {
        var added = sent.Select(f => (Name: f.Name.Trim(), f.Allergen)).Where(f => f.Name.Length > 0).DistinctBy(f => FoodNames.Key(f.Name)).ToList();
        problems.Unless(added.All(f => f.Name.Length <= 200), "new_foods", "Use 200 characters or fewer.");
        return added;
    }

    /// <summary>The food there is of each name, or else a new one, saved along with what it was eaten in.</summary>
    private static async Task<List<SolidFood>> NamedAsync(FeedingContext db, List<(string Name, bool Allergen)> added, Guid? id, DateTime now, CancellationToken ct)
    {
        var foods = new List<SolidFood>();
        if (added.Count == 0) return foods;
        // However it's spelt: another would have none of what's known of the first.
        var known = await db.SolidFoods.OrderBy(f => f.Id).ToListAsync(ct);
        var order = await db.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).MaxAsync(f => (int?)f.SortOrder, ct) ?? 0;
        var n = 0;
        foreach (var (name, allergen) in added)
        {
            if (FoodNames.Find(name, known) is { } same)
            {
                foods.Add(same);
                continue;
            }

            var food = new SolidFood { ClientId = id is { } of ? Nth(of, n++) : null, Name = name, CreatedAt = now, SortOrder = order += 10 };
            if (allergen) food.Classifications.Add(await FoodBook.AllergenAsync(db, now, ct));
            db.Add(food);
            foods.Add(food);
        }

        return foods;
    }

    private static SolidFoodLog Given(SolidFood food, Guid? id, DateTime at, DateOnly date, MealType? meal, string? notes, DateTime now) =>
        new() { ClientId = id, Food = food, LogDate = date, LoggedAt = at, MealType = meal, Notes = notes, CreatedAt = now };

    /// <summary>With what's in the meal now, which is then what was in it that time.</summary>
    private static MealLog Given(MealRow of, Guid? id, DateTime at, DateOnly date, MealType? meal, string? notes, DateTime now) => new()
    {
        ClientId = id, Meal = of, LogDate = date, LoggedAt = at, MealType = meal, Notes = notes, CreatedAt = now,
        ComponentLogs = [.. of.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id).Select(c => new SolidFoodLog { FoodId = c.FoodId, LogDate = date, LoggedAt = at, MealType = meal, Notes = c.Notes, CreatedAt = now })],
    };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateServingResponse> UpdateServing(UpdateServingRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Serving ?? new(), context.CancellationToken);
        if (Parse(sent.Id) is (true, var mealLog))
            await records.UpdateAsync<MealLog>(mealLog, sent.UpdateTime, What, _ => true, async (db, row) =>
            {
                var (at, date, notes) = Read(row.LoggedAt, row.LogDate, row.Notes);
                (row.LoggedAt, row.LogDate, row.Notes, row.MealType) = (at, date, notes, sent.MealOfDay.ToStored());
                await db.Entry(row).Collection(l => l.ComponentLogs).LoadAsync(ct);
                foreach (var part in row.ComponentLogs) (part.LoggedAt, part.LogDate, part.MealType) = (at, date, row.MealType);
            }, ct);
        else
            await records.UpdateAsync<SolidFoodLog>(Parse(sent.Id).Id, sent.UpdateTime, What, Alone, row =>
            {
                var (at, date, notes) = Read(row.LoggedAt, row.LogDate, row.Notes);
                (row.LoggedAt, row.LogDate, row.Notes, row.MealType) = (at, date, notes, sent.MealOfDay.ToStored());
            }, ct);
        return new() { Serving = await OneAsync(sent.Id, ct) };

        (DateTime At, DateOnly Date, string? Notes) Read(DateTime was, DateOnly day, string? words)
        {
            var problems = new Problems();
            var at = problems.Time(sent.Time, "time", records.Now, required: true);
            var zone = problems.Zone(request.TimeZone);
            var notes = problems.Notes(sent.Notes, words, 500);
            problems.Unless(Enum.IsDefined(sent.MealOfDay), "meal_of_day", "Choose a meal of the day.");
            problems.ThrowIfAny();
            // Today's app can tick a past day with the time it is now, so the day follows the time only when that's changed.
            return (at, at == was ? day : LocalTimes.DayOf(at, zone), notes);
        }
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteServingResponse> DeleteServing(DeleteServingRequest request, ServerCallContext context)
    {
        var (ct, now) = (context.CancellationToken, records.Now);
        var (isMeal, id) = Parse(request.Id);
        if (isMeal)
            await records.ChangeAsync<MealLog>(id, What, _ => true, async (db, row) =>
            {
                await db.Entry(row).Collection(l => l.ComponentLogs).LoadAsync(ct);
                (row.IsDeleted, row.DeletedAt) = (true, now);
                foreach (var part in row.ComponentLogs) (part.IsDeleted, part.DeletedAt) = (true, now);
                return true;
            }, ct);
        else
            await records.ChangeAsync<SolidFoodLog>(id, What, Alone, row =>
            {
                (row.IsDeleted, row.DeletedAt) = (true, now);
                return true;
            }, ct);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreServingResponse> RestoreServing(RestoreServingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (isMeal, id) = Parse(request.Id);
        if (isMeal)
            await records.ChangeAsync<MealLog>(id, What, _ => true, async (db, row) =>
            {
                if (!row.IsDeleted) return false;
                // Those that went with it, and not one that was taken out before.
                foreach (var part in await db.SolidFoodLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Where(l => l.MealLogId == id && l.DeletedAt == row.DeletedAt).ToListAsync(ct)) (part.IsDeleted, part.DeletedAt) = (false, null);
                (row.IsDeleted, row.DeletedAt) = (false, null);
                return true;
            }, ct, evenDeleted: true);
        else
            await records.ChangeAsync<SolidFoodLog>(id, What, Alone, row =>
            {
                if (!row.IsDeleted) return false;
                (row.IsDeleted, row.DeletedAt) = (false, null);
                return true;
            }, ct, evenDeleted: true);
        return new() { Serving = await OneAsync(request.Id, ct) };
    }

    private static bool Alone(SolidFoodLog row) => row.MealLogId is null;

    private async Task<Serving> OneAsync(string id, CancellationToken ct, bool evenDeleted = false)
    {
        var (isMeal, row) = Parse(id);
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await ReadAsync(db.SolidFoodLogs.Where(l => !isMeal && l.Id == row && (evenDeleted || !l.IsDeleted)), db.MealLogs.Where(l => isMeal && l.Id == row && (evenDeleted || !l.IsDeleted)), ct)).SingleOrDefault() ?? throw Problems.NotFound(What);
    }

    /// <summary>The feed sent with the food, checked as one sent by itself is. Its vitamin D isn't taken here: that has a turn of its own to wait for.</summary>
    private async Task<FeedingEntry?> MilkOfAsync(FeedingContext db, Feed? feed, DateTime at, Problems problems, CancellationToken ct)
    {
        if (feed is null) return null;
        problems.Unless(features.Here()[Switches.Feeds], "milk", Switches.Says(Switches.Feeds));
        problems.Unless(!feed.VitaminD, "vitamin_d", "Log vitamin D with a feed by itself, or as a medicine.");
        problems.Unless(!feed.HasOtherMilkFoodId || await db.SolidFoods.AnyAsync(f => f.Id == feed.OtherMilkFoodId, ct), "other_milk_food_id", "Choose from the foods there are.");
        var entry = new FeedingEntry { BabyId = WhoseRecords.Baby, DateTime = at, MilkDay = LocalTimes.DayOf(at, zones.Home), CreatedAt = records.Now };
        FeedGrpcService.RefuseOff(features, entry, feed, problems);
        FeedGrpcService.Apply(entry, feed, problems);
        return entry;
    }

    private static (bool IsMeal, int Id) Parse(string id)
    {
        var isMeal = id.StartsWith("meal-", StringComparison.Ordinal);
        return (isMeal || id.StartsWith("food-", StringComparison.Ordinal)) && int.TryParse(id.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var row) ? (isMeal, row) : throw Problems.NotFound(What);
    }

    /// <summary>Each row's own id, made from the one that was sent, so sending it again finds them all.</summary>
    private static Guid Nth(Guid id, int n)
    {
        Span<byte> from = stackalloc byte[20];
        id.TryWriteBytes(from);
        BinaryPrimitives.WriteInt32BigEndian(from[16..], n);
        return new(SHA256.HashData(from).AsSpan(0, 16));
    }

    /// <summary>Whatever is asked for, deleted or not, with the names of foods and meals deleted since.</summary>
    private static async Task<List<Serving>> ReadAsync(IQueryable<SolidFoodLog> foods, IQueryable<MealLog> meals, CancellationToken ct, bool withMilk = false)
    {
        var alone = await foods.IgnoreQueryFilters([FeedingContext.Deleted]).AsNoTracking().Include(l => l.Food).Where(l => l.MealLogId == null && (withMilk || l.OfFeedId == null)).ToListAsync(ct);
        var whole = await meals.IgnoreQueryFilters([FeedingContext.Deleted]).AsNoTracking().Include(l => l.Meal).Include(l => l.ComponentLogs).ThenInclude(c => c.Food).ToListAsync(ct);
        return
        [
            .. alone.Select(l => (l.LogDate, l.LoggedAt, One: new Serving
            {
                Id = $"food-{l.Id}", Time = l.LoggedAt.ToTimestamp(), Date = l.LogDate.ToText(), MealOfDay = l.MealType.ToContract(), Notes = l.Notes ?? "", Name = l.Food.Name,
                Foods = { new ServedFood { FoodId = l.FoodId, Name = l.Food.Name } }, Deleted = l.IsDeleted, UpdateTime = Records.Version(l).ToTimestamp(),
            })).Concat(whole.Select(l => (l.LogDate, l.LoggedAt, One: new Serving
            {
                Id = $"meal-{l.Id}", Time = l.LoggedAt.ToTimestamp(), Date = l.LogDate.ToText(), MealOfDay = l.MealType.ToContract(), Notes = l.Notes ?? "", Name = l.Meal.Name, MealId = l.MealId,
                Foods = { l.ComponentLogs.Where(c => !c.IsDeleted || c.DeletedAt == l.DeletedAt).OrderBy(c => c.Id).Select(c => new ServedFood { FoodId = c.FoodId, Name = c.Food.Name, Amount = c.Notes ?? "" }) },
                Deleted = l.IsDeleted, UpdateTime = Records.Version(l).ToTimestamp(),
            }))).OrderByDescending(l => l.LogDate).ThenByDescending(l => l.LoggedAt).ThenBy(l => l.One.Name, StringComparer.CurrentCultureIgnoreCase).Select(l => l.One),
        ];
    }
}

internal static class Days
{
    private const string Iso = "yyyy-MM-dd";
    private const int Most = 92;

    public static string ToText(this DateOnly day) => day.ToString(Iso, CultureInfo.InvariantCulture);

    public static (DateOnly First, DateOnly Last) Range(string first, string last)
    {
        var problems = new Problems();
        var (from, to) = (problems.Day(first, "first"), problems.Day(last, "last"));
        problems.ThrowIfAny();
        problems.Unless(from <= to, "last", "End on or after the first day.");
        problems.Unless(to.DayNumber - from.DayNumber < Most, "last", $"Ask for {Most} days or fewer.");
        problems.ThrowIfAny();
        return (from, to);
    }

    public static DateOnly Day(this Problems problems, string sent, string field)
    {
        problems.Unless(DateOnly.TryParseExact(sent, Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and < 9999, field, "Send a day as YYYY-MM-DD.");
        return day;
    }

    public static TimeZoneInfo Zone(this Problems problems, string sent)
    {
        problems.Unless(LocalTimes.TryZone(sent, out var zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        return zone;
    }

    public static MealType? ToStored(this MealOfDay meal) => meal switch
    {
        MealOfDay.Breakfast => MealType.Breakfast, MealOfDay.Lunch => MealType.Lunch, MealOfDay.Dinner => MealType.Dinner, MealOfDay.Snack => MealType.Snack, _ => null,
    };

    public static MealOfDay ToContract(this MealType? meal) => meal switch
    {
        MealType.Breakfast => MealOfDay.Breakfast, MealType.Lunch => MealOfDay.Lunch, MealType.Dinner => MealOfDay.Dinner, MealType.Snack => MealOfDay.Snack, _ => MealOfDay.Unspecified,
    };
}
