using System.Globalization;
using System.Linq.Expressions;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>Some days at home, both ends of them included, and the instants they are.</summary>
internal sealed record Span(DateOnly First, DateOnly Last, DateTime From, DateTime To)
{
    /// <summary>All there is: the database takes these for before and after everything.</summary>
    public static readonly Span All = new(DateOnly.MinValue, DateOnly.MaxValue, DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc));

    /// <summary>From what was sent: YYYY-MM-DD, or nothing for no end to it.</summary>
    public static (Span Days, TimeZoneInfo Zone) Read(string first, string last, string timeZone, Problems problems)
    {
        var zone = TimeZoneInfo.Utc;
        problems.Unless(timeZone.Length == 0 || LocalTimes.TryZone(timeZone, out zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        var (from, to) = (Day(first, "first"), Day(last, "last"));
        problems.Unless(from is null || to is null || from <= to, "first", "Start before the end.");
        return (new(from ?? All.First, to ?? All.Last, from is { } start ? LocalTimes.StartOf(start, zone) : All.From, to is { } end ? LocalTimes.StartOf(end.AddDays(1), zone) : All.To), zone);

        DateOnly? Day(string sent, string field)
        {
            if (sent.Length == 0) return null;
            if (DateOnly.TryParseExact(sent, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and <= 2200) return day;
            problems.Add(field, "Enter a date.");
            return null;
        }
    }
}

/// <summary>What was recorded of some days, for whatever takes records out or counts them. This is the one place that says whose they are and which: once a record belongs to a child, that's asked here.</summary>
internal sealed class Happened(FeedingContext db, Span days, DateTime now, bool withDeleted = false)
{
    private readonly DateTime recent = now - SleepGrpcService.Longest;

    /// <summary>Feeds and nappies, which are one record when they were one visit.</summary>
    public IQueryable<FeedingEntry> Feeds => Between<FeedingEntry>(e => e.DateTime >= days.From && e.DateTime < days.To);
    /// <summary>
    /// On the day it was over, as on every page, and one under way on today. Longer than a day, one of its times is wrong, and so is one that was never ended: it's where it began.
    /// The assistants' list goes by the same (Telling.SleepsAsync).
    /// </summary>
    public IQueryable<SleepSession> Sleeps => Between<SleepSession>(s =>
        (s.EndTime == null ? s.StartTime >= recent ? now : s.StartTime : s.EndTime <= s.StartTime.AddDays(1) ? s.EndTime.Value : s.StartTime) >= days.From
        && (s.EndTime == null ? s.StartTime >= recent ? now : s.StartTime : s.EndTime <= s.StartTime.AddDays(1) ? s.EndTime.Value : s.StartTime) < days.To);
    public IQueryable<BabyEvent> Events => Between<BabyEvent>(e => e.OccurredAt >= days.From && e.OccurredAt < days.To);
    public IQueryable<MedicationDose> Doses => Between<MedicationDose>(d => d.AdministeredAt >= days.From && d.AdministeredAt < days.To);
    public IQueryable<PumpSession> Pumping => Between<PumpSession>(p => p.StartTime >= days.From && p.StartTime < days.To);
    public IQueryable<SolidFoodLog> Foods => Between<SolidFoodLog>(l => l.LogDate >= days.First && l.LogDate <= days.Last);
    public IQueryable<MealLog> Meals => Between<MealLog>(l => l.LogDate >= days.First && l.LogDate <= days.Last);
    public IQueryable<FoodReaction> Reactions => Between<FoodReaction>(r => r.ReactionDate >= days.First && r.ReactionDate <= days.Last);
    public IQueryable<FoodPlan> Plans => Between<FoodPlan>(p => p.PlanDate >= days.First && p.PlanDate <= days.Last);
    public IQueryable<T> Measured<T>() where T : BaseMeasurement => Between<T>(m => m.DateTime >= days.From && m.DateTime < days.To);
    /// <summary>Early versions kept some sleeps as measurements, and no page shows those.</summary>
    public IQueryable<BaseMeasurement> Measurements => Measured<BaseMeasurement>().Where(m => m.MeasurementType != "Sleep");

    private IQueryable<T> Between<T>(Expression<Func<T, bool>> which) where T : class => (withDeleted ? db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]) : db.Set<T>()).AsNoTracking().Where(which);
}
