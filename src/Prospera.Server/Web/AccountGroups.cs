using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;

namespace Prospera.Server.Web;

/// <summary>An open account in the list.</summary>
/// <param name="Account">The account.</param>
/// <param name="Cents">The balance, or the chosen person's part of it. Null when it has no value yet.</param>
internal sealed record AccountRow(Account Account, long? Cents)
{
    /// <summary>The goals on it, in their order. Filled only when grouping by goals.</summary>
    public IReadOnlyList<GoalProgress> Goals { get; init; } = [];

    /// <summary>The whole account's balance, whoever is chosen.</summary>
    public long? BalanceCents => Account.HasBalanceCents ? Account.BalanceCents : null;

    /// <summary>What is unexpected about the balance of such an account; empty when nothing is.</summary>
    public string Surprise => BalanceCents switch
    {
        > 0 when Account.Kind.IsDebt() => "In credit",
        < 0 when Account.Kind is AccountKind.Transaction or AccountKind.Savings or AccountKind.Offset => "Overdrawn",
        < 0 when !Account.Kind.IsDebt() => "Below zero",
        _ => "",
    };
}

/// <summary>Accounts under one heading.</summary>
internal sealed record AccountGroup(string Name, IReadOnlyList<AccountRow> Rows)
{
    /// <summary>What they come to. One without a value adds nothing.</summary>
    public long TotalCents => Rows.Sum(r => r.Cents ?? 0);
}

/// <summary>Sorts accounts under headings. Each is under exactly one, so the totals always add up to the same amount.</summary>
internal static partial class AccountGroups
{
    public const string NoBank = "No bank given";
    public const string Owned = "What you own";
    public const string Owed = "What you owe";

    private static readonly string[] KindOrder = ["Everyday and savings", "Super and shares", "Property and vehicles", "Other assets", "Debts"];

    /// <summary>Where a goal stands, worst first. An account with several goals goes by the first of these that one of them has.</summary>
    private static readonly string[] Standings = ["Behind", "On track", "No date or forecast", "Reached", "No goal"];

    /// <summary>The rows with the goals that are on each account.</summary>
    /// <param name="rows">The accounts.</param>
    /// <param name="goals">All goals in order, as the goals page has them. Those on envelopes are left out.</param>
    public static IEnumerable<AccountRow> WithGoals(this IEnumerable<AccountRow> rows, IEnumerable<GoalProgress> goals)
    {
        var byAccount = goals.Where(g => !GoalText.IsEnvelope(g)).ToLookup(g => g.Goal.AccountId);
        return rows.Select(r => r with { Goals = [.. byAccount[r.Account.Id]] });
    }

    /// <param name="rows">The accounts, by name. Grouping by goals needs <see cref="WithGoals"/> first.</param>
    /// <param name="by">What to group by.</param>
    public static IReadOnlyList<AccountGroup> Of(IEnumerable<AccountRow> rows, AccountGrouping by) => by switch
    {
        AccountGrouping.Bank => Banks(rows),
        AccountGrouping.Type => [.. rows.GroupBy(r => r.Account.Kind).OrderBy(g => KindPlace(g.Key)).Select(g => new AccountGroup(AccountText.Name(g.Key), [.. g]))],
        // The biggest first, on either side.
        AccountGrouping.Owe => Named(rows.OrderBy(r => r.Cents is null).ThenByDescending(r => Math.Abs(r.Cents ?? 0)), r => IsOwed(r) ? Owed : Owned, [Owned, Owed]),
        AccountGrouping.Goals => Named(ByKind(rows).OrderBy(r => r.Goals.Select(g => g.Goal.Position).DefaultIfEmpty(int.MaxValue).Min()), Standing, Standings),
        _ => Named(rows, r => AccountText.Group(r.Account.Kind), KindOrder),
    };

    private static List<AccountGroup> Named(IEnumerable<AccountRow> rows, Func<AccountRow, string> name, string[] order) =>
        [.. rows.GroupBy(name).OrderBy(g => Array.IndexOf(order, g.Key)).Select(g => new AccountGroup(g.Key, [.. g]))];

    private static List<AccountGroup> Banks(IEnumerable<AccountRow> rows) =>
        [.. ByKind(rows).GroupBy(r => Tidy(r.Account.Institution), StringComparer.OrdinalIgnoreCase)
            .Select(g => new AccountGroup(g.Key.Length == 0 ? NoBank : Spelling(g), [.. g]))
            .OrderBy(g => Tidy(g.Rows[0].Account.Institution).Length == 0).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The way it is written most often.</summary>
    private static string Spelling(IEnumerable<AccountRow> rows) => rows.GroupBy(r => Tidy(r.Account.Institution), StringComparer.Ordinal)
        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;

    private static string Tidy(string bank) => Spaces().Replace(bank, " ").Trim();

    private static IEnumerable<AccountRow> ByKind(IEnumerable<AccountRow> rows) => rows.OrderBy(r => KindPlace(r.Account.Kind));

    /// <summary>What is owned first, then debts, each in the order the kinds are offered.</summary>
    private static (bool, AccountKind) KindPlace(AccountKind kind) => (kind.IsDebt(), kind);

    /// <summary>By the balance now. The kind says it when there is nothing on either side.</summary>
    private static bool IsOwed(AccountRow row) => row.BalanceCents is { } cents and not 0 ? cents < 0 : row.Account.Kind.IsDebt();

    private static string Standing(AccountRow row) => Standings[row.Goals.Select(g => g.Status switch
    {
        GoalStatus.Behind => 0,
        GoalStatus.OnTrack => 1,
        GoalStatus.Reached => 3,
        _ => 2,
    }).DefaultIfEmpty(Standings.Length - 1).Min()];

    /// <summary>
    /// How far the account is above or below a goal now: "$1,200 short of $15,000". Empty when it has no value. Whether that is behind
    /// is the forecast's to say.
    /// </summary>
    public static string Position(AccountRow row, GoalProgress goal)
    {
        if (row.BalanceCents is not { } balance) return "";
        var target = goal.Goal.TargetCents;
        if (goal.IsDebt)
        {
            var over = -balance - target; // what is owed above what may be
            return target == 0
                ? over > 0 ? $"{Money(over)} still to pay off" : over < 0 ? $"Nothing owed, {Money(-over)} in credit" : "Nothing owed"
                : over > 0 ? $"{Money(over)} still to pay to get down to {Money(target)}" : over < 0 ? $"{Money(-over)} below {Money(target)} owed" : $"Down to {Money(target)}";
        }

        // Goals in one account fill in order, so this one has only what the ones before leave, and the ones after have the rest.
        var before = row.Goals.TakeWhile(g => g != goal).Sum(g => g.Goal.TargetCents);
        var gap = (before > 0 ? Math.Max(0, balance - before) : balance) - target;
        return gap < 0 ? $"{Money(-gap)} short of {Money(target)}"
            : gap == 0 || row.Goals[^1] != goal ? $"All of {Money(target)} is there"
            : $"{Money(gap)} above {Money(target)}";
    }

    /// <summary>To the cent, without cents that are zero.</summary>
    private static string Money(long cents) => cents % 100 == 0 ? MoneyText.Dollars(cents) : MoneyText.Format(cents);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
