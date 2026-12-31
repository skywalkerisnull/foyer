using Prospera.Server.Imports.Parsing;

namespace Prospera.Server.Feeds;

/// <summary>
/// A company that reads banks for the people who have accounts there. It only reads: there is nothing here that moves money. Everything outside a provider's own folder goes by this and knows
/// nothing of its addresses, words or JSON, so another one is a folder and two lines in <see cref="ProsperaModule"/>.
/// <para>
/// Each method throws a <see cref="FeedException"/> when it can't answer, and nothing else but a cancellation. A provider never logs, and takes a turn (<see cref="IFeedPace"/>) before every call.
/// </para>
/// </summary>
public interface IBankFeedProvider
{
    FeedProviderInfo Info { get; }

    /// <summary>What is wrong with what was typed, by the field's id, before anything is sent anywhere. The messages never quote it.</summary>
    IReadOnlyDictionary<string, string> Wrong(IReadOnlyDictionary<string, string> values);

    /// <summary>Asks whether what was typed lets Prospera read banks. <see cref="FeedTrouble.KeyTooWeak"/> when it is good for something, but not for that.</summary>
    Task<FeedCheck> TestAsync(FeedAccess access, CancellationToken ct);

    /// <summary>The banks somebody approved. One that can't be read says why and keeps none of the others from being listed.</summary>
    Task<IReadOnlyList<FeedBank>> ListBanksAsync(FeedAccess access, CancellationToken ct);

    /// <summary>
    /// The settled payments of an account dated in these days, both included, in any order. What there is more of than one answer holds is fetched to the end; when that can't be done the answer says
    /// that it isn't whole, and is never cut off without a word.
    /// </summary>
    Task<FeedRead> ReadAsync(FeedAccess access, FeedAccountRef account, DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>
    /// The payments that are still on their way, for a provider whose answer to <see cref="ReadAsync"/> hasn't got them (<see cref="FeedRead.Pending"/>). It is asked once every settled payment of the
    /// connection is read, and what comes of it changes nothing of those. Null when the provider has none to give.
    /// </summary>
    /// <param name="to">The last day to ask for.</param>
    Task<FeedPending?> PendingAsync(FeedAccess access, FeedAccountRef account, DateOnly to, CancellationToken ct) => Task.FromResult<FeedPending?>(null);

    /// <summary>What the bank says some accounts come to. One that nobody gives a balance for is left out.</summary>
    Task<IReadOnlyDictionary<FeedAccountRef, FeedBalance>> BalancesAsync(FeedAccess access, IReadOnlyCollection<FeedAccountRef> accounts, CancellationToken ct);
}

/// <summary>What a provider is, for the page and the job.</summary>
/// <param name="Id">Lower-case letters. It is stored, and starts the ids of what it gives, so it never changes.</param>
/// <param name="Name">What the company calls itself.</param>
/// <param name="Fields">What a person types, in the order of the form.</param>
/// <param name="Before">What somebody has to know before connecting: a few short sentences, all of them the provider's own affair.</param>
/// <param name="Links">Its own pages to read more on.</param>
/// <param name="Site">Where to put something right when it gave no address for that.</param>
/// <param name="BetweenCalls">How far apart its calls have to be to stay within its limit.</param>
public sealed record FeedProviderInfo(
    string Id, string Name, IReadOnlyList<FeedField> Fields, IReadOnlyList<string> Before, IReadOnlyList<FeedLink> Links, Uri Site, TimeSpan BetweenCalls);

/// <param name="Id">The name of the input.</param>
/// <param name="Label">What it is called on the form.</param>
/// <param name="Help">Where to find it, in a sentence.</param>
/// <param name="IsSecret">Never shown again once it is saved.</param>
public sealed record FeedField(string Id, string Label, string Help, bool IsSecret);

public sealed record FeedLink(string Label, Uri Address);

/// <summary>What was typed, opened for as long as a round takes, and the pace to keep. Not a record, so that nothing prints it by accident.</summary>
public sealed class FeedAccess(IReadOnlyDictionary<string, string> values, IFeedPace pace)
{
    public IFeedPace Pace => pace;

    /// <summary>A field's value; empty when it wasn't given.</summary>
    public string Value(string field) => values.GetValueOrDefault(field, "");
}

/// <summary>Keeps calls within a provider's limit, however many servers and restarts there are.</summary>
public interface IFeedPace
{
    /// <summary>Waits until the next call may be made, and takes that turn.</summary>
    Task TurnAsync(CancellationToken ct);

