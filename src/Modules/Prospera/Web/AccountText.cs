using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;

namespace Prospera.Server.Web;

/// <summary>Accounts in words, and each owner's part of one.</summary>
internal static class AccountText
{
    /// <summary>Which balance to use when several transactions are on the last day, as the bank may have run them in another order.</summary>
    public static string SameDay(int count, string where) =>
        $"Leave out anything the bank shows after it.{(count > 1 ? $" There are {count} {(where == "here" ? "here" : $"in {where}")} from that day. Use the balance beside whichever of them the bank ran last." : "")}";


    /// <summary>The kinds, in the order they are offered.</summary>
    public static readonly IReadOnlyList<AccountKind> Kinds = [.. Enum.GetValues<AccountKind>().Where(k => k != AccountKind.Unspecified)];

    public static string Name(AccountKind kind) => kind switch
    {
        AccountKind.CreditCard => "Credit card",
        AccountKind.CarLoan => "Car loan",
        AccountKind.OtherLoan => "Other loan",
        AccountKind.OtherAsset => "Other asset",
        AccountKind.OtherDebt => "Other debt",
        _ => kind.ToString(),
    };

    /// <summary>What changing an account's kind does besides, said in its form.</summary>
    /// <param name="isOffset">Whether it is linked to a loan now, or will be.</param>
    /// <param name="hasLoan">Whether a home loan has its rate and term, without which nothing can be linked to it.</param>
    public static IEnumerable<string> OnKindChange(AccountKind kind, bool isOffset, bool hasLoan)
    {
        if (kind == AccountKind.Transaction && !isOffset) yield return $"To be a loan's offset it needn't change its kind. {(hasLoan ? "Link" : "Add the loan's rate and term, then link")} it to the loan on this account's page.";
        if (isOffset) yield return $"If you change its kind{(kind == AccountKind.Offset ? "" : " to anything but offset")}, its loan counts it as an offset up to last night. To have it count after that, link it again.";
        if (kind is AccountKind.Transaction) yield return "Changing it to anything but a credit card takes it out of its budget and safe to spend. Savings and offset accounts can be counted there again in the budget's settings.";
        if (kind is AccountKind.Savings or AccountKind.Offset) yield return "Changing it to an everyday account puts it in its budget and safe to spend, unless you chose that it isn't.";
    }

    public static string Name(BalanceSource source) => source switch
    {
        BalanceSource.Values => "values you record",
        BalanceSource.Holdings => "what it holds",
        _ => "its transactions",
    };

    /// <summary>The heading an account is listed under.</summary>
    public static string Group(AccountKind kind) => kind switch
    {
        _ when kind.IsDebt() => "Debts",
        AccountKind.Transaction or AccountKind.Savings or AccountKind.Offset => "Everyday and savings",
        AccountKind.Super or AccountKind.Shares => "Super and shares",
        AccountKind.Property or AccountKind.Vehicle => "Property and vehicles",
        _ => "Other assets",
    };

    /// <summary>A date in a row, where the year is only said when it isn't this one: "6 Dec".</summary>
    public static string Day(Google.Type.Date date, DateOnly today) => date.Year == today.Year ? date.ToDay().ToString("d MMM", CultureInfo.InvariantCulture) : DayText.Short(date);

    /// <summary>"Harbour Bank, ending 4821", or as much of it as is known; empty when nothing is.</summary>
    public static string Where(Account account) => (account.Institution, account.LastFour) switch
    {
        (var bank, "") => bank,
        ("", var digits) => $"Ending {digits}",
        var (bank, digits) => $"{bank}, ending {digits}",
    };

    /// <summary>6667 as 66.67, 5000 as 50.</summary>
    public static string Percent(int basisPoints) =>
        string.Create(CultureInfo.InvariantCulture, $"{basisPoints / 100}.{basisPoints % 100:00}").TrimEnd('0').TrimEnd('.');

    /// <summary>"Alex and Sam, 50/50"; a single owner's name alone.</summary>
    public static string Owners(Account account, IReadOnlyList<Person> people)
    {
        var names = account.Owners.Select(o => people.FirstOrDefault(p => p.Id == o.PersonId)?.DisplayName ?? "Someone").ToList();
        return names.Count == 1 ? names[0] : $"{List(names)}, {string.Join('/', account.Owners.Select(o => Percent(o.BasisPoints)))}";
    }

    /// <summary>"Alex, Kim and Sam".</summary>
    public static string List(IReadOnlyList<string> names) =>
        names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    /// <summary>Each owner's part of an amount, by person id. The parts add up to it.</summary>
    public static IReadOnlyDictionary<string, long> Parts(Account account, long cents) =>
        // An account's owners come in the order they were added, which settles ties as it does in the API.
        OwnershipShares.Split(cents, [.. account.Owners.Select((o, i) => new Share(Guid.Parse(o.PersonId), o.BasisPoints, DateTimeOffset.UnixEpoch.AddDays(i)))])
            .ToDictionary(p => p.Key.ToString(), p => p.Value);

    /// <summary>Whether a value is shown with a warning beside its date.</summary>
    /// <param name="value">When it was recorded.</param>
    /// <param name="today">The day it is.</param>
    /// <param name="after">After how many days, as <see cref="ProsperaSettings.OldValuation"/> has it.</param>
    public static bool IsOld(DateOnly value, DateOnly today, int after) => value < today.AddDays(-after);
}
