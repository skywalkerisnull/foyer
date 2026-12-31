using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Models;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Feeds)]
internal sealed class FeedGrpcService(Records records, FeedingService feeds, Turns turns, MedicationService medicines, IFeatures features, IDbContextFactory<FeedingContext> contexts, IZones zones, FoodBook book) : FeedService.FeedServiceBase
{
    private const string What = "Feed";
    private const string TooSoon = "It's too soon for vitamin D, or more than the most.";

    public override async Task<ListFeedsResponse> ListFeeds(ListFeedsRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        problems.Unless(request.Latest >= 0, "latest", "Use 1 or more, or 0 for all.");
        problems.ThrowIfAny();
        var (from, to) = request.Latest > 0 ? (request.From?.ToDateTime() ?? DateTime.UnixEpoch, request.To?.ToDateTime() ?? DateTime.MaxValue.ToUniversalTime()) : problems.Range(request.From, request.To, records.Now);
        var rows = await records.ListAsync<FeedingEntry>(e => (e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null) && e.DateTime >= from && e.DateTime < to, e => e.DateTime, request.ShowDeleted, context.CancellationToken, request.Latest > 0 ? request.Latest : int.MaxValue);
        return new() { Feeds = { await NamedAsync(context.CancellationToken, [.. rows.Select(ToContract)]) } };
    }

    public override async Task<GetFeedResponse> GetFeed(GetFeedRequest request, ServerCallContext context) =>
        new() { Feed = await OneAsync(await records.GetAsync<FeedingEntry>(request.Id, What, IsFeed, context.CancellationToken, request.ShowDeleted), context.CancellationToken) };

    private async Task<Feed> OneAsync(FeedingEntry entry, CancellationToken ct) => (await NamedAsync(ct, ToContract(entry)))[0];

