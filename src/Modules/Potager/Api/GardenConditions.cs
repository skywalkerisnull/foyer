using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>What <see cref="PlantingAdvice"/> goes by today, so that the guide, a packet and a job never say different things.</summary>
/// <param name="Says">What it goes by when it isn't all there. Empty when it is.</param>
internal sealed record Conditions(DateOnly Today, PlantingWeather Weather, int Soon, int Rest, int LastWeeks, int UseWithin, HomeWeather? Home, string Says)
{
    public Climate Climate => Home?.Climate ?? default;

    /// <param name="days">What a packet says of its own variety.</param>
    public Advised? For(PlantEntity plant, int? days = null) => For(SowingWindow.Of(plant.SowFrom, plant.SowTo), plant.Frost, plant.Start, days ?? plant.DaysFrom, plant.MinSoilC);

    /// <summary>By its months alone: seed is still to be bought for what frost holds back this week.</summary>
    public Advised? ByMonths(PlantEntity plant) => PlantingAdvice.For(new(SowingWindow.Of(plant.SowFrom, plant.SowTo), Frost.Unspecified, (Start)plant.Start), PlantingWeather.None, Today, Soon, LastWeeks);

    private Advised? For(SowingWindow? window, short frost, short start, int? days, int? soil) => PlantingAdvice.For(new(window, (Frost)frost, (Start)start, days, soil), Weather, Today, Soon, LastWeeks);
}

public sealed class GardenConditions(GardenClock clock, IWeather weather, ISettings settings)
{
    /// <summary>How far down the days to come the soil is averaged over.</summary>
    private const int SoilDays = 3;

    public int Rest => settings.Get(GardenSettings.RotationRest);

    internal JobTimes Times => settings.Times();

    internal async Task<Conditions> NowAsync(CancellationToken ct) => Of(await weather.GetAsync(clock.Today, clock.Today.AddDays(settings.Get(GardenSettings.FrostAhead)), ct));

    /// <summary>From weather that's been read already, for those days or more.</summary>
    internal Conditions Of(HomeWeather? home)
    {
        var (today, ahead) = (clock.Today, settings.Get(GardenSettings.FrostAhead));
        var fresh = home?.Within(HomeWeather.TooOld, clock.Now);
        // Today's coldest is behind it by the time anyone's planting.
        List<(DateOnly, double)> nights = fresh is not null ? [.. fresh.Days.Where(d => d.Day > today && d.Day <= today.AddDays(ahead) && d.MinC is not null).Select(d => (d.Day, d.MinC!.Value))] : [];
        List<double> soil = fresh is not null ? [.. fresh.Hours.Where(h => h.At >= clock.Now && h.At < clock.Now.AddDays(SoilDays)).Select(h => h.SoilC).OfType<double>()] : [];
        var usual = home is { FirstFrost: not null, LastFrost: not null };
        return new(today, new(home?.FirstFrost, home?.LastFrost, nights, soil.Count > 0 ? soil.Average() : null, settings.Get(GardenSettings.FrostBelow)), settings.Get(GardenSettings.SowSoon), Rest, settings.Get(GardenSettings.LastWeeks), settings.Get(GardenSettings.UseThisSeason), home,
            nights.Count > 0 ? "" : home is null ? "Nobody has said where home is, so this goes by the months alone." : usual ? "No forecast: going by the usual dates." : "No forecast: going by the months alone.");
    }
}
