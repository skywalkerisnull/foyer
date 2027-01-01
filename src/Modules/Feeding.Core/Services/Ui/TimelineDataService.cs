using Feeding.Components.Shared.V4.Timeline;
using Feeding.Models;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;

namespace Feeding.Services.Ui;

/// <summary>
/// Assembles a polymorphic <see cref="TimelineEntry"/> list from every
/// per-entity service for the v4 Timeline page. Also dispatches restore
/// operations to the right service. Used by <c>Components/Pages/V4/Timeline.razor</c>
/// and exercised by <c>Components/Shared/V4/Timeline/*</c> views.
///
/// FeedingEntry → Feed+Nappy split rule:
///   A single <see cref="FeedingEntry"/> may carry both feed-side fields
///   (BF/EBM/IF) and nappy-side fields (wet/dirty). We emit one timeline
///   entry per side that is populated, so a combined "fed and changed" row
///   shows as <em>two</em> rows on the timeline — one Feed, one Nappy.
///   This mirrors the behaviour of <c>RecentCard</c> from Wave 3B.
/// </summary>
public sealed class TimelineDataService
{
    private readonly FeedingService _feeding;
    private readonly SleepSessionService _sleep;
    private readonly SolidsService _solids;
    private readonly MealService _meals;
    private readonly MedicationService _medications;
    private readonly MeasurementService _measurements;
    private readonly FoodReactionService _reactions;
    private readonly EventService _events;
    private readonly ITimezoneSessionService _tz;

    public TimelineDataService(
        FeedingService feeding,
        SleepSessionService sleep,
        SolidsService solids,
        MealService meals,
        MedicationService medications,
        MeasurementService measurements,
        FoodReactionService reactions,
        EventService events,
        ITimezoneSessionService tz)
    {
        _feeding = feeding;
        _sleep = sleep;
        _solids = solids;
        _meals = meals;
        _medications = medications;
        _measurements = measurements;
        _reactions = reactions;
        _events = events;
        _tz = tz;
    }

