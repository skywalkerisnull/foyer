using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>What a home may have otherwise: today's figures until somebody chooses, and each followed where it counts.</summary>
public class GardenSettingsTests
{
    private static readonly DateOnly Today = new(2027, 1, 15);

    [Fact]
    public void Nothing_changes_until_somebody_chooses()
    {
        var settings = new Chosen();
        Assert.Equal((WaterWhen.Usual, JobTimes.Usual), (settings.Filling(), settings.Times()));
        Assert.Equal((0.25, 1, 35.0), (WaterWhen.Usual.Low, WaterWhen.Usual.Sooner, WaterWhen.Usual.HotFrom));
        Assert.Equal(new JobTimes(7, 7, 21), JobTimes.Usual);
        Assert.Equal((5, 15, 10, 20, 1), (settings.Get(GardenSettings.MapSteps), settings.TurnStep(), settings.Get(GardenSettings.CopyGap), settings.Get(GardenSettings.MapUndo), settings.Get(GardenSettings.MapUndoFor)));
        Assert.Equal((12, 14, 3, 8), (settings.Get(GardenSettings.UseThisSeason), settings.Get(GardenSettings.ToPantryWithin), settings.Get(GardenSettings.ListsShow), settings.Get(GardenSettings.ListsPast)));
        Assert.Equal((16, 2.0, 60.0), (settings.Get(GardenSettings.ForecastDays), settings.Get(GardenSettings.PantryWait).TotalSeconds, settings.Get(GardenSettings.NoticesLook).TotalSeconds));
    }

    [Fact]
    public void Each_is_where_its_used_and_only_whoever_runs_foyer_has_the_servers()
    {
        Assert.All(GardenSettings.All, s => Assert.True(s.Read(s.Usual) == s.Usual && s.Id.StartsWith("potager.", StringComparison.Ordinal) && s.Group.Length > 0, s.Id));
        Assert.Equal(GardenSettings.All.Count, GardenSettings.All.Select(s => s.Id).Distinct().Count());
        Assert.Equal(["potager.forecast_days", "potager.pantry_wait", "potager.notices_look"], GardenSettings.All.Where(s => s.Highest == SettingLevel.Platform).Select(s => s.Id));
        Assert.Equal(["potager.lists_show", "potager.lists_past"], GardenSettings.All.Where(s => s.Lowest == SettingLevel.Person).Select(s => s.Id));
        // Never told later than the box makers' quarter.
        Assert.Equal(25, GardenSettings.LowMark.Least);
    }

    [Fact, Setting("potager.low_mark"), Setting("potager.fill_sooner"), Setting("potager.hot_day")]
    public void A_box_is_filled_by_the_homes_own_low_mark_days_ahead_and_hot_day()
    {
        var day = new DateOnly(2026, 11, 30);
        var now = day.AddDays(5).ToDateTime(TimeOnly.MinValue);
        Level At(ISettings when, double? hottest = null, int hotOn = 9) => Reservoir.Estimate(new(2.4 * 1.2, 300, 1.2), [new(new(2026, 8, 1), new(2026, 12, 1))],
            Enumerable.Range(0, 30).Select(d => new WaterDay(day.AddDays(d), 5.5, 0, d == hotOn ? hottest : 20)), _ => null, day.ToDateTime(TimeOnly.MinValue), now, when: when.Filling());
        var usual = At(new Chosen()).FillBy!.Value;
        Assert.Equal(day.AddDays(10), usual);
        Assert.Equal((usual.AddDays(1), usual.AddDays(-2)), (At(new Chosen((GardenSettings.FillSooner, 0))).FillBy, At(new Chosen((GardenSettings.FillSooner, 3))).FillBy));
        var half = At(new Chosen((GardenSettings.LowMark, 50)));
        Assert.True(half.FillBy < usual && !half.Low);
        // Well again is as far above the mark as it was.
        Assert.False(Reservoir.IsWell(new(0.6, null, null, null, null, null, false, false, LowFrom: 0.5), 0, Today));
        Assert.True(Reservoir.IsWell(new(0.4, null, null, null, null, null, false, false), 0, Today));
        Assert.Equal((null, day.AddDays(10)), (At(new Chosen(), 33, 10).Hot, At(new Chosen((GardenSettings.HotDay, 32)), 33, 10).Hot));
    }

