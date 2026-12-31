using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Models;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Feeds)]
internal sealed class FeedGrpcService(Records records, FeedingService feeds, Turns turns, MedicationService medicines, IFeatures features) : FeedService.FeedServiceBase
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
        return new() { Feeds = { rows.Select(ToContract) } };
    }

    public override async Task<GetFeedResponse> GetFeed(GetFeedRequest request, ServerCallContext context) =>
        new() { Feed = ToContract(await records.GetAsync<FeedingEntry>(request.Id, What, IsFeed, context.CancellationToken, request.ShowDeleted)) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateFeedResponse> CreateFeed(CreateFeedRequest request, ServerCallContext context)
    {
        var feed = request.Feed ?? new();
        var problems = new Problems();
        var entry = new FeedingEntry { ClientId = problems.ClientId(feed.ClientId), DateTime = problems.Time(feed.Time, "time", records.Now) };
        Apply(entry, feed, problems);
        // Vitamin D is a dose too, and takes its turn with them.
        return new() { Feed = ToContract(feed.VitaminD ? await turns.TakeAsync("doses", MakeAsync, context.CancellationToken) : await MakeAsync()) };

        Task<FeedingEntry> MakeAsync() => records.MakeOnceAsync(entry.ClientId, What, IsFeed, async () =>
        {
            // Checked only if it's new, as one sent again was recorded before this was turned off.
            RefuseOff(new(), feed, problems);
            problems.Unless(!request.OnlyIfDue || !feed.VitaminD || await medicines.GetVitaminDClashAsync(entry.DateTime) is null, "only_if_due", TooSoon);
            problems.ThrowIfAny();
            return await feeds.CreateEntryAsync(entry, logged: request.LoggedTime?.ToDateTime());
        }, context.CancellationToken);
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateFeedResponse> UpdateFeed(UpdateFeedRequest request, ServerCallContext context)
    {
        var feed = request.Feed ?? new();
        return new() { Feed = ToContract(feed.VitaminD ? await turns.TakeAsync("doses", ChangeAsync, context.CancellationToken) : await ChangeAsync()) };

        async Task<FeedingEntry> ChangeAsync()
        {
            if (request.OnlyIfDue && feed.VitaminD) await DueAsync(medicines, await records.GetAsync<FeedingEntry>(feed.Id, What, IsFeed, context.CancellationToken), feed.Time);
            return await records.UpdateAsync<FeedingEntry>(feed.Id, feed.UpdateTime, What, IsFeed, entry =>
            {
                var problems = new Problems();
                entry.DateTime = problems.Time(feed.Time, "time", records.Now, required: true);
                RefuseOff(entry, feed, problems);
                Apply(entry, feed, problems);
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
        return new() { Feed = ToContract(await records.GetAsync<FeedingEntry>(request.Id, What, IsFeed, context.CancellationToken)) };
    }

    /// <summary>What's turned off can't be added to a feed. What's on it already stays as it is, or can be taken off.</summary>
    private void RefuseOff(FeedingEntry was, Feed feed, Problems problems)
    {
        var used = features.Here();
        problems.Unless(used[Switches.VitaminD] || !feed.VitaminD || was.VitaminDAdministered, "vitamin_d", Switches.Says(Switches.VitaminD));
        problems.Unless(used[Switches.Formula] || !feed.Formula || was.IsIF, "breast", Switches.Says(Switches.Formula));
    }

    public static bool IsFeed(FeedingEntry e) => e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null;

    /// <summary>Checks and copies a feed's side of an entry. Something already on record is let through as it is.</summary>
    private static void Apply(FeedingEntry entry, Feed feed, Problems problems)
    {
        problems.Unless(feed.Breast || feed.Ebm || feed.Formula, "breast", "Choose breast, expressed milk or formula.");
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
