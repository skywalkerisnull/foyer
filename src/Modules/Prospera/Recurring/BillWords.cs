using System.Globalization;
using Prospera.Server.Web;

namespace Prospera.Server.Recurring;

/// <summary>What a bill that is coming up is said to be. Last time's amount is always called that, and never what is due.</summary>
internal static class BillWords
{
    private const int MostNamed = 3;

    /// <summary>A bank's words with capitals as people type them.</summary>
    public static string NameOf(string matchText) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(matchText.ToLowerInvariant());

    /// <summary>"It was $1,240.00 last time, on 12 January 2026."</summary>
    public static string LastTime(LastPayment last) => $"It was {MoneyText.Format(Math.Abs(last.Cents))} last time, on {last.On.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}.";

    /// <summary>The title and the body for one.</summary>
    public static (string Title, string Body) One(ComingBill bill, DateOnly today)
    {
        var title = $"{bill.Name} is {(bill.IsLikely ? "likely " : "")}due {When(bill, today)}";
        // Only a fixed amount somebody gave is said to be what it comes to.
        var planned = bill.IsLikely || bill.Varies && bill.Last is not null || bill.Last is { } same && Math.Abs(same.Cents) == bill.PlannedCents ? null
            : $"{(bill.Varies ? "About " : "")}{MoneyText.Format(bill.PlannedCents)}.";
        return (title, string.Join(' ', new[] { planned, bill.Last is { } last ? LastTime(last) : null, bill.IsLikely ? "Prospera found it in your transactions. Open it to add it, or say it isn't a bill." : null }.OfType<string>()));
    }

    /// <summary>The title and the body for several, by date.</summary>
    public static (string Title, string Body) Several(IReadOnlyList<ComingBill> bills, DateOnly today)
    {
        var named = bills.Take(MostNamed).Select(b => $"{b.Name} {(b.IsLikely ? "(likely) " : "")}{When(b, today)}, {Amount(b)}").ToList();
        if (bills.Count > MostNamed) named.Add($"and {bills.Count - MostNamed} more");
        return ($"{bills.Count} bills are coming up", string.Join("; ", named) + ".");
    }

    private static string Amount(ComingBill bill) => (bill.IsLikely || bill.Varies) && bill.Last is { } last ? $"{MoneyText.Format(Math.Abs(last.Cents))} last time" : $"{(bill.Varies ? "about " : "")}{MoneyText.Format(bill.PlannedCents)}";

    private static string When(ComingBill bill, DateOnly today)
    {
        var about = bill.IsLikely || bill.Frequency.IsSeldom();
        var left = bill.Due.DayNumber - today.DayNumber;
        var day = left switch { 0 => "today", 1 => "tomorrow", _ => bill.Due.ToString("d MMMM", CultureInfo.InvariantCulture) };
        return about ? $"around {day}" : left > 1 ? $"on {day}" : day;
    }
}