    [Fact, Setting("potager.look_again"), Setting("potager.nearly_ready"), Setting("potager.last_weeks")]
    public void Jobs_come_when_the_home_has_them_come()
    {
        var id = Guid.NewGuid();
        IReadOnlyList<DueJob> Due(ISettings settings, PlantToPick? pick = null, PlantToSow? sow = null) => JobRules.Due([], sow is null ? [] : [sow], pick is null ? [] : [pick], new Dictionary<JobKey, DateOnly>(), Today, times: settings.Times());
        PlantToPick picked = new(id, "Tomatoes", null, Today.AddDays(-20), Today.AddDays(-5)), soon = new(id, "Tomatoes", null, Today.AddDays(10), null);
        Assert.Empty(Due(new Chosen(), picked));
        Assert.Single(Due(new Chosen((GardenSettings.LookAgain, 5)), picked));
        Assert.Empty(Due(new Chosen(), soon));
        Assert.Single(Due(new Chosen((GardenSettings.NearlyReady, 10)), soon));
        // Until 31 January, sixteen days off.
        PlantToSow corn = new(id, "Corn", false, new(9, 1), null, null, null);
        Assert.True(Due(new Chosen(), sow: corn).Single().Pressing);
        Assert.False(Due(new Chosen((GardenSettings.LastWeeks, 7)), sow: corn).Single().Pressing);
        Assert.StartsWith("Last weeks", PlantingAdvice.For(new(new(9, 1), Frost.Unspecified, Start.Direct), PlantingWeather.None, Today, 42)!.Why, StringComparison.Ordinal);
        Assert.StartsWith("Until", PlantingAdvice.For(new(new(9, 1), Frost.Unspecified, Start.Direct), PlantingWeather.None, Today, 42, 7)!.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void Seed_harvests_and_copies_go_by_the_homes_own()
    {
        Assert.Equal((Freshness.UseThisSeason, Freshness.Good), (SeedRules.Age(Today.AddMonths(8), Today), SeedRules.Age(Today.AddMonths(8), Today, 6)));
        Assert.Equal((false, true), (HarvestRules.ForPantry(Today.AddDays(-20), Today), HarvestRules.ForPantry(Today.AddDays(-20), Today, 30)));
        Assert.Equal(["today or yesterday", "in the last week", "in the last two weeks", "in the last 30 days"], new[] { 1, 7, 14, 30 }.Select(HarvestRules.Lately));
        Rect bed = new(200, 200, 100, 100, 0);
        Assert.Equal((310, 340), (Copies.Places(bed, [bed], 900, 900, 1)[0].X, Copies.Places(bed, [bed], 900, 900, 1, 40)[0].X));
    }

    [Fact, Setting("potager.pantry_wait")]
    public void Mise_is_waited_for_as_long_as_was_chosen()
    {
        foreach (var (settings, seconds) in new[] { (new Chosen(), 2), (new Chosen((GardenSettings.PantryWait, TimeSpan.FromSeconds(3))), 3) })
        {
            using var client = new HttpClient();
            _ = new Links.MisePantry(client, null!, settings, NullLogger<Links.MisePantry>.Instance);
            Assert.Equal(seconds, client.Timeout.TotalSeconds);
        }
    }

    [Fact, Setting("potager.notices_look")]
    public async Task Notifications_are_looked_for_as_often_as_was_chosen()
    {
        async Task<IReadOnlyList<TimeSpan>> PeriodsAsync(ISettings settings)
        {
            var clock = new Timers();
            using var worker = new Notifications.NoticeWorker(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), clock, settings, NullLogger<Notifications.NoticeWorker>.Instance);
            await worker.StartAsync(TestContext.Current.CancellationToken);
            await worker.StopAsync(TestContext.Current.CancellationToken);
            return clock.Periods;
        }

        Assert.Equal([TimeSpan.FromMinutes(1)], await PeriodsAsync(new Chosen()));
        Assert.Equal([TimeSpan.FromMinutes(5)], await PeriodsAsync(new Chosen((GardenSettings.NoticesLook, TimeSpan.FromMinutes(5)))));
    }

    /// <summary>What timers are asked for, none of which go off.</summary>
    private sealed class Timers : TimeProvider
    {
        public List<TimeSpan> Periods { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Periods.Add(period);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }
}
