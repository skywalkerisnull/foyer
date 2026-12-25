using System.Globalization;

namespace Prospera.DemoData;

/// <summary>Says in words what a household holds.</summary>
internal static class Report
{
    public static string Money(long cents) => (cents < 0 ? "-$" : "$") + (Math.Abs(cents) / 100m).ToString("N2", CultureInfo.InvariantCulture);

    public static string Line(Entry e) => string.Create(CultureInfo.InvariantCulture, $"{e.Date:yyyy-MM-dd} {e.Account} {e.Cents / 100m:0.00} {e.Description}");

    /// <summary>What each budget has safe to spend, and had before.</summary>
    public static void Safe(IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> after, TextWriter output)
    {
        foreach (var (name, cents) in after) output.WriteLine($"  Safe to spend, {name}: {Money(cents)}{(before.GetValueOrDefault(name) == cents ? ", as before" : $", was {Money(before.GetValueOrDefault(name))}")}");
    }

    /// <summary>Everything loaded, in date order.</summary>
    public static IEnumerable<Entry> InOrder(Household h) => h.Loaded.OrderBy(e => e.Date);

    public static void Balances(Household h, TextWriter output)
    {
        foreach (var account in h.Accounts)
        {
            output.WriteLine($"  {account.Name,-26} {(account.ClosedOn is { } closed ? $"closed {closed:yyyy-MM-dd}" : Money(account.BalanceOn(h.Today))),16}");
        }

        output.WriteLine($"  {"Household net worth",-26} {Money(h.NetWorthCents),16}");
    }

    public static void Plan(Household h, TextWriter output)
    {
        var uncategorised = h.Loaded.Count(e => e.Category is null && !e.IsTransfer);
        output.WriteLine($"History from {h.Start:yyyy-MM-dd} to {h.Today:yyyy-MM-dd}: {h.Loaded.Count()} transactions, {uncategorised} of them without a category.");
        output.WriteLine();
        output.WriteLine("Balances today:");
        Balances(h, output);
        output.WriteLine();
        output.WriteLine("Each month, without transfers:");
        for (var month = h.Start; month <= h.Today; month = month.AddMonths(1))
        {
            var entries = h.Loaded.Where(e => !e.IsTransfer && e.Date >= month && e.Date < month.AddMonths(1)).ToList();
            output.WriteLine($"  {month:yyyy-MM}  in {Money(entries.Where(e => e.Cents > 0).Sum(e => e.Cents)),12}  out {Money(entries.Where(e => e.Cents < 0).Sum(e => e.Cents)),13}");
        }

        output.WriteLine();
        output.WriteLine("The first 20 transactions:");
        foreach (var entry in InOrder(h).Take(20)) output.WriteLine($"  {Line(entry)}");
        output.WriteLine();
        output.WriteLine($"Left as a draft, {h.Draft.FileName}:");
        foreach (var row in h.Draft.Rows)
        {
            output.WriteLine($"  {(row.Route == Route.Imported ? "already imported  " : row == h.Draft.PossibleDuplicate ? "possible duplicate" : "new               ")}  {Line(row)}");
        }
    }
}