    /// <summary>The provider said to leave it alone for so long: nobody has a turn before then.</summary>
    Task HoldAsync(TimeSpan time, CancellationToken ct);
}

/// <param name="CanDoMore">The key is good for more than Prospera has a use for, so a lesser one would do.</param>
/// <param name="LimitedBy">What the provider counts its limit by, when that isn't the key: two keys with the same share a pace. Null when it doesn't say.</param>
public sealed record FeedCheck(bool CanDoMore, string? LimitedBy);

/// <summary>The provider's own ids of a bank and of an account there. They mean nothing to anybody else, and are never an account number.</summary>
public readonly record struct FeedAccountRef(string Bank, string Account);

/// <summary>A bank that somebody let the provider read, once for each login.</summary>
/// <param name="Id">The provider's own.</param>
/// <param name="Name">The bank's name, cleaned; null when it isn't said.</param>
/// <param name="Accounts">None while there is trouble.</param>
/// <param name="Trouble">Why its accounts can't be listed; null when they can.</param>
/// <param name="FixAt">Where to put that right, when the provider said so and it is an address of its own.</param>
/// <param name="ApprovedUntil">When the approval ends; null when the provider doesn't say.</param>
public sealed record FeedBank(string Id, string? Name, IReadOnlyList<FeedBankAccount> Accounts, FeedTrouble? Trouble = null, Uri? FixAt = null, DateTimeOffset? ApprovedUntil = null);

/// <summary>An account at a bank.</summary>
/// <param name="Ref">What to ask for it by.</param>
/// <param name="About">Its number, last four digits, kind and names, as a bank file would say them, so that it is matched by the same rules.</param>
/// <param name="IsOurCurrency">False for one that isn't in Australian dollars, which can't be matched to anything.</param>
public sealed record FeedBankAccount(FeedAccountRef Ref, FileAccount About, bool IsOurCurrency = true);

/// <summary>What an account had in some days.</summary>
/// <param name="Rows">Settled payments only. The same one is never in it twice.</param>
/// <param name="From">The first day it is an answer for: later than was asked when the bank goes back no further.</param>
/// <param name="To">The last.</param>
/// <param name="IsWhole">Whether that is all there was in those days.</param>
/// <param name="Unread">A print (<see cref="FeedIds.Print"/>) of each row that couldn't be read, such as one that doesn't say whether it is settled, or has no id: enough to know it by the next day, and nothing of what it said.</param>
public sealed record FeedRead(IReadOnlyList<FeedRow> Rows, DateOnly From, DateOnly To, bool IsWhole = true, IReadOnlyList<string>? Unread = null)
{
    public int Unreadable => Unread?.Count ?? 0;

    /// <summary>What the same answer had of payments on their way; null when it doesn't tell of any.</summary>
    public FeedPending? Pending { get; init; }
}

/// <summary>The payments of an account that are still on their way.</summary>
/// <param name="IsWhole">Whether that is all of them, and each could be read. Only then does it take the place of the list before.</param>
public sealed record FeedPending(IReadOnlyList<FeedPendingRow> Rows, bool IsWhole);

/// <summary>A payment on its way. Its id, amount and words can all be others once it is settled.</summary>
/// <param name="Id">The provider's id as <see cref="FeedIds"/> writes it; null when it gave none.</param>
public sealed record FeedPendingRow(string? Id, DateOnly Date, long AmountCents, string Description);

/// <summary>A settled payment. Money in is positive, as far as the provider says which way it went.</summary>
/// <param name="Id">The provider's id as <see cref="FeedIds"/> writes it. A row without one can't be read: nothing could tell it from the next.</param>
/// <param name="Date">The bank's own day, as it was written. It never comes from an instant, which would be another day elsewhere.</param>
/// <param name="AmountCents">Whole cents.</param>
/// <param name="Description">The bank's words, without account numbers.</param>
/// <param name="IsDisputed">It says two things about which way its money went.</param>
public sealed record FeedRow(string Id, DateOnly Date, long AmountCents, string Description, bool IsDisputed = false)
{
    /// <summary>What the provider calls the kind of payment, in its own word; null when it doesn't say. It may be sorted anew at any time, so it's no part of what tells one payment from another.</summary>
    public string? Category { get; init; }
}

/// <param name="Cents">As the provider signs it: on a card or a loan that may be the other way round.</param>
/// <param name="AsOf">When the bank gave it; null when that isn't known, which is not to say that it is new.</param>
public sealed record FeedBalance(long Cents, DateTimeOffset? AsOf);
