using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Models.Solids;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ReactionSeverity = Feeding.Contracts.V1.ReactionSeverity;
using Stored = Feeding.Models.Solids.ReactionSeverity;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Solids)]
internal sealed class ReactionGrpcService(Records records, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes) : ReactionService.ReactionServiceBase
{
    private const string What = "Reaction";

    public override async Task<ListReactionsResponse> ListReactions(ListReactionsRequest request, ServerCallContext context) =>
        new() { Reactions = { await ReadAsync(null, request.ShowDeleted, context.CancellationToken) } };

    public override async Task<GetReactionResponse> GetReaction(GetReactionRequest request, ServerCallContext context) => new() { Reaction = await OneAsync(request.Id, context.CancellationToken, request.ShowDeleted) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateReactionResponse> CreateReaction(CreateReactionRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Reaction ?? new(), context.CancellationToken);
        var problems = new Problems();
        var id = problems.ClientId(sent.ClientId);
        var at = problems.Time(sent.Time, "time", records.Now);
        var zone = problems.Zone(request.TimeZone);
        var made = await records.MakeOnceAsync<FoodReaction>(id, What, Any, async () =>
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = new FoodReaction { ClientId = id, CreatedAt = records.Now };
            await ApplyAsync(db, row, sent, problems, ct);
            (row.ObservedAt, row.ReactionDate) = (at, LocalTimes.DayOf(at, zone));
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await changes.NotifyDataChanged();
            return row;
        }, ct);
        return new() { Reaction = await OneAsync(made.Id, ct, evenDeleted: true) };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateReactionResponse> UpdateReaction(UpdateReactionRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Reaction ?? new(), context.CancellationToken);
        await records.UpdateAsync<FoodReaction>(sent.Id, sent.UpdateTime, What, Any, async (db, row) =>
        {
            var problems = new Problems();
            var at = problems.Time(sent.Time, "time", records.Now, required: true);
            var zone = problems.Zone(request.TimeZone);
            await db.Entry(row).Collection(r => r.SuspectedFoods).Query().IgnoreQueryFilters([FeedingContext.Deleted]).LoadAsync(ct);
            await ApplyAsync(db, row, sent, problems, ct);
            // As with a serving, the day follows the time only when that's changed.
            if (at != row.ObservedAt) (row.ObservedAt, row.ReactionDate) = (at, LocalTimes.DayOf(at, zone));
        }, ct);
        return new() { Reaction = await OneAsync(sent.Id, ct) };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteReactionResponse> DeleteReaction(DeleteReactionRequest request, ServerCallContext context)
    {
        await records.ChangeAsync<FoodReaction>(request.Id, What, Any, row =>
        {
            (row.IsDeleted, row.DeletedAt) = (true, records.Now);
            return true;
        }, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreReactionResponse> RestoreReaction(RestoreReactionRequest request, ServerCallContext context)
    {
        await records.ChangeAsync<FoodReaction>(request.Id, What, Any, row =>
        {
            if (!row.IsDeleted) return false;
            (row.IsDeleted, row.DeletedAt) = (false, null);
            return true;
        }, context.CancellationToken, evenDeleted: true);
        return new() { Reaction = await OneAsync(request.Id, context.CancellationToken) };
    }

    private static bool Any(FoodReaction _) => true;

    private static async Task ApplyAsync(FeedingContext db, FoodReaction row, Reaction sent, Problems problems, CancellationToken ct)
    {
        var description = sent.Description.Trim();
        problems.Unless(description.Length > 0, "description", "Say what you saw.");
        problems.Unless(description.Length <= 1000 || description == row.Description, "description", "Use 1000 characters or fewer.");
        problems.Unless(sent.Severity is ReactionSeverity.Mild or ReactionSeverity.Moderate or ReactionSeverity.Severe, "severity", "Say how bad it was.");
        var notes = problems.Notes(sent.Notes, row.Notes, 1000);
        var ids = sent.FoodIds.ToHashSet();
        var had = row.SuspectedFoods.Select(f => f.Id).ToHashSet();
        // One deleted from the list of foods since was still eaten.
        var added = await db.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).Where(f => ids.Contains(f.Id) && !had.Contains(f.Id)).ToListAsync(ct);
        problems.Unless(added.Count == ids.Except(had).Count(), "food_ids", "Choose from the foods there are.");
        problems.ThrowIfAny();
        (row.Description, row.Notes) = (description, notes);
        row.Severity = sent.Severity switch { ReactionSeverity.Mild => Stored.Mild, ReactionSeverity.Moderate => Stored.Moderate, _ => Stored.Reaction };
        foreach (var gone in row.SuspectedFoods.Where(f => !ids.Contains(f.Id)).ToList()) row.SuspectedFoods.Remove(gone);
        foreach (var food in added) row.SuspectedFoods.Add(food);
    }

    private async Task<Reaction> OneAsync(int id, CancellationToken ct, bool evenDeleted = false) => (await ReadAsync(id, evenDeleted, ct)).SingleOrDefault() ?? throw Problems.NotFound(What);

    private async Task<List<Reaction>> ReadAsync(int? id, bool withDeleted, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.FoodReactions.AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).Include(r => r.SuspectedFoods).Where(r => (id == null || r.Id == id) && (withDeleted || !r.IsDeleted))
            .OrderByDescending(r => r.ReactionDate).ThenByDescending(r => r.ObservedAt).ThenByDescending(r => r.Id).ToListAsync(ct);
        return
        [
            .. rows.Select(r => new Reaction
            {
                Id = r.Id, Time = r.ObservedAt.ToTimestamp(), Date = r.ReactionDate.ToText(), Description = r.Description, Notes = r.Notes ?? "", SuspectedCause = r.SuspectedCause ?? "",
                Severity = r.Severity switch { Stored.Mild => ReactionSeverity.Mild, Stored.Moderate => ReactionSeverity.Moderate, _ => ReactionSeverity.Severe },
                FoodIds = { r.SuspectedFoods.OrderBy(f => f.Name).Select(f => f.Id) }, Foods = { r.SuspectedFoods.OrderBy(f => f.Name).Select(f => new SuspectedFood { Id = f.Id, Name = f.Name, Deleted = f.IsDeleted }) },
                Deleted = r.IsDeleted, UpdateTime = Records.Version(r).ToTimestamp(), ClientId = r.ClientId?.ToString() ?? "",
            }),
        ];
    }
}
