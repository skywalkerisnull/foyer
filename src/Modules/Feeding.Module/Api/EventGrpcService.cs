using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using BabyEvent = Feeding.Models.Events.BabyEvent;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Events)]
internal sealed class EventGrpcService(Records records, Feeding.Services.EventService events) : Contracts.V1.EventService.EventServiceBase
{
    private const string What = "Event";

    public override async Task<ListEventsResponse> ListEvents(ListEventsRequest request, ServerCallContext context)
    {
        if (request.Query.Trim() is { Length: > 0 } words)
        {
            var (first, last) = (request.From?.ToDateTime() ?? DateTime.UnixEpoch, request.To?.ToDateTime() ?? DateTime.MaxValue.ToUniversalTime());
            // What LIKE reads as a pattern is only itself here.
            var like = $"%{words.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
            var found = await records.ListAsync<BabyEvent>(r => r.OccurredAt >= first && r.OccurredAt < last && (EF.Functions.ILike(r.Title, like, "\\") || EF.Functions.ILike(r.Notes!, like, "\\")), r => r.OccurredAt, request.ShowDeleted, context.CancellationToken, most: 50);
            return new() { Events = { found.Select(ToContract) } };
        }

        var (from, to) = request.AllTime ? (DateTime.UnixEpoch, DateTime.MaxValue.ToUniversalTime()) : new Problems().Range(request.From, request.To, records.Now);
        var rows = await records.ListAsync<BabyEvent>(r => r.OccurredAt >= from && r.OccurredAt < to, r => r.OccurredAt, request.ShowDeleted, context.CancellationToken);
        return new() { Events = { rows.Select(ToContract) } };
    }

    public override async Task<GetEventResponse> GetEvent(GetEventRequest request, ServerCallContext context) =>
        new() { Event = ToContract(await records.GetAsync<BabyEvent>(request.Id, What, IsOne, context.CancellationToken, request.ShowDeleted)) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateEventResponse> CreateEvent(CreateEventRequest request, ServerCallContext context)
    {
        var @event = request.Event ?? new();
        var problems = new Problems();
        var (id, time) = (problems.ClientId(@event.ClientId), problems.Time(@event.Time, "time", records.Now));
        var row = new BabyEvent { ClientId = id, OccurredAt = time };
        Apply(row, @event, problems);

        Task<BabyEvent> MakeAsync() => events.CreateEventAsync(row);

        return new() { Event = ToContract(await records.MakeOnceAsync<BabyEvent>(id, What, IsOne, MakeAsync, context.CancellationToken)) };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateEventResponse> UpdateEvent(UpdateEventRequest request, ServerCallContext context)
    {
        var @event = request.Event ?? new();
        return new()
        {
            Event = ToContract(await records.UpdateAsync<BabyEvent>(@event.Id, @event.UpdateTime, What, IsOne, row =>
            {
                var problems = new Problems();
                row.OccurredAt = problems.Time(@event.Time, "time", records.Now, required: true);
                Apply(row, @event, problems);
            }, context.CancellationToken)),
        };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteEventResponse> DeleteEvent(DeleteEventRequest request, ServerCallContext context)
    {
        await records.GetAsync<BabyEvent>(request.Id, What, IsOne, context.CancellationToken);
        await events.SoftDeleteEventAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreEventResponse> RestoreEvent(RestoreEventRequest request, ServerCallContext context)
    {
        await records.GetAsync<BabyEvent>(request.Id, What, IsOne, context.CancellationToken, evenDeleted: true);
        await events.RestoreEventAsync(request.Id);
        return new() { Event = ToContract(await records.GetAsync<BabyEvent>(request.Id, What, IsOne, context.CancellationToken)) };
    }

    private static bool IsOne(BabyEvent _) => true;

    private static void Apply(BabyEvent row, Event sent, Problems problems)
    {
        var title = sent.Title.Trim();
        problems.Unless(title.Length > 0, "title", "Say what happened.");
        problems.Unless(title.Length <= 160, "title", "Use 160 characters or fewer.");
        problems.Unless(sent.Category != EventCategory.Unspecified && Enum.IsDefined(sent.Category), "category", "Choose a kind.");
        var notes = problems.Notes(sent.Notes, row.Notes, 2000);
        problems.ThrowIfAny();
        (row.Title, row.Notes) = (title, notes);
        row.Category = sent.Category switch
        {
            EventCategory.Milestone => Models.Events.EventCategory.Milestone, EventCategory.Health => Models.Events.EventCategory.Health,
            EventCategory.Medical => Models.Events.EventCategory.Medical, _ => Models.Events.EventCategory.Other,
        };
    }

    public static Event ToContract(BabyEvent row) => new()
    {
        Id = row.Id, Time = row.OccurredAt.ToTimestamp(), Title = row.Title, Notes = row.Notes ?? "",
        Category = Category(row),
        UpdateTime = Records.Version(row).ToTimestamp(), ClientId = row.ClientId?.ToString() ?? "", Deleted = row.IsDeleted,
    };

    public static EventCategory Category(BabyEvent row) => row.Category switch
    {
        Models.Events.EventCategory.Milestone => EventCategory.Milestone, Models.Events.EventCategory.Health => EventCategory.Health,
        Models.Events.EventCategory.Medical => EventCategory.Medical, _ => EventCategory.Other,
    };
}
