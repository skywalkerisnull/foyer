using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What the pages say of payments that a bank hasn't settled.</summary>
internal static class PendingText
{
    /// <summary>What an account comes to after them, in the words its page has for its balance.</summary>
    /// <param name="cents">The whole account's, or a person's part of it.</param>
    public static string After(long cents, bool isDebt) => (isDebt, cents) switch
    {
        (true, < 0) => $"{MoneyText.Format(-cents)} owed after pending",
        (true, > 0) => $"{MoneyText.Format(cents)} in credit after pending",
        _ => $"{MoneyText.Format(cents)} after pending",
    };

    /// <summary>What of that may be here twice; empty when nothing is.</summary>
    public static string Twice(PendingAccount pending) => pending.TwiceCents == 0 ? "" : $"May count {MoneyText.Format(pending.TwiceCents)} twice";

    /// <summary>Why an account's page has no such figure; empty when it has.</summary>
    public static string WhyNot(PendingAccount pending, HouseholdClock clock) => pending.Doubt switch
    {
        PendingDoubt.Unspecified => "",
        PendingDoubt.Old => $"Pending payments were last read {FeedText.When(pending.ReadAt, clock)}, too long ago to show.",
        PendingDoubt.Waits => "Without the payments of a fetch that waits for you, or the pending ones.",
        PendingDoubt.Behind => "The latest pending payments couldn’t be read, so there is no balance after them.",
        PendingDoubt.WayUnknown => "It isn’t known yet which way the pending payments go, so there is no balance after them.",
        _ => "Some settled payments may not be here yet, so there is no balance after the pending ones.",
    };

    /// <summary>The same in a list of accounts.</summary>
    public static string Short(PendingAccount pending) => pending.Doubt switch
    {
        PendingDoubt.Unspecified => "",
        PendingDoubt.Old => "Pending ones not read lately",
        PendingDoubt.Waits => "A fetch waits, and more is pending",
        _ => "Has pending payments",
    };

    /// <summary>When the lists that are shown were read: the oldest of them.</summary>
    public static string AsOf(IEnumerable<PendingAccount> lists, HouseholdClock clock)
    {
        var times = lists.Select(l => l.ReadAt).OrderBy(t => t.ToDateTimeOffset()).ToList();
        return $"As of {FeedText.When(times[0], clock)}{(times.Any(t => clock.Local(t.ToDateTimeOffset()) - clock.Local(times[0].ToDateTimeOffset()) > TimeSpan.FromHours(1)) ? " or later" : "")}. Amounts can still change, and aren’t counted yet.";
    }

    /// <summary>What the bank's balance is over ours by, when that is just what is pending.</summary>
    public static string Explains(BankFeedAccount account) => $"{MoneyText.Format(Math.Abs(account.PendingCents))} is pending, which is just what they differ by, so the bank most likely counts it already.";
}
