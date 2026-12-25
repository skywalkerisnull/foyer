using Prospera.Contracts.V1;

namespace Prospera.DemoData;

internal enum AccountKey
{
    Joint, First, Second, Rainy, Card, HomeLoan, Offset, Home, Unit, UnitLoan, Car, CarLoan, FirstSuper, SecondSuper, Funds, OldSaver,
}

/// <summary>How a transaction reaches Prospera.</summary>
internal enum Route
{
    /// <summary>In a bank file that is confirmed.</summary>
    Imported,
    /// <summary>Added by hand.</summary>
    Manual,
    /// <summary>Only in the draft file left for the owner to decide on, so not in the account.</summary>
    Draft,
}

internal sealed record DemoCategory(string Group, string Name, CategoryKind Kind = CategoryKind.Spending);

/// <summary>A category for descriptions that contain some text, on one account when <paramref name="Account"/> is given.</summary>
internal sealed record DemoRule(string Text, DemoCategory Category, AccountKey? Account = null);

/// <summary>One transaction.</summary>
internal sealed class Entry(AccountKey account, DateOnly date, long cents, string description, DemoCategory? category = null, Route route = Route.Imported)
{
    public AccountKey Account => account;
    public DateOnly Date => date;
    public long Cents => cents;
    public string Description => description;
    public Route Route { get; set; } = route;
    /// <summary>What it should end up in; null leaves it without a category.</summary>
    public DemoCategory? Category { get; set; } = category;
    /// <summary>The other side, when both accounts have transactions.</summary>
    public Entry? OtherHalf { get; set; }
    /// <summary>The account at the other end, when its balance comes from values.</summary>
    public AccountKey? TransferTo { get; init; }
    /// <summary>A transfer whose two sides are left for the owner to confirm.</summary>
    public bool LeaveUnlinked { get; set; }
    public bool IsTransfer => OtherHalf is not null || TransferTo is not null;
}

internal sealed class DemoAccount
{
    public required AccountKey Key { get; init; }
    public required string Name { get; init; }
    public string Institution { get; init; } = "";
    public required AccountKind Kind { get; init; }
    public string LastFour { get; init; } = "";
    /// <summary>The first person's share in basis points; the second has the rest.</summary>
    public required int FirstShare { get; init; }
    public long OpeningCents { get; init; }
    public DateOnly? ClosedOn { get; init; }
    public LoanTerms? Terms { get; init; }
    /// <summary>What the account is worth from each date; empty when its balance comes from transactions.</summary>
    public SortedDictionary<DateOnly, long> Values { get; } = [];
    /// <summary>Statement balances to record beside the calculated ones.</summary>
    public SortedDictionary<DateOnly, long> Statements { get; } = [];
    /// <summary>In the order the bank has them.</summary>
    public List<Entry> Entries { get; } = [];
    public bool HasTransactions => Values.Count == 0;

    /// <summary>What Prospera should show at the end of a date.</summary>
    public long BalanceOn(DateOnly date) => HasTransactions
        ? OpeningCents + Entries.Where(e => e.Route != Route.Draft && e.Date <= date).Sum(e => e.Cents)
        : Values.Last(v => v.Key <= date).Value;
}

/// <summary>The whole invented household, before any of it is sent.</summary>
internal sealed class Household
{
    public required DateOnly Start { get; init; }
    public required DateOnly Today { get; init; }
    public required IReadOnlyList<DemoAccount> Accounts { get; init; }
    /// <summary>The bank file left as a draft.</summary>
    public required DraftFile Draft { get; init; }
    /// <summary>The one statement recorded wrong on purpose.</summary>
    public required (AccountKey Account, DateOnly Date) WrongStatement { get; init; }

    public DemoAccount this[AccountKey key] => Accounts[(int)key];
    public IEnumerable<Entry> Entries => Accounts.SelectMany(a => a.Entries);
    public IEnumerable<Entry> Loaded => Entries.Where(e => e.Route != Route.Draft);
    public long NetWorthCents => Accounts.Where(a => a.ClosedOn is null).Sum(a => a.BalanceOn(Today));

    /// <summary>The balance after each day's last transaction, from the first day to today.</summary>
    public IEnumerable<(DateOnly Date, long Cents)> DailyBalances(AccountKey key, bool withDraft = false)
    {
        // The draft's plumber is the manual entry over again, so with the draft, the manual one doesn't count.
        var byDay = this[key].Entries.Where(e => withDraft ? e.Route != Route.Manual : e.Route != Route.Draft).ToLookup(e => e.Date, e => e.Cents);
        var balance = this[key].OpeningCents;
        for (var d = Start; d <= Today; d = d.AddDays(1)) yield return (d, balance += byDay[d].Sum());
    }
}

/// <summary>The newest file for Joint everyday: rows Prospera has, one it may have, and new ones, in the bank's order.</summary>
internal sealed record DraftFile(string FileName, IReadOnlyList<Entry> Rows, Entry PossibleDuplicate, long BalanceBefore);
