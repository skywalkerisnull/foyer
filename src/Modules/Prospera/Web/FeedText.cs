using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What the pages say of bank feeds.</summary>
internal static class FeedText
{
    /// <summary>How many fetches running a balance has to differ before anybody is told: a payment can be a few days late.</summary>
    public const int OffFetches = 3;

    /// <summary>How long before an approval ends it is told.</summary>
    public const int EndsSoonDays = 14;

    /// <summary><c>today at 6:04 am</c>, or <c>on 25 Dec 2026 at 6:04 am</c>.</summary>
    public static string When(Google.Protobuf.WellKnownTypes.Timestamp at, HouseholdClock clock)
    {
        var (then, today) = (clock.Local(at.ToDateTimeOffset()), clock.Today());
        var day = DateOnly.FromDateTime(then);
        return $"{(day == today ? "today" : day == today.AddDays(-1) ? "yesterday" : day == today.AddDays(1) ? "tomorrow" : $"on {DayText.Short(day)}")} at {DayText.Hour(then)}";
    }

    public static bool NeedsKey(this BankFeed feed) => feed.Trouble is BankFeedTrouble.KeyRefused or BankFeedTrouble.KeyTooWeak or BankFeedTrouble.KeyLost;

    /// <summary>What the page calls the company, whether this version knows it or not.</summary>
    public static string Company(BankFeed feed) => feed.ProviderName.Length > 0 ? feed.ProviderName : "The company";

    /// <summary>What is wrong with a whole connection; empty when nothing is.</summary>
    public static string Of(BankFeed feed) => feed.Trouble switch
    {
        BankFeedTrouble.Unspecified => "",
        BankFeedTrouble.KeyRefused => $"{Company(feed)} doesn’t accept the key any more. Nothing is fetched until you type another.",
        BankFeedTrouble.KeyTooWeak => $"The key isn’t allowed to read banks, or your plan there doesn’t have that any more.",
        BankFeedTrouble.KeyLost => "The key can’t be read any more, as after putting back a copy. Type it again. Your payments are as they were. If its accounts are then listed as new, match them again: nothing is fetched before that.",
        BankFeedTrouble.ApprovalNeeded => "Your yes at the bank is needed again.",
        BankFeedTrouble.TryLater => $"{Company(feed)} isn’t answering. It’s tried again by itself, and nothing is passed over.",
        BankFeedTrouble.NotSupported => "This version of Prospera can’t ask this company.",
        BankFeedTrouble.Gone => $"{Company(feed)} doesn’t have this any more.",
        _ => $"{Company(feed)} answered in a way Prospera doesn’t know, so nothing was saved. It’s asked again tomorrow.",
    };

    /// <summary>What is wrong with one bank of a connection; empty when nothing is.</summary>
    public static string Of(BankFeed feed, BankFeedBank bank) => bank.Trouble switch
    {
        BankFeedTrouble.Unspecified => "",
        BankFeedTrouble.ApprovalNeeded => $"{Name(bank)} needs your yes again. Give it at {Company(feed)}. Then Prospera goes on from where it was.",
        BankFeedTrouble.Gone => $"{Company(feed)} doesn’t have {Name(bank)} any more. If you connected it again there, match its accounts again and they carry on.",
        BankFeedTrouble.TryLater => $"{Name(bank)} isn’t answering. It’s tried again by itself, and nothing is passed over.",
        BankFeedTrouble.NotSupported => $"{Company(feed)} can’t read {Name(bank)}.",
        _ => $"What came from {Name(bank)} couldn’t be read, so nothing was saved. It’s asked again tomorrow.",
    };

    /// <summary>What is wrong with one account, or how it goes.</summary>
    public static string Of(BankFeed feed, BankFeedAccount account, HouseholdClock clock) => account switch
    {
        { IsOurCurrency: false } => "It isn’t in Australian dollars, so it can’t be fetched.",
        { State: BankFeedAccountState.LeftOut } => "Left out.",
        { State: BankFeedAccountState.New } => "Not matched to an account here yet.",
        { Trouble: BankFeedTrouble.Gone } or { IsThere: false } => $"{Company(feed)} doesn’t have this account any more. If you connected the bank again there, match its new one and it carries on.",
        { State: BankFeedAccountState.TakenOut } => "What was fetched was taken out, so nothing more is fetched until you start it again.",
        { Trouble: BankFeedTrouble.NotSupported } => $"{Company(feed)} doesn’t give this account’s payments.",
        { Trouble: BankFeedTrouble.NotUnderstood } => "What came couldn’t be read, so nothing was saved. It’s asked again tomorrow.",
        { WaitingImportId.Length: > 0 } => "A fetch waits for you to look through.",
        { State: BankFeedAccountState.First } => $"Its first fetch goes back to {DayText.Short(account.FetchFrom)}. You look through it before anything is saved.",
        { FetchedAt: { } at } => $"Fetched {When(at, clock)}.{(account.CoveredTo is { } to ? $" Whole up to {DayText.Short(to)}." : "")}",
        _ => "Not fetched yet.",
    };

    public static string Name(BankFeedBank bank) => bank.Name.Length > 0 ? bank.Name : "The bank";

    /// <summary>What the bank calls an account, with its last digits.</summary>
    public static string Name(BankFeedAccount account) =>
        (account.Name.Length > 0 ? account.Name : account.Kind != AccountKind.Unspecified ? AccountText.Name(account.Kind) : "An account") + (account.LastFour.Length > 0 ? $", ending {account.LastFour}" : "");

