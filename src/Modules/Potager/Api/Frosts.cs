using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>A frost that's likely, with something in the garden it would harm.</summary>
public sealed class Frosts(PotagerDbContext db, GardenClock clock, IWeather weather, ISettings settings)
{
    /// <summary>The night to do something about now.</summary>
    public async Task<(FrostNight Frost, HomeWeather Home)?> TonightAsync(CancellationToken ct) =>
        (await OnAsync([FrostWatch.NightOf(clock.Now, clock.Zone)], ct)) is { Home: { } home } found && found.Nights.Values.SingleOrDefault() is { } frost ? (frost, home) : null;

    /// <summary>What's likely each night: null when there's none, or nothing it would harm. A night the weather's too old to say anything of isn't there.</summary>
    public async Task<(HomeWeather? Home, IReadOnlyDictionary<DateOnly, FrostNight?> Nights)> OnAsync(IReadOnlyCollection<DateOnly> nights, CancellationToken ct)
    {
        var home = await weather.GetAsync(nights.Min(), nights.Max().AddDays(1), ct);
        var known = new Dictionary<DateOnly, FrostNight?>();
        if (home?.FetchedAt is not { } at || clock.Now - at >= HomeWeather.Stale) return (home, known);
        List<InTheCold>? growing = null;
        foreach (var night in nights.Distinct())
        {
            if (FrostWatch.Coldest(home, night, clock.Zone) is not { } coldest) continue;
            if (coldest < settings.Get(GardenSettings.FrostBelow))
            {
                growing ??= await db.Plantings.AsNoTracking().Where(p => p.FinishedOn == null).Select(p => new InTheCold(p.Plant.Name, p.BedId, (Frost)p.Plant.Frost, (Start)p.Start, p.StartedOn)).ToListAsync(ct);
                known[night] = FrostWatch.At(night, coldest, growing, 7 * settings.Get(GardenSettings.TrayWeeks));
            }
            else known[night] = null;
        }

        return (home, known);
    }

    internal FrostWarning ToContract((FrostNight Frost, HomeWeather Home) found) => new()
    {
        Title = FrostWatch.Title(found.Frost, clock.Today), Detail = FrostWatch.Detail(found.Frost), Night = Rpc.Day(found.Frost.Night), Credit = found.Home.Credit, CreditUrl = found.Home.CreditUrl,
    };
}
