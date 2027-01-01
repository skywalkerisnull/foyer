using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>One kind of record as a table, oldest first. A cell is words, a whole number, a figure, a time at home, a day, or nothing.</summary>
internal sealed record Table(string Name, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows)
{
    /// <summary>As the CSV files say each.</summary>
    public static string Say(object? cell) => cell switch
    {
        null => "",
        DateTime at => at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        double n => n.ToString("0.###", CultureInfo.InvariantCulture),
        int n => n.ToString(CultureInfo.InvariantCulture),
        _ => (string)cell,
    };
}

/// <summary>What each kind of record is as a table, for a CSV file and for a sheet alike. What's deleted isn't in them.</summary>
internal static class Tables
{
    public static readonly IReadOnlyList<FileKind> Kinds = [FileKind.Feeds, FileKind.Nappies, FileKind.Sleeps, FileKind.Solids, FileKind.Reactions, FileKind.Doses, FileKind.Measurements, FileKind.Events];

    public const string Child = "Child";

    public static readonly IReadOnlyDictionary<FileKind, IReadOnlyList<string>> Columns = new Dictionary<FileKind, IReadOnlyList<string>>
    {
        [FileKind.Feeds] = ["When", "Breast", "Minutes", "Expressed", "Expressed mL", "Formula", "Formula mL", "Attachment", "Vitamin D", "Notes", "Other milk", "Other milk mL"],
        [FileKind.Nappies] = ["When", "Wet", "Dirty", "Bowels", "Colour", "Notes"],
        [FileKind.Sleeps] = ["Fell asleep", "Woke", "Minutes"],
        [FileKind.Solids] = ["Day", "Logged", "Food", "Meal", "Meal of the day", "Notes"],
        [FileKind.Reactions] = ["When", "What was seen", "How bad", "Foods", "Suspected", "Notes"],
        [FileKind.Doses] = ["When", "Medicine", "Notes"],
        [FileKind.Measurements] = ["When", "Weight kg", "Length cm", "Head cm", "Temperature °C", "Notes", "Scales", "Length measured with", "Lying or standing", "Taken", "Room °C", "Clothes g"],
        [FileKind.Events] = ["When", "Kind", "What", "Notes"],
    };

    public static async Task<Table> ReadAsync(FeedingContext db, FileKind kind, Span days, TimeZoneInfo zone, DateTime now, string? child, CancellationToken ct)
    {
        var happened = new Happened(db, days, now);
        IEnumerable<IReadOnlyList<object?>> rows = kind switch
        {
            FileKind.Feeds => (await FeedGrpcService.NamedAsync(db, [.. (await FeedsAsync()).Where(FeedGrpcService.IsFeed).Select(FeedGrpcService.ToContract)], ct))
                .Select(f => Row(At(f.Time.ToDateTime()), Yes(f.Breast), f.HasBreastMinutes ? f.BreastMinutes : null, Yes(f.Ebm), f.HasEbmMl ? f.EbmMl : f.EbmNote, Yes(f.Formula), f.HasFormulaMl ? f.FormulaMl : f.FormulaNote, f.Attachment, Yes(f.VitaminD), f.Notes, f.OtherMilk, f.HasOtherMilkMl ? f.OtherMilkMl : null)),
            FileKind.Nappies => (await FeedsAsync()).Where(NappyGrpcService.IsNappy).Select(e => Row(At(e.DateTime), Size(e.WetNappies), Size(e.DirtyNappies), e.Bowels?.ToString(), e.NappiesColour, e.ClinicalComments)),
            FileKind.Sleeps => (await happened.Sleeps.OrderBy(s => s.StartTime).ToListAsync(ct))
                .Select(s => Row(At(s.StartTime), s.EndTime is { } end ? At(end) : null, s.EndTime is { } woke ? (int)Math.Round((woke - s.StartTime).TotalMinutes) : null)),
            FileKind.Solids => (await happened.Foods.Where(l => l.OfFeedId == null).OrderBy(l => l.LogDate).ThenBy(l => l.LoggedAt).ThenBy(l => l.Id)
                    // A food that has been deleted since was still given.
                    .Select(l => new { l.LogDate, l.LoggedAt, l.MealType, l.Notes, Food = db.SolidFoods.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).First(f => f.Id == l.FoodId).Name, Meal = db.MealLogs.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).Where(m => m.Id == l.MealLogId).Select(m => db.Meals.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).First(x => x.Id == m.MealId).Name).FirstOrDefault() }).ToListAsync(ct))
                .Select(l => Row(l.LogDate, At(l.LoggedAt), l.Food, l.Meal, l.MealType?.ToString(), l.Notes)),
            FileKind.Reactions => (await happened.Reactions.OrderBy(r => r.ReactionDate).ThenBy(r => r.ObservedAt)
                    .Select(r => new { Row = r, Foods = db.FoodReactions.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).Where(x => x.Id == r.Id).SelectMany(x => x.SuspectedFoods).Select(f => f.Name).ToList() }).ToListAsync(ct))
                .Select(r => Row(At(r.Row.ObservedAt), r.Row.Description, r.Row.Severity.ToString(), string.Join(", ", r.Foods.Order(StringComparer.CurrentCultureIgnoreCase)), r.Row.SuspectedCause, r.Row.Notes)),
            FileKind.Doses => (await happened.Doses.OrderBy(d => d.AdministeredAt).Select(d => new { d.AdministeredAt, d.Notes, Name = db.Medicines.IgnoreQueryFilters(new[] { FeedingContext.Deleted }).First(m => m.Id == d.MedicineId).Name }).ToListAsync(ct))
                .Select(d => Row(At(d.AdministeredAt), d.Name, d.Notes)),
            FileKind.Measurements => (await happened.Measurements.OrderBy(m => m.DateTime).ThenBy(m => m.Id).ToListAsync(ct)).Select(MeasurementGrpcService.ToContract)
                .Select(m => Row(At(m.Time.ToDateTime()), m.HasWeightKg ? m.WeightKg : null, m.HasLengthCm ? m.LengthCm : null, m.HasHeadCm ? m.HeadCm : null, m.HasTemperatureC ? m.TemperatureC : null, m.Notes,
                    Web.Words.Of(m.Scale), Web.Words.Of(m.LengthMethod), Web.Words.Of(m.LengthPosture), Web.Words.Of(m.TemperatureSite), m.HasRoomTemperatureC ? m.RoomTemperatureC : null, m.HasClothingGrams ? m.ClothingGrams : null)),
            FileKind.Events => (await happened.Events.OrderBy(e => e.OccurredAt).ToListAsync(ct)).Select(e => Row(At(e.OccurredAt), e.Category.ToString(), e.Title, e.Notes)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a table."),
        };
        // Told apart when there are several: one child's doses brought in for another would count towards their limits.
        return child is null ? new(kind.ToString(), Columns[kind], [.. rows]) : new(kind.ToString(), [.. Columns[kind], Child], [.. rows.Select(r => (IReadOnlyList<object?>)[.. r, child])]);

        Task<List<FeedingEntry>> FeedsAsync() => happened.Feeds.OrderBy(e => e.DateTime).ThenBy(e => e.Id).ToListAsync(ct);
        object At(DateTime utc) => LocalTimes.ToLocal(utc, zone);
        static IReadOnlyList<object?> Row(params object?[] cells) => cells;
        static string Yes(bool so) => so ? "Yes" : "";
        // One with no size said is only that it was.
        static string? Size(NappiesType? size) => size == NappySizes.NotSaid ? "Yes" : size?.ToString();
    }
}