    private async Task<Feed[]> NamedAsync(CancellationToken ct, params Feed[] feeds)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await NamedAsync(db, feeds, ct);
    }

    /// <summary>With what each other milk is called.</summary>
    internal static async Task<Feed[]> NamedAsync(FeedingContext db, Feed[] feeds, CancellationToken ct)
    {
        var ids = feeds.Where(f => f.HasOtherMilkFoodId).Select(f => f.OtherMilkFoodId).Distinct().ToList();
        if (ids.Count == 0) return feeds;
        var names = await db.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        foreach (var feed in feeds.Where(f => f.HasOtherMilkFoodId)) feed.OtherMilk = names.GetValueOrDefault(feed.OtherMilkFoodId, "");
        return feeds;
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateFeedResponse> CreateFeed(CreateFeedRequest request, ServerCallContext context)
    {
        var feed = request.Feed ?? new();
        var problems = new Problems();
        var entry = new FeedingEntry { ClientId = problems.ClientId(feed.ClientId), DateTime = problems.Time(feed.Time, "time", records.Now) };
        // Which milk has to be a food there is. Asked first, and said only if this one is new.
        var thereIs = await FoodThereAsync(feed, context.CancellationToken);
        Apply(entry, feed, problems);
        entry.MilkDay = LocalTimes.DayOf(entry.DateTime, zones.Home);
        // Vitamin D is a dose too, and takes its turn with them.
        return new() { Feed = await OneAsync(feed.VitaminD ? await turns.TakeAsync("doses", MakeAsync, context.CancellationToken) : await MakeAsync(), context.CancellationToken) };

        Task<FeedingEntry> MakeAsync() => records.MakeOnceAsync(entry.ClientId, What, IsFeed, async () =>
        {
            // Checked only if it's new, as one sent again was recorded before this was turned off.
            // One sent later is taken as it was, though which milks are offered was changed since. Formula and vitamin D are as they were.
            RefuseOff(features, new(), feed, problems, later: request.LoggedTime is not null);
            problems.Unless(thereIs, "other_milk_food_id", "Choose from the foods there are.");
            problems.Unless(!request.OnlyIfDue || !feed.VitaminD || await medicines.GetVitaminDClashAsync(entry.DateTime) is null, "only_if_due", TooSoon);
            problems.ThrowIfAny();
            return await feeds.CreateEntryAsync(entry, logged: request.LoggedTime?.ToDateTime());
        }, context.CancellationToken);
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateFeedResponse> UpdateFeed(UpdateFeedRequest request, ServerCallContext context)
    {
        var feed = request.Feed ?? new();
        var thereIs = await FoodThereAsync(feed, context.CancellationToken);
        return new() { Feed = await OneAsync(feed.VitaminD ? await turns.TakeAsync("doses", ChangeAsync, context.CancellationToken) : await ChangeAsync(), context.CancellationToken) };

        async Task<FeedingEntry> ChangeAsync()
        {
            if (request.OnlyIfDue && feed.VitaminD) await DueAsync(medicines, await records.GetAsync<FeedingEntry>(feed.Id, What, IsFeed, context.CancellationToken), feed.Time);
            return await records.UpdateAsync<FeedingEntry>(feed.Id, feed.UpdateTime, What, IsFeed, entry =>
            {
                var problems = new Problems();
                entry.DateTime = problems.Time(feed.Time, "time", records.Now, required: true);
                RefuseOff(features, entry, feed, problems);
                problems.Unless(thereIs || feed.OtherMilkFoodId == entry.OtherMilkFoodId, "other_milk_food_id", "Choose from the foods there are.");
                Apply(entry, feed, problems);
                entry.MilkDay = LocalTimes.DayOf(entry.DateTime, zones.Home);
            }, context.CancellationToken);
        }
    }

    /// <summary>Whether vitamin D would be all right then, if it's only now ticked, or moves. What isn't changed isn't asked about again.</summary>
    internal static async Task DueAsync(MedicationService medicines, FeedingEntry was, Google.Protobuf.WellKnownTypes.Timestamp? time)
    {
        var at = time?.ToDateTime() ?? was.DateTime;
        if (was.VitaminDAdministered && at == was.DateTime) return;
        var problems = new Problems();
        problems.Unless(await medicines.GetVitaminDClashAsync(at, was.Id) is null, "only_if_due", TooSoon);
        problems.ThrowIfAny();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteFeedResponse> DeleteFeed(DeleteFeedRequest request, ServerCallContext context)
    {
        await records.GetAsync<FeedingEntry>(request.Id, What, IsFeed, context.CancellationToken);
        await feeds.SoftDeleteEntryAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreFeedResponse> RestoreFeed(RestoreFeedRequest request, ServerCallContext context)
    {
        await records.GetAsync<FeedingEntry>(request.Id, What, IsFeed, context.CancellationToken, evenDeleted: true);
        await feeds.RestoreEntryAsync(request.Id);
        return new() { Feed = await OneAsync(await records.GetAsync<FeedingEntry>(request.Id, What, IsFeed, context.CancellationToken), context.CancellationToken) };
    }

    /// <summary>What's turned off can't be added to a feed. What's on it already stays as it is, or can be taken off.</summary>
    internal static void RefuseOff(IFeatures features, FeedingEntry was, Feed feed, Problems problems, bool later = false)
    {
        var used = features.Here();
        var offered = Milks.Offered(used);
        foreach (var (asked, had, milk, of) in ((bool, bool, string, string)[])[(feed.Breast, was.IsBF, Milks.Breast, Switches.Breast), (feed.Ebm, was.IsEBM, Milks.Expressed, Switches.Expressed), (feed.HasOtherMilkFoodId, was.OtherMilkFoodId != null, Milks.Other, Switches.OtherMilk)])
            problems.Unless(later || !asked || had || offered.Contains(milk), "breast", Switches.Says(of));
        problems.Unless(used[Switches.VitaminD] || !feed.VitaminD || was.VitaminDAdministered, "vitamin_d", Switches.Says(Switches.VitaminD));
        problems.Unless(used[Switches.Formula] || !feed.Formula || was.IsIF, "breast", Switches.Says(Switches.Formula));
    }

    public static bool IsFeed(FeedingEntry e) => e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null;

    public override async Task<ListMilksResponse> ListMilks(ListMilksRequest request, ServerCallContext context)
    {
        var (ct, today) = (context.CancellationToken, LocalTimes.DayOf(records.Now, zones.Home));
        await using var db = await contexts.CreateDbContextAsync(ct);
        var baby = await db.Babies.AsNoTracking().SingleOrDefaultAsync(b => b.Id == WhoseRecords.Baby, ct);
        var usual = baby?.UsualMilkFoodId;
        // Everything with milk for a word in its name, and the one chosen for this child whatever it's called.
        var foods = (await db.SolidFoods.AsNoTracking().Select(f => new { f.Id, f.Name }).ToListAsync(ct))
            .Where(f => f.Id == usual || f.Name.Split(' ').Contains("milk", StringComparer.OrdinalIgnoreCase)).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var page = features.Here()[Switches.Solids] ? await book.OpenAsync(today, ct) : null;
        var answer = new ListMilksResponse
        {
            Milks = { foods.Select(f => new Milk { FoodId = f.Id, Name = f.Name, Warning = Warning(page, f.Id) }) },
            UnderOne = baby?.BirthDate is { } born && born.AddYears(1) > today,
        };
        answer.UsualFoodId = foods.FirstOrDefault(f => f.Id == usual)?.Id ?? foods.FirstOrDefault(f => CowsMilk(f.Name))?.Id ?? foods.FirstOrDefault()?.Id ?? 0;
        return answer;

        static string Warning(FoodBook.Page? page, int id)
        {
            if (page?.Find(id) is not { } food) return "";
            var said = page.ToContract(food);
            return said.State == Feeding.Contracts.V1.FoodState.Reacted ? "reaction recorded" : said.NamedReacted ? "named like something reacted to" : said.WithinReacted ? "could be what a reaction was to" : "";
        }
    }

    internal static bool CowsMilk(string name) => name.Trim().Replace('\u2019', '\'').Equals("Cow's Milk", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> FoodThereAsync(Feed feed, CancellationToken ct)
    {
        if (!feed.HasOtherMilkFoodId) return true;
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.SolidFoods.AnyAsync(f => f.Id == feed.OtherMilkFoodId, ct);
    }

    /// <summary>Checks and copies a feed's side of an entry. Something already on record is let through as it is.</summary>
    internal static void Apply(FeedingEntry entry, Feed feed, Problems problems)
    {
        problems.Unless(feed.Breast || feed.Ebm || feed.Formula || feed.HasOtherMilkFoodId, "breast", "Choose breast, expressed milk or formula, or another milk.");
        problems.Unless(!feed.HasOtherMilkMl || feed.HasOtherMilkFoodId, "other_milk_ml", "Choose which milk to give it an amount.");
        problems.Unless(!feed.HasOtherMilkMl || feed.OtherMilkMl is >= 1 and <= 1000, "other_milk_ml", "Use 1 to 1000 mL.");
        problems.Unless(!feed.HasBreastMinutes || feed.Breast, "breast_minutes", "Minutes are for a breastfeed.");
        problems.Unless(!feed.HasBreastMinutes || feed.BreastMinutes is >= 0 and <= 600 || feed.BreastMinutes == entry.BFDurationMinutes, "breast_minutes", "Use 0 to 600 minutes.");
        var attachment = feed.Attachment.Trim();
        problems.Unless(attachment.Length == 0 || attachment is "A" or "B" or "C" or "D" or "E" || attachment == entry.SuckingCode, "attachment", "Choose A, B, C, D or E.");
        problems.Unless(attachment.Length == 0 || feed.Breast, "attachment", "Attachment is for a breastfeed.");
        var ebm = Amount(feed.Ebm, feed.HasEbmMl ? feed.EbmMl : null, entry.AmountEBM, "ebm_ml", "expressed milk", problems);
        var formula = Amount(feed.Formula, feed.HasFormulaMl ? feed.FormulaMl : null, entry.AmountFormula, "formula_ml", "formula", problems);
        var notes = problems.Notes(feed.Notes, entry.ClinicalComments, 4000);
        problems.ThrowIfAny();

        (entry.IsBF, entry.IsEBM, entry.IsIF) = (feed.Breast, feed.Ebm, feed.Formula);
        entry.BFDurationMinutes = feed.HasBreastMinutes ? feed.BreastMinutes : null;
        entry.SuckingCode = attachment.Length == 0 ? null : attachment;
        (entry.AmountEBM, entry.AmountFormula) = (ebm, formula);
        entry.VitaminDAdministered = feed.VitaminD;
        entry.OtherMilkFoodId = feed.HasOtherMilkFoodId ? feed.OtherMilkFoodId : null;
        entry.OtherMilkMl = feed.HasOtherMilkMl ? feed.OtherMilkMl : null;
        entry.ClinicalComments = notes;
    }

    private static string? Amount(bool given, int? ml, string? was, string field, string of, Problems problems)
    {
        var before = Amounts.Read(was);
        problems.Unless(ml is null || given, field, $"Choose {of} to give it an amount.");
        problems.Unless(ml is null or (>= 1 and <= 1000) || ml == before.Ml, field, "Use 1 to 1000 mL.");
        if (!given) return null;
        if (ml is null) return before.Note.Length > 0 ? was : null;
        return ml == before.Ml ? was : ml.Value.ToString(CultureInfo.InvariantCulture);
    }

    public static Feed ToContract(FeedingEntry e)
    {
        var (ebm, formula) = (Amounts.Read(e.AmountEBM), Amounts.Read(e.AmountFormula));
        var feed = new Feed
        {
            Id = e.Id, Time = e.DateTime.ToTimestamp(), Breast = e.IsBF, Ebm = e.IsEBM, Formula = e.IsIF, Attachment = e.SuckingCode ?? "",
            EbmNote = ebm.Note, FormulaNote = formula.Note, VitaminD = e.VitaminDAdministered, Notes = e.ClinicalComments ?? "", WithNappy = NappyGrpcService.IsNappy(e),
            UpdateTime = Records.Version(e).ToTimestamp(), ClientId = e.ClientId?.ToString() ?? "", Deleted = e.IsDeleted,
        };
        if (e.BFDurationMinutes is { } minutes) feed.BreastMinutes = minutes;
        if (ebm.Ml is { } e1) feed.EbmMl = e1;
        if (formula.Ml is { } f1) feed.FormulaMl = f1;
        if (e.OtherMilkFoodId is { } milk) feed.OtherMilkFoodId = milk;
        if (e.OtherMilkMl is { } poured) feed.OtherMilkMl = poured;
        return feed;
    }
}

/// <summary>Amounts are stored as text: mostly whole numbers, some as "90.0", and the odd remark.</summary>
internal static class Amounts
{
    public static (int? Ml, string Note) Read(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return (null, "");
        return decimal.TryParse(stored, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var ml)
            && ml == decimal.Truncate(ml) && ml <= int.MaxValue ? ((int)ml, "") : (null, stored.Trim());
    }
}
