using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Flows;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>A length of time that the money flow can be of, besides from one pay to the next.</summary>
/// <param name="Slug">As the address, the cookie and the setting have it.</param>
/// <param name="Name">In the menu.</param>
/// <param name="Last">The one that ends today. Of the calendar month, the present one.</param>
/// <param name="Next">As long a time from today.</param>
/// <param name="Before">The one before one that is shown, for whoever can't see the arrow. A calendar month has its name.</param>
/// <param name="After">The one after.</param>
internal sealed record FlowLength(string Slug, string Name, FlowPeriod Period, string Last, string Next = "", string Before = "", string After = "");

/// <summary>Which there are, and which one the page opens on: the one last chosen in its menu, kept in a cookie for this browser as <see cref="PeopleInGraphs"/> is.</summary>
internal static class FlowPeriods
{
    /// <summary>In the menu's order.</summary>
    public static readonly IReadOnlyList<FlowLength> All =
    [
        new("5-weeks", "5 weeks", FlowPeriod.FiveWeeks, "Last 5 weeks", "Next 5 weeks", "The 5 weeks before", "The 5 weeks after"),
        new("to-date", "A month to today", FlowPeriod.MonthToDate, "Month to today", "Month from today", "The month before", "The month after"),
        new("28-days", "28 days", FlowPeriod.FourWeeks, "Last 28 days", "Next 28 days", "The 28 days before", "The 28 days after"),
        new("month", "Calendar month", FlowPeriod.Month, "This month"),
    ];

    public static FlowLength? Find(string? slug) => All.FirstOrDefault(l => l.Slug == slug);

    /// <summary>Null for a pay cycle.</summary>
    public static FlowLength? Of(GetFlowResponse flow) => All.FirstOrDefault(l => l.Period == flow.Period);

    public static FlowLength OpensOn(ISettings settings, HttpContext context) => Find(settings.Get(ProsperaSettings.FlowOpens, context)) ?? All[0];

    /// <summary>The recurring income whose pays were last chosen in the menu; empty where that was a length. It is a record of the home's and no value of the setting's, which goes on to the person's own.</summary>
    public static string PayIn(HttpContext context) => Guid.TryParse(context.Request.Cookies[ProsperaSettings.FlowOpens.Cookie!], out var id) ? id.ToString() : "";

    /// <summary>A length's slug or an income's id: only what kind it is and never its dates, so the page opens on the one that ends today.</summary>
    public static void Save(HttpContext context, string chosen) => context.Response.Cookies.Append(ProsperaSettings.FlowOpens.Cookie!, chosen,
        new() { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, IsEssential = true });
}

/// <summary>Which time the money flow page is of, as its address says it.</summary>
/// <param name="Slug">A <see cref="FlowLength"/>'s; empty for a pay's, and for the page as it opens.</param>
/// <param name="Pay">The recurring income whose pays it goes from and to.</param>
/// <param name="Date">A day in it, and the last day of one that ends on a date.</param>
/// <param name="Day">For a month to a date, the day of the month they end on, where the date's own isn't that.</param>
internal sealed record FlowTime(string Slug = "", string Pay = "", DateOnly? Date = null, int Day = 0)
{
    /// <summary>One that has <paramref name="latest"/> in it: the page as it opens where that is sure to, otherwise that day's month.</summary>
    /// <param name="pay">What <see cref="FlowPeriods.PayIn"/> says. Where its present cycle began isn't known here.</param>
    public static FlowTime With(DateOnly latest, DateOnly today, FlowLength opensOn, string pay) =>
        pay.Length == 0 && latest >= (opensOn.Period == FlowPeriod.Month ? new(today.Year, today.Month, 1) : today.AddDays(-27)) ? new() : new(Date: latest);

    /// <summary>What Foyer's switcher comes back to: a time that isn't over, whatever day it is by then. Null where the address itself will do.</summary>
    /// <param name="pay">The income asked for, if any. One that has ended was only looked at, so it is the page as it opens.</param>
    /// <param name="kept">What <see cref="FlowPeriods.PayIn"/> says. The page opens on it by itself, and knows when it has ended.</param>
    public static FlowTime? ToComeBackTo(GetFlowResponse flow, string pay, string kept) =>
        !flow.Ongoing ? null : pay.Length > 0 ? pay == kept || flow.Pays.Any(p => p.ItemId == pay && p.Past) ? new() : new("", pay) : new(FlowPeriods.Of(flow)?.Slug ?? "");

    /// <summary>What an address asks for. A date alone is its calendar month, as it was before there were other lengths, and nothing is what the page opens on. What can't be read is left out.</summary>
    /// <param name="opensOnPay">Before <paramref name="opensOn"/>, where one is kept.</param>
    public static FlowTime Read(string? period, string? pay, string? date, string? day, FlowLength opensOn, string opensOnPay = "")
    {
        DateOnly? on = DayText.TryParse(date, out var read) && read.Year >= Fields.EarliestYear ? read : null;
        if (Guid.TryParse(pay, out var id)) return new("", id.ToString(), on);
        if (opensOnPay.Length > 0 && on is null && FlowPeriods.Find(period) is null) return new("", opensOnPay);
        var length = FlowPeriods.Find(period) ?? (on is null ? opensOn : FlowPeriods.All.Single(l => l.Period == FlowPeriod.Month));
        return new(length.Slug, "", on, length.Period == FlowPeriod.MonthToDate && on is { } end && int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 31 && FlowDates.EndsOn(end, number) ? number : 0);
    }

    /// <summary>The same time as one that is shown, on whatever day it is opened again. Only a pay cycle that isn't over goes on.</summary>
    public static FlowTime Of(GetFlowResponse flow) => FlowPeriods.Of(flow) is { } length ? new(length.Slug, "", flow.To.ToDay(), flow.DayOfMonth) : new("", flow.PayItemId, flow.Ongoing ? null : flow.To.ToDay());

    public GetFlowRequest Ask() => new() { Period = Pay.Length > 0 ? FlowPeriod.PayCycle : FlowPeriods.Find(Slug)?.Period ?? FlowPeriod.Month, PayItemId = Pay, Date = Date?.ToProto(), DayOfMonth = Day };
}
