using System.Globalization;
using Feeding.Components.Shared.V4.Timeline;
using Feeding.Contracts.V1;
using Feeding.Helpers;
using Feeding.Models;
using Feeding.Models.Measurements;
using Feeding.Services.Ui;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using TimelineEntry = Feeding.Contracts.V1.TimelineEntry;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NoFeature("Of all of them: it leaves out what's off, and says so.")]
internal sealed class TimelineGrpcService(TimelineDataService timeline, Records records, ZonedSession session, IFeatures features, TimeProvider clock, Ways ways) : TimelineService.TimelineServiceBase
{
    /// <summary>The page asks for a day more at each end.</summary>
    private int MostDays => Math.Max(93, ways.Get(FeedingSettings.TimelineLongest) + 3);
    private const string Iso = "yyyy-MM-dd";

    public override async Task<ListTimelineResponse> ListTimeline(ListTimelineRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        problems.Unless(LocalTimes.TryZone(request.TimeZone, out var zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        var first = Day(request.From, "from", problems);
        var last = Day(request.To, "to", problems);
        problems.ThrowIfAny();
        problems.Unless(first <= last, "to", "End on or after the first day.");
        problems.Unless(last.DayNumber - first.DayNumber < MostDays, "to", $"Ask for {MostDays} days or fewer.");
        problems.ThrowIfAny();

        session.Zone = zone;
        var (from, to) = (LocalTimes.StartOf(first, zone), LocalTimes.StartOf(last.AddDays(1), zone));
        // The service finds a sleep by when it began, and food by the date it was for. Look wider, then keep what falls in these days.
        var found = await timeline.GetEntriesAsync(from.AddDays(-2), to.AddDays(2), request.ShowDeleted);
        // Today's app leaves these out of its timeline.
        var others = await records.ListAsync<BaseMeasurement>(m => (m.MeasurementType == "Temperature" || m.MeasurementType == "HeadCircumference") && m.DateTime >= from && m.DateTime < to, m => m.DateTime, request.ShowDeleted, context.CancellationToken);
        var used = features.Here();
        return new()
        {
            Entries =
            {
                found.Where(e => e.When >= from && e.When < to).Concat(others.Select(m => new Feeding.Components.Shared.V4.Timeline.TimelineEntry(TimelineEntryType.Measurement, m.Id, m.DateTime, m, m.IsDeleted, m.DeletedAt)))
                    .Where(e => used[Switches.Of(Kind(e.Type))]).OrderByDescending(e => e.When).Select(e => new TimelineEntry
                {
                    Kind = Kind(e.Type), Id = e.EntityId, Time = e.When.ToTimestamp(), Date = LocalTimes.DayOf(e.When, zone).ToString(Iso, CultureInfo.InvariantCulture),
                    Title = e.Payload is BaseMeasurement m ? MeasurementGrpcService.Name(m) : EntryLabelHelper.Label(e), Detail = e.Payload is BaseMeasurement n ? Web.Words.Of(MeasurementGrpcService.ToContract(n)) : Sub(e, used), Deleted = e.IsDeleted,
                    StartTime = (e.Payload as SleepSession)?.StartTime.ToTimestamp(), UnderWay = e.Payload is SleepSession s && IsUnderWay(s), DeleteTime = e.IsDeleted ? e.DeletedAt?.ToTimestamp() : null,
                    EventCategory = e.Payload is Models.Events.BabyEvent happened ? EventGrpcService.Category(happened) : default, MeasurementKind = e.Payload is BaseMeasurement of ? MeasurementGrpcService.Kind(of) : default,
                    CreateTime = (e.Payload as IRecord)?.CreatedAt.ToTimestamp(),
                    MealOfDay = e.Payload switch { Models.Solids.SolidFoodLog food => food.MealType.ToContract(), Models.Solids.MealLog meal => meal.MealType.ToContract(), _ => default },
                }),
            },
            TurnedOff = { used.Off(Switches.All.Select(f => f.Id)) },
        };
    }

    /// <summary>As today's app has it, but for vitamin D when that's off.</summary>
    private string Sub(Feeding.Components.Shared.V4.Timeline.TimelineEntry e, Used used)
    {
        var says = EntryLabelHelper.Sub(e, session);
        return e.Type != TimelineEntryType.Feed || used[Switches.VitaminD] ? says : string.Join(" · ", says.Split(" · ").Where(s => s != "+Vit D"));
    }

    private bool IsUnderWay(SleepSession s) => s is { EndTime: null, IsDeleted: false } && clock.GetUtcNow().UtcDateTime - s.StartTime <= SleepGrpcService.Longest;

    private static DateOnly Day(string sent, string field, Problems problems)
    {
        // Room either side for the wider look.
        problems.Unless(DateOnly.TryParseExact(sent, Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and < 9999, field, "Send a day as YYYY-MM-DD.");
        return day;
    }

    private static EntryKind Kind(TimelineEntryType type) => type switch
    {
        TimelineEntryType.Feed => EntryKind.Feed,
        TimelineEntryType.Nappy => EntryKind.Nappy,
        TimelineEntryType.Sleep => EntryKind.Sleep,
        TimelineEntryType.Solids => EntryKind.Solids,
        TimelineEntryType.Meal => EntryKind.Meal,
        TimelineEntryType.Med => EntryKind.Dose,
        TimelineEntryType.Measurement => EntryKind.Measurement,
        TimelineEntryType.Reaction => EntryKind.Reaction,
        TimelineEntryType.Event => EntryKind.Event,
        _ => EntryKind.Unspecified,
    };
}
