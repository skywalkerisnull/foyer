using System.Globalization;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>What must hold for the invented figures to be believable. Run before anything is sent; any problem stops the tool.</summary>
internal static class HouseholdChecks
{
    /// <summary>The least and most a whole month may come to, in dollars. Spending is given as positive.</summary>
    public static readonly IReadOnlyList<(DemoCategory Category, int Least, int Most)> MonthlyBands =
    [
        (Catalogue.Groceries, 1_000, 1_450),
        (Catalogue.EatingOut, 400, 1_500),
        (Catalogue.Fuel, 120, 400),
        (Catalogue.Phone, 179, 179),
        (Catalogue.HealthInsurance, 368, 368),
        (Catalogue.Subscriptions, 30, 31),
        (Catalogue.Fitness, 139, 210),
        (Catalogue.Salary, 12_600, 16_400),
        (Catalogue.RentReceived, 1_119, 2_240),
        (Catalogue.Clothing, 0, 1_000),
        (Catalogue.Hobbies, 0, 700),
        (Catalogue.Holidays, 0, 3_500),
    ];

    public static IReadOnlyList<string> Problems(Household household) =>
    [
        .. Dates(household), .. LowestBalances(household), .. CardPayments(household), .. Transfers(household), .. Suggestions(household),
        .. Interest(household), .. Months(household), .. Draft(household), .. Descriptions(household),
    ];

    private static string Money(long cents) => (cents / 100m).ToString("N2", CultureInfo.InvariantCulture);

    private static IEnumerable<string> Dates(Household h) =>
        h.Entries.Where(e => e.Date < h.Start || e.Date > h.Today).Select(e => $"A transaction is dated {e.Date:yyyy-MM-dd}, outside the history.")
            .Concat(h.Accounts.SelectMany(a => a.Values.Keys.Concat(a.Statements.Keys)).Where(d => d < h.Start || d > h.Today).Select(d => $"A value is dated {d:yyyy-MM-dd}, outside the history."));

    private static IEnumerable<string> LowestBalances(Household h)
    {
        foreach (var (key, least) in new[] { (Joint, 150_00L), (First, 150_00L), (Second, 150_00L), (Rainy, 0L), (Offset, 0L), (OldSaver, 0L), (Card, -6_000_00L) })
        {
            // With and without the draft: the figures stay sound whichever way the owner decides.
            foreach (var withDraft in new[] { false, true })
            {
                var (date, cents) = h.DailyBalances(key, withDraft).MinBy(b => b.Cents);
                if (cents < least) yield return $"{key} falls to {Money(cents)} on {date:yyyy-MM-dd}.";
            }
        }
    }

    private static IEnumerable<string> CardPayments(Household h)
    {
        var closing = h.DailyBalances(Card).ToDictionary(b => b.Date, b => b.Cents);
        var payments = h[Card].Entries.Where(e => e.IsTransfer).ToList();
        if (payments.Count < 18) yield return $"The card is paid only {payments.Count} times.";
        foreach (var payment in payments)
        {
            var owed = closing.GetValueOrDefault(payment.Date.AddDays(-1), h[Card].OpeningCents);
            if (owed + payment.Cents != 0) yield return $"The card payment on {payment.Date:yyyy-MM-dd} leaves {Money(owed + payment.Cents)}.";
        }
    }

    private static IEnumerable<string> Transfers(Household h)
    {
        foreach (var entry in h.Entries.Where(e => e.OtherHalf is not null))
        {
            var other = entry.OtherHalf!;
            if (other.OtherHalf != entry || other.Cents != -entry.Cents || other.Account == entry.Account
                || Math.Abs(other.Date.DayNumber - entry.Date.DayNumber) > 1 || entry.Route != Route.Imported)
            {
                yield return $"The transfer of {Money(entry.Cents)} on {entry.Date:yyyy-MM-dd} doesn't have two equal sides.";
            }
        }

        foreach (var entry in h.Entries.Where(e => e.IsTransfer && e.Category is not null)) yield return $"The transfer on {entry.Date:yyyy-MM-dd} has a category.";
    }

    /// <summary>What isn't linked and looks like a transfer to Prospera is only what was left for the owner to confirm.</summary>
    private static IEnumerable<string> Suggestions(Household h)
    {
        var free = h.Loaded.Where(e => h[e.Account].ClosedOn is null && (!e.IsTransfer || e.LeaveUnlinked)).ToList();
        var into = free.Where(e => e.Cents > 0).ToLookup(e => e.Cents);
        foreach (var paid in free.Where(e => e.Cents < 0))
        {
            foreach (var received in into[-paid.Cents].Where(r => r.Account != paid.Account && Math.Abs(r.Date.DayNumber - paid.Date.DayNumber) <= 3))
            {
                if (!paid.LeaveUnlinked || !received.LeaveUnlinked) yield return $"{paid.Description} on {paid.Date:yyyy-MM-dd} looks like a transfer and isn't one.";
            }
        }
    }

