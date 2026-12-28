using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <param name="Frost">Null when it isn't likely, or there's nothing it would harm.</param>
/// <param name="Off">There's clearly none to come, or nothing left to save: what was said of it can be taken back.</param>
public sealed record NightAhead(FrostNight? Frost, bool Off);

/// <summary>A frost that's likely, with something in the garden it would harm.</summary>
public sealed class Frosts(PotagerDbContext db, GardenClock clock, IWeather weather, ISettings settings)
{
    /// <summary>The night to do something about now.</summary>
    public async Task<(FrostNight Frost, HomeWeather Home)?> TonightAsync(CancellationToken ct) =>
        (await OnAsync([FrostWatch.NightOf(clock.Now, clock.Zone)], ct)) is { Home: { } home } found && found.Nights.Values.SingleOrDefault()?.Frost is { } frost ? (frost, home) : null;

    /// <summary>How much warmer than a frost a night has to be forecast before a warning is taken back: forecasts waver.</summary>
    private const int Clearly = 1;

    /// <summary>What's likely each night. One the weather's too old to say anything of isn't there.</summary>
    public async Task<(HomeWeather? Home, IReadOnlyDictionary<DateOnly, NightAhead> Nights)> OnAsync(IReadOnlyCollection<DateOnly> nights, CancellationToken ct)
    {
        var all = await weather.GetAsync(nights.Min(), nights.Max().AddDays(1), ct);
        var known = new Dictionary<DateOnly, NightAhead>();
        // By its hours if they're fresh, else by its days if those are.
        if (all?.Within(HomeWeather.Stale, clock.Now) is not { } home) return (null, known);
        List<InTheCold>? growing = null;
        var below = settings.Get(GardenSettings.FrostBelow);
        foreach (var night in nights.Distinct())
        {
            if (FrostWatch.Coldest(home, night, clock.Zone) is not { } coldest) continue;
            if (coldest < below + Clearly)
            {
                growing ??= await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null).Select(p => new InTheCold(p.Plant.Name, p.BedId, (Frost)p.Plant.Frost, (Start)p.Start, p.StartedOn)).ToListAsync(ct);
                var frost = FrostWatch.At(night, coldest, growing, 7 * settings.Get(GardenSettings.TrayWeeks), hard: coldest <= below - PlantingAdvice.Harder);
                known[night] = new(coldest < below ? frost : null, frost is null);
            }
            else known[night] = new(null, true);
        }

        return (home, known);
    }

    internal FrostWarning ToContract((FrostNight Frost, HomeWeather Home) found) => new()
    {
        Title = FrostWatch.Title(found.Frost, clock.Today), Detail = FrostWatch.Detail(found.Frost), Night = Rpc.Day(found.Frost.Night), Credit = found.Home.Credit, CreditUrl = found.Home.CreditUrl,
    };
}
