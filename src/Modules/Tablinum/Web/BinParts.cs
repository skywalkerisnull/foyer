using System.Globalization;
using System.Security.Claims;
using Tablinum.Bins;
using Tablinum.Contracts.Bins.V1;
using Tablinum.Infrastructure;

namespace Tablinum.Web;

/// <summary>What the bins add to Foyer: the calendar, "Needs a look" and search, through the module's own (ShellParts.cs).</summary>
internal sealed class BinParts(BinClient api, HomeClock clock, ISettings settings)
{
    public const string Page = "/tablinum/bins";
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    public static HomeBin Drawn(BinOnDay b) => new(b.Name, b.Lid, b.Body.Length > 0 ? b.Body : null);
    public static HomeBin Drawn(Bin b) => new(b.Name, b.Lid, b.Body.Length > 0 ? b.Body : null);

    /// <summary>"Monday 11 January", however near.</summary>
    public static string Long(string iso) => Text.Date(iso) is { } d ? d.ToString("dddd d MMMM", Here) : "";

    /// <summary>"tonight", "today", "on Monday 11 January": when they go out, as somebody sees it now.</summary>
    public static string When(BinDay day, DateOnly today) => Text.Date(day.Day) is { } d && d == today ? "Today" : day.OutOn == today.Iso() ? "Tonight" : Long(day.Day);

    public async Task<IReadOnlyList<DatedItem>> DatesAsync(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var night = settings.Get(BinSettings.Calendar) == "night";
        // Shown the night before, the day after the last is wanted too, and there's no more than a calendar's page asks for.
        return [.. (await api.DaysAsync(ct, first.Iso(), last.AddDays(night ? 1 : 0).Iso())).Days.Select(d => Dated(d, night)).Where(i => i.Day >= first && i.Day <= last)];
    }

    internal static DatedItem Dated(BinDay d, bool night) => new(Text.Date(night ? d.OutOn : d.Day)!.Value, null, night ? "Bins out" : "Bins collected",
        $"{BinWords.Which(d.Names, d.IfFull)}. {(night ? $"Collected on {Weekday(d.Day)}" : $"Out {Weekday(d.OutOn)} night")}{(d.PersonName.Length > 0 ? $", {d.PersonName}" : "")}", Page,
        Around: new(AroundKind.Bins, Guid.TryParse(d.PersonId, out var who) ? who : null, GardenWaste: d.Bins.Any(b => b.GardenWaste), Bins: [.. d.Bins.Select(Drawn)]), Kinds: [BinSettings.OnCalendar.Id]);

    private static string Weekday(string iso) => Text.Date(iso)!.Value.ToString("dddd", Here);

    public async Task<IReadOnlyList<AttentionItem>> AttentionAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var (today, asks) = (clock.Today, user.May(TablinumPermissions.Upkeep));
        var found = await api.DaysAsync(ct, today.Iso(), today.AddDays(asks ? 14 : 1).Iso());
        return For(found, settings.Get(BinSettings.Remind) ? settings.Get(BinSettings.RemindAt) : null, clock.Zone, clock.Now, user.May(TablinumPermissions.Done), asks);
    }

    /// <param name="at">When it's said the evening before; null when the home doesn't want it said.</param>
    internal static IReadOnlyList<AttentionItem> For(ListBinDaysResponse found, TimeOnly? at, TimeZoneInfo zone, DateTimeOffset now, bool puts, bool sets) =>
    [
        .. found.Days.Where(d => puts && at is { } time && !d.Out && (d.PersonId.Length == 0 || d.IsMine) && BinReminders.IsTimeOut(Text.Date(d.Day)!.Value, time, zone, now))
            .Select(d => new AttentionItem(d.Names.Length > 0 ? $"Bins out: {Text.InSentence(d.Names)}" : $"Bins out if full: {Text.InSentence(d.IfFull)}", $"Collected on {Weekday(d.Day)}{(d.Names.Length > 0 && d.IfFull.Length > 0 ? $". {d.IfFull} only if full" : "")}", Page, Occasion: d.Day, About: BinWords.About(Text.Date(d.Day)!.Value))),
        .. found.Off.Where(o => sets && o.Asks).Select(o => new AttentionItem($"No bins are collected on {Long(o.Day)}", $"{o.Names}. Say which day instead", $"{Page}/days/{o.Day}", "Say", o.Day, $"bins-ask:{o.Day}")),
    ];

    public async Task<IEnumerable<SearchHit>> FindAsync(Func<string[], bool> has, CancellationToken ct)
    {
        var today = clock.Today;
        return (await api.BinsAsync(ct)).SelectMany(b =>
        {
            var when = b.NextOn.Length > 0 ? $"Next on {Long(b.NextOn)}" : "Not collected just now";
            // What goes where is what somebody looks for with a pizza box in their hand.
            var said = b.Yes.Where(y => has([y])).Select(y => new SearchHit($"{Text.Capital(y)}: {Text.InSentence(BinWords.Bin(b.Name))}", $"{b.Holds}{(b.Holds.Length > 0 ? ". " : "")}{when}", $"{Page}#b-{b.Id}"))
                .Concat(b.No.Where(n => has([n])).Select(n => new SearchHit($"{Text.Capital(n)}: not in the {Text.InSentence(BinWords.Bin(b.Name))}", b.Holds, $"{Page}#b-{b.Id}"))).ToList();
            return said.Count > 0 ? said : has([BinWords.Bin(b.Name), b.Holds, "bins", "rubbish"]) ? [new(BinWords.Bin(b.Name), $"{b.Holds}{(b.Holds.Length > 0 ? ". " : "")}{when}", $"{Page}#b-{b.Id}")] : [];
        });
    }
}

/// <summary>Lids to tap. The first three, and the usual green body (--binbody in Foyer's styles), are from real ones; any other colour can be typed.</summary>
public static class BinColours
{
    public static IReadOnlyList<(string Value, string Name)> Lids { get; } =
    [
        ("#d5224f", "Red"), ("#f2be22", "Yellow"), ("#27b981", "Green"), ("#2f6fc4", "Blue"), ("#7b4fb0", "Purple"), ("#1f5c3d", "Dark green"), ("#7a1f35", "Burgundy"), ("#2b2e30", "Black"), ("#ee7a22", "Orange"),
    ];

    /// <summary>What most homes start with. Each council has its own, so they're only offered.</summary>
    public static IReadOnlyList<(string Name, string Holds, int Weeks, bool Garden)> Usual { get; } = [("Red", "General waste", 1, false), ("Yellow", "Recycling", 2, false), ("Green", "Garden waste", 2, true)];

    public static string Of(string name) => Lids.First(l => l.Name == name).Value;
}