    /// <summary>Works each charge out again from the finished ledgers, apart from the code that made it.</summary>
    private static IEnumerable<string> Interest(Household h)
    {
        var offset = h.DailyBalances(Offset).ToDictionary(b => b.Date, b => b.Cents);
        foreach (var loan in h.Accounts.Where(a => a.Terms is not null))
        {
            var closing = h.DailyBalances(loan.Key).ToDictionary(b => b.Date, b => b.Cents);
            var charges = loan.Entries.Where(e => e.Description == "INTEREST CHARGED").ToDictionary(e => e.Date, e => -e.Cents);
            for (var from = h.Start; from.AddMonths(1) <= h.Today; from = from.AddMonths(1))
            {
                var to = from.AddMonths(1);
                Int128 units = 0;
                for (var d = from; d < to; d = d.AddDays(1))
                {
                    var owed = -closing[d] - (loan.Key == HomeLoan ? Math.Max(0, offset[d]) : 0);
                    units += (Int128)Math.Max(0, owed) * loan.Terms!.RateOn(d);
                }

                var expected = (long)((units * 2 + 3_650_000) / 7_300_000);
                if (!charges.Remove(to, out var charged) || charged != expected) yield return $"{loan.Name}'s interest on {to:yyyy-MM-dd} is {Money(charged)}, not {Money(expected)}.";
            }

            if (charges.Count > 0) yield return $"{loan.Name} is charged interest on another day.";
        }

        foreach (var (key, amount) in new[] { (HomeLoan, 3_300_00L), (CarLoan, 600_00L) })
        {
            var terms = h[key].Terms!;
            foreach (var rate in terms.Rates.Where(r => r.From <= h.Today))
            {
                var owed = -(rate.From == h.Start ? h[key].OpeningCents : h[key].BalanceOn(rate.From.AddDays(-1)));
                var months = (terms.TermEnds.Year - rate.From.Year) * 12 + terms.TermEnds.Month - rate.From.Month;
                if (InterestMeter.MinimumRepayment(owed, rate.BasisPoints, months) > amount) yield return $"{h[key].Name}'s repayment is under the minimum from {rate.From:yyyy-MM-dd}.";
            }
        }
    }

    private static IEnumerable<string> Months(Household h)
    {
        for (var month = h.Start; month.AddMonths(1) <= h.Today; month = month.AddMonths(1))
        {
            // Bands are about the spending, so what is still without a category counts where it belongs: all of it is known to the rules or old.
            var totals = h.Entries.Where(e => e.Route != Route.Manual && e.Date >= month && e.Date < month.AddMonths(1) && e.Category is not null)
                .GroupBy(e => e.Category!).ToDictionary(g => g.Key, g => Math.Abs(g.Sum(e => e.Cents)));
            foreach (var (category, least, most) in MonthlyBands)
            {
                var total = totals.GetValueOrDefault(category);
                var recent = month.AddMonths(1) > h.Today.AddDays(-42);
                if ((total < least * 100L && !recent) || total > most * 100L) yield return $"{category.Name} comes to {Money(total)} in {month:yyyy-MM}.";
            }
        }
    }

    private static IEnumerable<string> Draft(Household h)
    {
        var rows = h.Draft.Rows;
        var seen = rows.Where(r => r.Route == Route.Imported).ToHashSet();
        var added = rows.Where(r => r.Route == Route.Draft && r != h.Draft.PossibleDuplicate).ToList();
        if (seen.Count != 3 || added.Count != HouseholdBuilder.DraftNewRows) yield return $"The draft has {seen.Count} rows already imported and {added.Count} new ones.";
        var plumber = h[Joint].Entries.Where(e => e.Route == Route.Manual).ToList();
        if (plumber.Count != 1 || plumber[0].Cents != h.Draft.PossibleDuplicate.Cents) yield return "The draft has no single entry to repeat.";

        // Its running balance only follows when nothing Prospera has is missing between its rows.
        if (h[Joint].Entries.Any(e => e.Route == Route.Imported && !seen.Contains(e) && e.Date >= rows[0].Date && h[Joint].Entries.IndexOf(e) > h[Joint].Entries.IndexOf(rows[0])))
        {
            yield return "The draft leaves out a row between its own.";
        }

        foreach (var row in added.Append(h.Draft.PossibleDuplicate))
        {
            var similar = h[Joint].Entries.Count(e => e.Route != Route.Draft && !seen.Contains(e) && e.Cents == row.Cents && Math.Abs(e.Date.DayNumber - row.Date.DayNumber) <= 3);
            if (similar != (row == h.Draft.PossibleDuplicate ? 1 : 0)) yield return $"{row.Description} in the draft would be taken for {similar} other transactions.";
        }
    }

    /// <summary>Prospera shortens long numbers in descriptions as if they were account numbers, and the file would no longer match.</summary>
    private static IEnumerable<string> Descriptions(Household h) =>
        h.Entries.Where(e => e.Description.Count(char.IsAsciiDigit) >= 6 || e.Description.Contains(',') && e.Route != Route.Manual).Select(e => $"{e.Description} would be changed by an import.");
}