    /// <summary>
    /// Returns every timeline entry whose effective timestamp falls between
    /// <paramref name="fromUtc"/> and <paramref name="toUtc"/> (UTC, inclusive).
    /// </summary>
    public async Task<List<TimelineEntry>> GetEntriesAsync(DateTime fromUtc, DateTime toUtc, bool includeDeleted)
    {
        var entries = new List<TimelineEntry>();

        // ── Feeds + Nappies (split rule: one FeedingEntry may yield two rows)
        var feeds = await _feeding.GetEntriesInRangeAsync(fromUtc, toUtc, includeDeleted);
        foreach (var fe in feeds)
        {
            if (fe.IsBF || fe.IsEBM || fe.IsIF || fe.OtherMilkFoodId != null)
            {
                entries.Add(new TimelineEntry(
                    TimelineEntryType.Feed, fe.Id, fe.DateTime, fe,
                    IsDeleted: fe.IsDeleted, DeletedAt: fe.DeletedAt));
            }
            if (fe.WetNappies.HasValue || fe.DirtyNappies.HasValue)
            {
                entries.Add(new TimelineEntry(
                    TimelineEntryType.Nappy, fe.Id, fe.DateTime, fe,
                    IsDeleted: fe.IsDeleted, DeletedAt: fe.DeletedAt));
            }
        }

        // ── Sleep — use EndTime for sort key (or StartTime if ongoing).
        var sleeps = await _sleep.GetSleepSessionsInRangeAsync(fromUtc, toUtc, includeDeleted);
        foreach (var s in sleeps)
        {
            entries.Add(new TimelineEntry(
                TimelineEntryType.Sleep, s.Id, s.EndTime ?? s.StartTime, s,
                IsDeleted: s.IsDeleted, DeletedAt: s.DeletedAt));
        }

        // ── Solids (DateOnly range)
        // SolidFoodLog.LogDate is a user-local calendar date — convert the
        // UTC bounds back to the user's local time before snapping to a date,
        // otherwise an AEST midnight (= prior-day 14:00 UTC) bleeds an extra
        // calendar day into the start of the window.
        var fromDate = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(fromUtc).Date);
        var toDate = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(toUtc).Date);
        // Standalone food logs only — meal-component logs are collapsed under
        // their parent MealLog entry below so the timeline shows one row per
        // meal instead of one per ingredient.
        var logs = await _solids.GetLogsInRangeAsync(fromDate, toDate, includeDeleted, excludeMealComponents: true, milk: false);
        foreach (var sl in logs)
        {
            entries.Add(new TimelineEntry(
                TimelineEntryType.Solids, sl.Id, sl.LoggedAt, sl,
                IsDeleted: sl.IsDeleted, DeletedAt: sl.DeletedAt));
        }

        // ── Meals — one row per logged Meal regardless of component count.
        var mealLogs = await _meals.GetMealLogsInRangeAsync(fromDate, toDate, includeDeleted);
        foreach (var ml in mealLogs)
        {
            entries.Add(new TimelineEntry(
                TimelineEntryType.Meal, ml.Id, ml.LoggedAt, ml,
                IsDeleted: ml.IsDeleted, DeletedAt: ml.DeletedAt));
        }

        // ── Medications
        var doses = await _medications.GetDosesInRangeAsync(fromUtc, toUtc, includeDeleted);
        foreach (var d in doses)
        {
            entries.Add(new TimelineEntry(
                TimelineEntryType.Med, d.Id, d.AdministeredAt, d,
                IsDeleted: d.IsDeleted, DeletedAt: d.DeletedAt));
        }

        // ── Body measurements (weight/height/growth)
        var measurements = await _measurements.GetBodyMeasurementsInRangeAsync(fromUtc, toUtc, includeDeleted);
        foreach (var bm in measurements)
        {
            entries.Add(new TimelineEntry(
                TimelineEntryType.Measurement, bm.Id, bm.DateTime, bm,
                IsDeleted: bm.IsDeleted, DeletedAt: bm.DeletedAt));
        }

        // ── Food reactions (DateOnly range)
        var reactions = await _reactions.GetReactionsInRangeAsync(fromDate, toDate, includeDeleted);
        foreach (var fr in reactions)
        {
            entries.Add(new TimelineEntry(
                TimelineEntryType.Reaction, fr.Id, fr.ObservedAt, fr,
                IsDeleted: fr.IsDeleted, DeletedAt: fr.DeletedAt));
        }

        // ── Generic events (firsts, injuries, medical, notes)
        var events = await _events.GetEventsInRangeAsync(fromUtc, toUtc, includeDeleted);
        foreach (var ev in events)
        {
            entries.Add(new TimelineEntry(
                TimelineEntryType.Event, ev.Id, ev.OccurredAt, ev,
                IsDeleted: ev.IsDeleted, DeletedAt: ev.DeletedAt));
        }

        return entries.OrderByDescending(e => e.When).ToList();
    }

    /// <summary>
    /// Restores a soft-deleted entry by dispatching to the owning service.
    /// </summary>
    public async Task RestoreAsync(TimelineEntry entry)
    {
        switch (entry.Type)
        {
            case TimelineEntryType.Feed:
            case TimelineEntryType.Nappy:
                await _feeding.RestoreEntryAsync(entry.EntityId);
                break;
            case TimelineEntryType.Sleep:
                await _sleep.RestoreSleepSessionAsync(entry.EntityId);
                break;
            case TimelineEntryType.Solids:
                await _solids.RestoreLogAsync(entry.EntityId);
                break;
            case TimelineEntryType.Meal:
                await _meals.RestoreMealLogAsync(entry.EntityId);
                break;
            case TimelineEntryType.Med:
                await _medications.RestoreDoseAsync(entry.EntityId);
                break;
            case TimelineEntryType.Measurement:
                await _measurements.RestoreMeasurementAsync(entry.EntityId);
                break;
            case TimelineEntryType.Reaction:
                await _reactions.RestoreReactionAsync(entry.EntityId);
                break;
            case TimelineEntryType.Event:
                await _events.RestoreEventAsync(entry.EntityId);
                break;
            default:
                throw new NotSupportedException(
                    $"Cannot restore timeline entry of type {entry.Type}.");
        }
    }
}
