using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>The weather and the limits it's held to, for the page and for whoever asked to be told.</summary>
public sealed class SprayWeather(IWeather weather, ISettings settings, GardenClock clock)
{
    public const string Label = "The label decides: read it every time.";
    public const string Bees = "The label warns about bees, and they're about by day: do as it says.";

    public SprayLimits Limits(SprayProductEntity? product) => new(settings.Get(GardenSettings.SprayWind), settings.Get(GardenSettings.SprayGust), product?.RainFreeHours ?? settings.Get(GardenSettings.SprayRainFree), product?.MaxC);

    public Task<HomeWeather?> ReadAsync(SprayLimits limits, CancellationToken ct) => weather.GetAsync(clock.Today, clock.Today.AddDays((SprayRules.Hours + limits.RainFreeHours) / 24 + 2), ct);

    public bool TooOld(HomeWeather home) => home.Oldest is not { } at || clock.Now - at >= HomeWeather.Stale;

    public string Clock(DateTimeOffset at) => SprayRules.Clock(TimeZoneInfo.ConvertTime(at, clock.Zone));

    public string Until(DateTimeOffset at) => SprayRules.Until(TimeZoneInfo.ConvertTime(at, clock.Zone));

    /// <summary>"tomorrow, Wednesday, 9 am to noon".</summary>
    public string When(SpraySpell w) => $"{SprayRules.Day(clock.DayOf(w.From), clock.Today)}, {Clock(w.From)} to {Clock(w.To)}";
}