    public static string Why(FeedSuggestionReason reason) => reason switch
    {
        FeedSuggestionReason.Number => "its number went there before",
        FeedSuggestionReason.LastFour => "it has the same last four digits",
        _ => "it has the same name",
    };

    /// <summary>The bank's balance beside ours; empty when they agree.</summary>
    public static string Difference(BankFeedAccount account) => account.OffSince is null ? ""
        : $"The bank says {MoneyText.Format(account.BankBalanceCents)}. Prospera has {MoneyText.Format(account.HereCents)}.";

    /// <summary>What the bank's figure is good for.</summary>
    public static string Closing(BankFeedAccount account) => (account.ClosingOn is { } on ? $"The bank gave this figure once {DayText.Short(on)} was over, and nothing here is from after that day."
        : "The bank gave this figure on a day that has payments here, or doesn’t say when it is from.") + " It can still have payments in it that are on their way.";

    /// <summary>A payment whose amount is just what the balances differ by, and that would make them agree: one the bank no longer shows, or one that was left out here. Null when there is none.</summary>
    public static BankFeedPayment? Explains(BankFeedAccount account, IEnumerable<BankFeedPayment> gone, IEnumerable<BankFeedPayment> leftOut)
    {
        var over = account.HereCents - account.BankBalanceCents;
        return account.OffSince is null ? null : gone.FirstOrDefault(p => p.AmountCents == over) ?? leftOut.FirstOrDefault(p => p.AmountCents == -over);
    }

    /// <summary>Why the next fetch begins further back than usual; empty when it doesn't.</summary>
    public static string LooksBack(BankFeedAccount account) => account.LooksFrom is null ? ""
        : $"Each fetch looks again from {DayText.Short(account.LooksFrom)} for now, {(account.OffSince is null ? "as some payments can come late after a long stop" : "in case a payment came late")}.";

    /// <summary>What is said where the bank gives no balance.</summary>
    public const string Unchecked = "The bank gives no balance for this account, so nothing here can check whether a payment is missing. Look at the bank’s own list now and then, above all after a long stop.";

    /// <summary>Whether that has gone on for long enough to be told, and isn't just what is pending.</summary>
    public static bool IsOff(BankFeedAccount account, DateOnly today) => account.OffSince is { } since && account.OffCount >= OffFetches && since.ToDay() <= today.AddDays(-OffFetches) && !account.HasPendingCents;

    /// <summary>Whether they have differed by one and the same amount for as long.</summary>
    public static bool IsSteady(BankFeedAccount account, DateOnly today) => account.SameSince is { } since && account.SameCount >= OffFetches && since.ToDay() <= today.AddDays(-OffFetches);

    /// <summary>The day a bank's approval ends, when that is soon.</summary>
    public static bool EndsSoon(BankFeedBank bank, DateOnly today) => bank.ApprovedUntil is { } until && until.ToDay() <= today.AddDays(EndsSoonDays);

    /// <summary>The largest payments each way, which are the easiest to know again: up to two in and two out.</summary>
    public static IReadOnlyList<ImportRow> Examples(IEnumerable<ImportRow> rows)
    {
        var known = rows.Where(r => r.State != ImportRowState.Problem && r is { AmountCents: not 0, IsDisputed: false }).OrderByDescending(r => Math.Abs(r.AmountCents)).ToList();
        return [.. known.Where(r => r.AmountCents > 0).Take(2), .. known.Where(r => r.AmountCents < 0).Take(2)];
    }

    /// <summary>Which way the money of a payment went, in words: a plus or a minus is easily read over.</summary>
    public static string WayRound(ImportRow row) =>
        $"{MoneyText.Format(Math.Abs(row.AmountCents))} {(row.AmountCents > 0 ? "came in" : "went out")}: {(row.Description.Length > 0 ? row.Description : "no description")}, {DayText.Short(row.Date)}";

    /// <summary>The same of the balance.</summary>
    /// <param name="cents">As it is read here: what is owed is below nothing.</param>
    public static string Balance(long cents) => cents == 0 ? "" : $"You {(cents > 0 ? "have" : "owe")} {MoneyText.Format(Math.Abs(cents))}";

    /// <summary>Why a fetch waits, a sentence for each reason.</summary>
    public static string Of(FetchReason reason) => reason switch
    {
        FetchReason.First => "This is the first fetch for this account, so look through it before it is saved.",
        FetchReason.Signs => "It has to be said first which way round the bank writes its amounts.",
        FetchReason.MayBeHere => "A payment may be one that is here already.",
        FetchReason.Changed => "The bank changed the amount or the day of a payment that is here.",
        FetchReason.Ids => "The bank gave a payment the id of another.",
        FetchReason.Unreadable => "Some payments couldn’t be read. They aren’t in the list.",
        FetchReason.NotWhole => "The bank didn’t give everything from these days, so something may be missing.",
        FetchReason.Old => "A payment turned up in days that were already here whole, or from before the account opens.",
        FetchReason.Disputed => "The bank says two things about which way the money of a payment went. It’s marked below. If it’s the wrong way round, untick it and add it by hand.",
        FetchReason.LeftOut => "A payment looks like one that was left out or deleted before. It isn’t ticked.",
        FetchReason.Asked => "You brought a payment back, so look through this before it is saved.",
        FetchReason.Elsewhere => "Most of these are in another account.",
        _ => "Look through it before it is saved.",
    };
}
