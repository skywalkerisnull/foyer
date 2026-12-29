using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What can be said about how much a budget can spend.</summary>
internal enum SafeView
{
    /// <summary>What can be spent until the next pay.</summary>
    Safe,
    /// <summary>What the accounts can spare over the days it looks at, as no pay is known in them.</summary>
    Spare,
    /// <summary>No pay, nothing due and no envelopes: only what the accounts hold.</summary>
    NotSetUp,
}

/// <summary>Whether a budget's figure is safe to spend, and how it is said.</summary>
internal static class SafeText
{
    private const int MostNamed = 3;

    public static SafeView View(SafeToSpend safe) => safe.Basis switch
    {
        SafeToSpendBasis.NextPay => SafeView.Safe,
        SafeToSpendBasis.NoPay => SafeView.Spare,
        _ => SafeView.NotSetUp,
    };

    /// <summary>What the figure is, as it goes on after the amount: "safe to spend".</summary>
    public static string Is(SafeToSpend safe) => safe.SafeCents < 0 ? "short" : View(safe) == SafeView.Safe ? "safe to spend" : "spare";

    /// <summary>For how long, or by when: "until Thu 31 Dec".</summary>
    /// <param name="ahead">How many days it looks at: <see cref="ProsperaSettings.SafeWindow"/>.</param>
    public static string When(SafeToSpend safe, int ahead) =>
        safe.SafeCents < 0 ? $"by {ShortDay(safe.LowPointOn)}" : View(safe) == SafeView.Spare ? $"over {SpanText.Of(ahead)}, with no pay entered" : DueInToday(safe).Count > 0 ? "today" : $"until {ShortDay(safe.NextPay)}";

    private static string ShortDay(Google.Type.Date day) => day.ToDay().ToString("ddd d MMM", CultureInfo.InvariantCulture);

    /// <summary>The accounts whose latest transaction is older than is usual for them. None while there is no figure to doubt.</summary>
    public static IReadOnlyList<AccountCash> Old(SafeToSpend safe) => View(safe) == SafeView.NotSetUp ? [] : [.. safe.Accounts.Where(a => a.RecordsOld)];

    /// <summary>Whether the forecast has the days since these old records filled in, and so says something else. What has been silent for longer than its averages go back isn't filled in there either.</summary>
    public static bool IsBesideForecast(SafeToSpend safe) => Old(safe).Any(a => a.LatestTransaction is { } latest && safe.AsAt.ToDay().DayNumber - 1 - latest.ToDay().DayNumber <= Forecasts.MissingDays.Most);

    /// <summary>The pays and contributions due today that aren't here yet. The figure is for today until they are.</summary>
    public static IReadOnlyList<BudgetDue> DueInToday(SafeToSpend safe) =>
        View(safe) != SafeView.Safe ? [] : [.. safe.Scheduled.Where(d => d.AmountCents > 0 && d.Kind is RecurringKind.Income or RecurringKind.Transfer && d.Due.Equals(safe.AsAt))];

    /// <summary>In a line, why a figure may be wrong and what it leaves out; empty when there is nothing to say.</summary>
    public static string Doubts(SafeToSpend safe)
    {
        List<string> wrong = [];
        if (Old(safe).Count > 0) wrong.Add("old balances");
        var arrived = safe.Missed.Count(d => d.OtherAccountHasIt);
        if (safe.Missed.Count - arrived is > 0 and var missed && View(safe) != SafeView.NotSetUp) wrong.Add(missed == 1 ? "a missed bill" : $"{missed} missed bills");
        if (arrived > 0 && View(safe) != SafeView.NotSetUp) wrong.Add(arrived == 1 ? "a transfer not seen leaving" : $"{arrived} transfers not seen leaving");
        List<string> all = [];
        if (safe.Awaited.Count > 0) all.Add($"{MoneyText.Format(safe.Awaited.Sum(d => d.AmountCents))} coming in isn't here yet, so it isn't counted.");
        if (wrong.Count > 0) all.Add($"May be wrong: {string.Join(" and ", wrong)}.");
        if (safe.OnClosedAccounts.Count is > 0 and var closed) all.Add($"Leaves out {(closed == 1 ? "1 item on a closed account" : $"{closed} items on closed accounts")}.");
        return string.Join(' ', all);
    }

