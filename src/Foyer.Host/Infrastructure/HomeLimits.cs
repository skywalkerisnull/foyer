using System.Collections.Concurrent;
using Foyer.Host.Home;

namespace Foyer.Host.Infrastructure;

/// <summary>How much one home may use in a day, so that it can't use up what every home here shares. At nought there's no such limit, as for a home that runs alone (<see cref="ManyHomes"/>).</summary>
internal static class HomeLimits
{
    public const string Group = "Limits for each home";

    private static Setting<int> ADay(string id, string key, string title, string description, int most) =>
        Setting.Number(id, key, title, description, 0, 0, most) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = Group, Measure = "a day", NoneIsOff = true };

    public static Setting<int> ModelsADay { get; } = ADay("home.models_a_day", "Home:ModelsADay", "AI models: most a home may ask in a day", "Lumen's answers and the parts' own questions together, over and above the limits each has. Then not until tomorrow.", 10_000);
    public static Setting<int> FetchesADay { get; } = ADay("home.fetches_a_day", "Home:FetchesADay", "Most a home may have fetched in a day",
        "Calendars, weather, banks, recipes and shops, each time one is asked. Then not until midnight UTC, and the last that came is used. Each container counts for itself, and begins again when it's restarted.", 100_000);

    public static IReadOnlyList<Setting> All { get; } = [RequestLimits.Home, RequestLimits.AtOnce, DatabaseSettings.QuestionLongest, ModelsADay, FetchesADay];
}

/// <summary>A home has had all that it may fetch in a day. To whoever asked it's as if the other side were away, which they know what to do about.</summary>
internal sealed class FetchedEnoughException() : HttpRequestException("This home has fetched as much as it may today.");

/// <summary>What each home has fetched today, by UTC's day. In memory: it's against a home that fetches without end, and a few more after a restart does no harm.</summary>
internal sealed partial class FetchedToday(ISettings settings, TimeProvider clock, ILogger<FetchedToday> log)
{
    private sealed class Count(DateOnly day)
    {
        public readonly DateOnly Day = day;
        public int Asked;
    }

    private readonly ConcurrentDictionary<Guid, Count> counts = new();

    public void Take(Guid home)
    {
        if (settings.Get(HomeLimits.FetchesADay) is not (> 0 and var most)) return;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var now = Interlocked.Increment(ref counts.AddOrUpdate(home, _ => new(today), (_, was) => was.Day == today ? was : new(today)).Asked);
        if (now <= most) return;
        if (now == most + 1) Enough(log, most);
        throw new FetchedEnoughException();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "This home has fetched {Most} times today, which is as much as it may")]
    private static partial void Enough(ILogger log, int most);
}

/// <summary>Counts a call before it's made (<see cref="EveryWayOut"/> says which). The installation's own isn't any home's.</summary>
internal sealed class CountsFetches(FetchedToday fetched, Func<Uri, bool> ours) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (CurrentHome.IdOrNone is { } home && request.RequestUri is { } to && !ours(to)) fetched.Take(home);
        return base.SendAsync(request, cancellationToken);
    }
}
