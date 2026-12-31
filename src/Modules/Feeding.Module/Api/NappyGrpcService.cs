using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Auth;
using Feeding.Models;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Nappies)]
internal sealed class NappyGrpcService(Records records, FeedingService feeds, Turns turns, MedicationService medicines, Ways ways) : NappyService.NappyServiceBase
{
    private const string What = "Nappy";
    public const string NotLogged = "Nappies aren't logged any more, so this wasn't recorded. An adult can change How nappies are logged in Foyer's settings.";

    // As today's app writes them.
    private static readonly Dictionary<NappyColour, string> Colours = new()
    {
        [NappyColour.Black] = "B Black", [NappyColour.GreenishBrown] = "GB Greenish brown", [NappyColour.Yellow] = "Y Yellow",
        [NappyColour.Pale] = "P Pale", [NappyColour.Brown] = "BR Brown", [NappyColour.Blood] = "BL Blood",
    };

    public override async Task<ListNappiesResponse> ListNappies(ListNappiesRequest request, ServerCallContext context)
    {
        var (from, to) = new Problems().Range(request.From, request.To, records.Now);
        var rows = await records.ListAsync<FeedingEntry>(e => (e.WetNappies != null || e.DirtyNappies != null) && e.DateTime >= from && e.DateTime < to, e => e.DateTime, request.ShowDeleted, context.CancellationToken);
        return new() { Nappies = { rows.Select(ToContract) } };
    }

    public override async Task<GetNappyResponse> GetNappy(GetNappyRequest request, ServerCallContext context) =>
        new() { Nappy = ToContract(await records.GetAsync<FeedingEntry>(request.Id, What, IsNappy, context.CancellationToken, request.ShowDeleted)) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateNappyResponse> CreateNappy(CreateNappyRequest request, ServerCallContext context)
    {
        var nappy = request.Nappy ?? new();
        var problems = new Problems();
        var entry = new FeedingEntry { ClientId = problems.ClientId(nappy.ClientId), DateTime = problems.Time(nappy.Time, "time", records.Now) };
        Apply(entry, nappy, problems);
        return new() { Nappy = ToContract(await records.MakeOnceAsync(entry.ClientId, What, IsNappy, MakeAsync, context.CancellationToken)) };

        // Asked only of one that isn't here yet: the same one sent again is answered with what was made of it.
        Task<FeedingEntry> MakeAsync() => ways.Logs("nappy", WhoseRecords.Baby) ? feeds.CreateEntryAsync(entry, logged: request.LoggedTime?.ToDateTime()) : throw Problems.NotNow(NotLogged);
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateNappyResponse> UpdateNappy(UpdateNappyRequest request, ServerCallContext context)
    {
        var nappy = request.Nappy ?? new();
        var was = await records.GetAsync<FeedingEntry>(nappy.Id, What, IsNappy, context.CancellationToken);
        // Vitamin D given at that feed is a dose, and takes its turn with them.
        return new() { Nappy = ToContract(was.VitaminDAdministered ? await turns.TakeAsync("doses", ChangeAsync, context.CancellationToken) : await ChangeAsync()) };

        async Task<FeedingEntry> ChangeAsync()
        {
            if (request.OnlyIfDue && was.VitaminDAdministered) await FeedGrpcService.DueAsync(medicines, was, nappy.Time);
            return await records.UpdateAsync<FeedingEntry>(nappy.Id, nappy.UpdateTime, What, IsNappy, entry =>
            {
                var problems = new Problems();
                entry.DateTime = problems.Time(nappy.Time, "time", records.Now, required: true);
                Apply(entry, nappy, problems);
            }, context.CancellationToken);
        }
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteNappyResponse> DeleteNappy(DeleteNappyRequest request, ServerCallContext context)
    {
        await records.GetAsync<FeedingEntry>(request.Id, What, IsNappy, context.CancellationToken);
        await feeds.SoftDeleteEntryAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreNappyResponse> RestoreNappy(RestoreNappyRequest request, ServerCallContext context)
    {
        await records.GetAsync<FeedingEntry>(request.Id, What, IsNappy, context.CancellationToken, evenDeleted: true);
        await feeds.RestoreEntryAsync(request.Id);
        return new() { Nappy = ToContract(await records.GetAsync<FeedingEntry>(request.Id, What, IsNappy, context.CancellationToken)) };
    }

    public static bool IsNappy(FeedingEntry e) => e.WetNappies is not null || e.DirtyNappies is not null;

    private static void Apply(FeedingEntry entry, Nappy nappy, Problems problems)
    {
        var dirty = nappy.Dirty != NappySize.Unspecified;
        problems.Unless(dirty || nappy.Wet != NappySize.Unspecified, "wet", "Choose wet, dirty or both.");
        problems.Unless(Enum.IsDefined(nappy.Wet), "wet", "Choose small, medium or large.");
        problems.Unless(Enum.IsDefined(nappy.Dirty), "dirty", "Choose small, medium or large.");
        problems.Unless(Enum.IsDefined(nappy.Bowels), "bowels", "Choose wet or dry.");
        problems.Unless(Enum.IsDefined(nappy.Colour), "colour", "Choose one of the colours.");
        problems.Unless(dirty || nappy.Bowels == Bowels.Unspecified, "bowels", "That's for a dirty nappy.");
        problems.Unless(dirty || nappy.Colour == NappyColour.Unspecified, "colour", "Colour is for a dirty nappy.");
        var notes = problems.Notes(nappy.Notes, entry.ClinicalComments, 4000);
        problems.ThrowIfAny();

        entry.WetNappies = Size(nappy.Wet);
        entry.DirtyNappies = Size(nappy.Dirty);
        entry.Bowels = nappy.Bowels switch { Bowels.Wet => BowelsType.Wet, Bowels.Dry => BowelsType.Dry, _ => null };
        entry.NappiesColour = Colours.TryGetValue(nappy.Colour, out var colour) ? colour : dirty && ColourNote(entry).Length > 0 ? entry.NappiesColour : null;
        entry.ClinicalComments = notes;
    }

    private static NappiesType? Size(NappySize size) => size switch { NappySize.Small => NappiesType.S, NappySize.Medium => NappiesType.M, NappySize.Large => NappiesType.L, NappySize.NotSaid => NappySizes.NotSaid, _ => null };
    private static NappySize Size(NappiesType? size) => size switch { NappiesType.S => NappySize.Small, NappiesType.M => NappySize.Medium, NappiesType.L => NappySize.Large, NappySizes.NotSaid => NappySize.NotSaid, _ => NappySize.Unspecified };
    private static NappyColour Colour(FeedingEntry e) => Colours.FirstOrDefault(c => c.Value == e.NappiesColour?.Trim()).Key;
    private static string ColourNote(FeedingEntry e) => Colour(e) == NappyColour.Unspecified ? e.NappiesColour?.Trim() ?? "" : "";

    public static Nappy ToContract(FeedingEntry e) => new()
    {
        Id = e.Id, Time = e.DateTime.ToTimestamp(), Wet = Size(e.WetNappies), Dirty = Size(e.DirtyNappies),
        Bowels = e.Bowels switch { BowelsType.Wet => Bowels.Wet, BowelsType.Dry => Bowels.Dry, _ => Bowels.Unspecified },
        Colour = Colour(e), ColourNote = ColourNote(e), Notes = e.ClinicalComments ?? "", WithFeed = FeedGrpcService.IsFeed(e), VitaminD = e.VitaminDAdministered,
        UpdateTime = Records.Version(e).ToTimestamp(), ClientId = e.ClientId?.ToString() ?? "", Deleted = e.IsDeleted,
    };
}
