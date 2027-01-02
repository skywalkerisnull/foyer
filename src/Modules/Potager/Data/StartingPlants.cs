using Microsoft.EntityFrameworkCore;
using Potager.Rules;

namespace Potager.Data;

/// <summary>The plants a later home's garden begins with: what the first home's had on its first day, which migrations wrote. Its months, days and spacing are read from what the releases shipped, so they're today's.</summary>
public sealed class StartingPlants(PotagerDbContext db, GardenClock clock) : IBeginsAHome
{
    private const string BeansNote = "These figures are for climbing beans.";

    private sealed record Starts(string Name, short Start, short Family, short Frost, short? MinSoilC, short? SowEveryDays, short? SeedKeepsYears, bool? Climbs);

    private static readonly Starts[] Plants =
    [
        new("Basil", 2, 9, 1, null, null, null, false),
        new("Beans", 1, 3, 1, 16, null, 3, null),
        new("Beetroot", 1, 6, 2, 4, 14, 4, false),
        new("Broccoli", 2, 2, 3, 4, null, 3, false),
        new("Capsicums", 2, 1, 1, 16, null, 2, false),
        new("Carrots", 1, 5, 2, 4, 21, 3, false),
        new("Coriander", 1, 5, 0, null, null, null, false),
        new("Cucumbers", 2, 7, 1, 16, 21, 5, true),
        new("Garlic", 4, 4, 2, null, null, null, false),
        new("Lettuce", 2, 8, 2, null, 10, 1, false),
        new("Mint", 2, 9, 3, null, null, null, false),
        new("Parsley", 2, 5, 2, 4, null, 1, false),
        new("Potatoes", 4, 1, 1, null, null, null, false),
        new("Pumpkins", 1, 7, 1, 16, null, 4, false),
        new("Radishes", 1, 2, 2, 4, 7, 4, false),
        new("Silverbeet", 2, 6, 2, 4, 30, 4, false),
        new("Snow peas", 1, 3, 2, 4, 10, 3, true),
        new("Strawberries", 3, 11, 0, null, null, null, false),
        new("Sweet corn", 1, 10, 1, 10, 10, 2, false),
        new("Sweet potatoes", 4, 12, 1, null, null, null, false),
        new("Tomatoes", 2, 1, 1, 10, null, 4, true),
        new("Zucchini", 2, 7, 1, 16, 30, 4, false),
    ];

    public string Part => PotagerModule.Id;

    public async Task BeginAsync(CancellationToken ct)
    {
        // By which plant it is, as it may have been given another name by the time this is asked again.
        var there = await db.Plants.Where(p => p.Key != null).Select(p => p.Key).ToListAsync(ct);
        var figures = await db.PlantFigures.AsNoTracking().ToDictionaryAsync(f => f.PlantKey, ct);
        var months = await db.PlantMonths.AsNoTracking().Where(m => m.Climate == (short)Climate.Subtropical).ToDictionaryAsync(m => m.PlantKey, ct);
        await db.InsertAllMissingAsync(Plants.Where(p => !there.Contains(Key(p))).Select(p => Of(p, figures[Key(p)], months.GetValueOrDefault(Key(p)))), ct);
    }

    private static string Key(Starts plant) => plant.Name.ToLowerInvariant();

    private PlantEntity Of(Starts p, PlantFiguresEntity figures, PlantMonthsEntity? months) => new()
    {
        Id = Guid.CreateVersion7(), Name = p.Name, NameKey = Key(p), Key = Key(p), Start = p.Start, Family = p.Family, Frost = p.Frost, MinSoilC = p.MinSoilC, SowEveryDays = p.SowEveryDays, SeedKeepsYears = p.SeedKeepsYears, Climbs = p.Climbs,
        SowFrom = months?.SowFrom, SowTo = months?.SowTo, MonthsFor = (short)Climate.Subtropical, DaysFrom = figures.DaysFrom, DaysTo = figures.DaysTo, SpacingFromCm = figures.SpacingFromCm, SpacingToCm = figures.SpacingToCm,
        Note = $"{(p.Name == "Beans" ? BeansNote : "")} {months?.Note}".Trim(), Source = (months is null ? "" : $"Months: {months.Source}. Other figures: ") + figures.Source, UpdatedAt = clock.Now,
    };
}