    /// <summary>What comes in today and isn't here yet; null when nothing does. "Your pay" is for the person's own budget; any other goes by its name.</summary>
    /// <param name="safe">The budget's figures.</param>
    /// <param name="own">Whether it is the budget of whoever is looking.</param>
    /// <param name="clock">The date of whoever is looking. The figure is for the household's today whatever theirs is, so where the two differ this gives the date.</param>
    public static string? Payday(SafeToSpend safe, bool own, PersonClock clock) => DueInToday(safe) switch
    {
        [] => null,
        [{ Kind: RecurringKind.Income } pay] when own => $"Your pay {Pays(pay, clock)}",
        [var one] => $"{one.Name} {Pays(one, clock)}",
        var several => $"{AccountText.List(Named(several, d => d.Name))} are due {On(several, clock)}. They count once they're here.",
    };

    private static string Pays(BudgetDue due, PersonClock clock) => due.EnteredOn is { } on
        ? $"is entered, and counts from {DueText.CountsFrom(on, clock)}." : $"is due {On([due], clock)}. It counts once it's here.";

    /// <summary>"today", or "on Thu 24 Dec" when that isn't their today.</summary>
    private static string On(IReadOnlyList<BudgetDue> dues, PersonClock clock) =>
        dues.All(d => DueText.IsToday(d.Due, d.TimeZone, clock)) ? "today" : $"on {ShortDay(dues[0].Due)}";

    /// <summary>The first few, and how many more there are.</summary>
    public static List<string> Named(IReadOnlyList<BudgetDue> dues, Func<BudgetDue, string> name) =>
        [.. dues.Take(MostNamed).Select(name), .. dues.Count > MostNamed ? [$"{dues.Count - MostNamed} more"] : Array.Empty<string>()];

    /// <summary>In a word or two, that the figure may be out; null when nothing says so.</summary>
    public static string? Doubt(SafeToSpend safe) =>
        safe.Awaited.Count > 0 ? $"{MoneyText.Format(safe.Awaited.Sum(d => d.AmountCents))} isn't here yet"
        : (Old(safe).Count > 0 || safe.Missed.Count > 0) && View(safe) != SafeView.NotSetUp ? "May be wrong"
        : safe.OnClosedAccounts.Count > 0 ? "Leaves something out" : null;

    /// <summary>"Thu 31 Dec", in a row or beside a figure.</summary>
    public static string ShortDay(DateOnly day) => day.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    /// <summary>"Thursday 31 December".</summary>
    public static string LongDay(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    public static string Kind(RecurringKind kind) => kind switch { RecurringKind.Income => "Income", RecurringKind.Bill => "Bill", _ => "Transfer" };

    /// <summary>What is assumed about a payment between budgets that will pay back what isn't bought yet; null when nothing is.</summary>
    public static string? PaysBack(BudgetDue due, HouseholdNames names)
    {
        var what = $"{due.Name} on {BudgetText.Day(due.Due.ToDay())}";
        if (due.ExpectedBackCents > 0 && due.AmountCents < 0)
        {
            return $"{MoneyText.Format(due.ExpectedBackCents)} of {what} should pay back what your envelopes put on {names.AccountName(due.OtherAccountId)} by then, so it isn't taken off twice. "
                + "That goes by the least they put there in a week, of the last four.";
        }

        if (due.ExpectedBackCents > 0)
        {
            return $"{MoneyText.Format(due.ExpectedBackCents)} of {what} should only pay back what is bought for others by then, so it isn't counted. That goes by the most bought in a week, of the last four.";
        }

        return due.ExpectedBackUnknown && names.Account(due.OtherAccountId) is { Kind: AccountKind.CreditCard }
            ? $"{what} may pay back what your envelopes put on that card by then. There aren't four full weeks to go by yet, so all of it is taken off and this may be too low." : null;
    }
}
