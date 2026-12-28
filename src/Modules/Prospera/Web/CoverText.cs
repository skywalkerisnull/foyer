using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What pages say of an account that won't cover what is due from it.</summary>
public static class CoverText
{
    private const int MostNamed = 3;

    /// <summary>"Bills holding is $364.41 short for Home insurance on 14 Jan."</summary>
    public static string Short(AccountShortfall shortfall, string account)
    {
        // What was due before it ran out is paid. The largest say the most when there are many.
        var unpaid = shortfall.Counted.Where(d => d.AmountCents < 0 && d.CountedOn.ToDay() >= shortfall.ShortFrom.ToDay()).ToList();
        var named = unpaid.Count <= MostNamed ? unpaid : [.. unpaid.OrderBy(d => d.AmountCents).Take(MostNamed).OrderBy(d => d.Due.ToDay())];
        // Not that it was due, or is: that depends on where whoever reads it is.
        IEnumerable<string> words = named.Select(d => d.Late ? $"{d.Name}, due on {BudgetText.Day(d.Due.ToDay())}" : $"{d.Name} on {BudgetText.Day(d.Due.ToDay())}");
        if (unpaid.Count > named.Count) words = words.Append($"{unpaid.Count - named.Count} more");
        return $"{account} is {MoneyText.Format(shortfall.ShortCents)} short for {AccountText.List([.. words])}.";
    }

    /// <summary>When money next comes in, and what should have by now.</summary>
    /// <param name="ahead">How many days were looked at: <see cref="ProsperaSettings.SafeWindow"/>.</param>
    public static string TopUp(AccountShortfall shortfall, int ahead)
    {
        var next = shortfall.NextTopUp is { } topUp ? $"Its next top-up is {MoneyText.Format(topUp.AmountCents)} on {BudgetText.Day(topUp.Due.ToDay())}." : $"No top-up is planned in the next {SpanText.Next(ahead)}.";
        return string.Join(' ', shortfall.Awaited.Select(d => d.EnteredOn is not null ? $"{d.Name} ({MoneyText.Format(d.AmountCents)}) is entered for {BudgetText.Day(d.EnteredOn.ToDay())}, so it isn't counted yet." : d.OtherAccountHasIt
            ? $"{d.Name} ({MoneyText.Format(d.AmountCents)}) was sent and isn't here yet, so it isn't counted."
            : $"{d.Name} ({MoneyText.Format(d.AmountCents)}), due on {BudgetText.Day(d.Due.ToDay())}, hasn't been seen, so it isn't counted.").Append(next));
    }
}
