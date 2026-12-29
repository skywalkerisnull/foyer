using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What pages say of the rates and offsets that a loan's bank put among its transactions.</summary>
internal static class NotedText
{
    /// <summary>The most offset accounts that are named once they are in.</summary>
    private const int MostNamed = 3;

    public static List<NotedRate> Rates(NotedTerms noted, NotedEffect effect) => [.. noted.Rates.Where(r => r.Effect == effect)];

    public static List<NotedOffset> Offsets(NotedTerms noted, NotedEffect effect) => [.. noted.Offsets.Where(o => o.Effect == effect)];

    /// <summary>Whether the loan is without something that the notes give, and not only at odds with it.</summary>
    public static bool HasAdded(NotedTerms noted) => noted.Rates.Any(r => r.Effect == NotedEffect.Added) || noted.Offsets.Any(o => o.Effect == NotedEffect.Added);

    /// <summary><c>3 rates and 1 offset account</c>: what the loan doesn't have. Empty when that is nothing.</summary>
    public static string Added(NotedTerms noted) => What(Rates(noted, NotedEffect.Added).Count, AddedAccounts(noted).Count);

    /// <summary>What is on offer, in a sentence or two. Its offset accounts are named, however many: a wrong one is then seen at a glance.</summary>
    public static string Offer(NotedTerms noted, Func<string, string> name, DateOnly today)
    {
        var (rates, offsets) = (Rates(noted, NotedEffect.Added), AddedAccounts(noted));
        var named = offsets.Count == 0 ? "" : $": {AccountText.List([.. offsets.Select(name)])}";
        if (!noted.HasTerms)
        {
            var now = noted.NotedNowBp == 0 ? "" : $", now {RateText.Format(noted.NotedNowBp)}";
            return offsets.Count == 0 ? $"Your bank's notes give this loan's rate{now}." : rates.Count == 0 ? $"Your bank's notes give this loan {What(0, offsets.Count)}{named}." : $"Your bank's notes give this loan's rate{now}, and {What(0, offsets.Count)}{named}.";
        }

        if (HasAdded(noted)) return $"Your bank's notes give this loan {Added(noted)} you don't have{named}.";
        return string.Join(" ", [
            .. Rates(noted, NotedEffect.Differs).Select(d => $"Your bank's notes give {RateText.Format(d.NotedBp)} {(d.ByThen ? "by" : "on")} {DayText.Short(d.From)}, where you have {RateText.Format(d.CurrentBp)}."),
            .. Offsets(noted, NotedEffect.Differs).Select(o => $"Your bank's notes have {OffsetText.Named(name(o.AccountId), Period(o), today)} as its offset. You have it {Entered(o, today)}."),
        ]);
    }

    /// <summary>What else has to be known before accepting: an entry that goes, two notes that disagree, and what can't be offered.</summary>
    public static IEnumerable<string> Besides(NotedTerms noted, Func<string, string> name)
    {
        foreach (var gone in Rates(noted, NotedEffect.Joined))
        {
            var bank = noted.Rates.LastOrDefault(r => r.Effect == NotedEffect.Added && r.NotedBp == gone.NotedBp && r.From.ToDay() < gone.From.ToDay());
            yield return $"Your {RateText.Format(gone.NotedBp)} from {DayText.Short(gone.From)} is the bank's {(bank is null ? "from an earlier date" : From(bank))}, so that entry goes.";
        }

        foreach (var twice in noted.Rates.Where(r => r.OtherNotedBp.Count > 0))
        {
            yield return $"There are notes of {RateText.Format(twice.NotedBp)} and {string.Join(" and ", twice.OtherNotedBp.Select(RateText.Format))} for {DayText.Short(twice.From)}. The {RateText.Format(twice.NotedBp)} came last.";
        }

        var left = Offsets(noted, NotedEffect.NotOffered);
        foreach (var one in left)
        {
            yield return one.Reason switch
            {
                NotedOffsetReason.NotFound => $"The bank also names an offset account ending {one.LastFour}, and no account here ends in that.",
                NotedOffsetReason.Several => $"The bank also names an offset account ending {one.LastFour}. More than one account here ends in that, so none is offered.",
                NotedOffsetReason.Closed => $"The bank also names {name(one.AccountId)}, which is closed, so it isn't offered.",
                NotedOffsetReason.NotWhole => $"The bank counts only a part of {name(one.AccountId)}, which can't be entered here, so it isn't offered.",
                NotedOffsetReason.OtherLoan => $"The bank also names {name(one.AccountId)}, which is another loan's offset on some of the same nights. Change that first.",
                _ => $"The bank also names {name(one.AccountId)}, which isn't an everyday, savings or offset account, so it isn't offered.",
            };
        }

        // With all of the past charges right, nothing is missing.
        if (left.Count > 0 && !(noted.Result?.Interest is { } interest && interest.Agreeing > 0 && interest.Agreeing == interest.Charges - interest.Unknown)) yield return $"Without {(left.Count == 1 ? "it" : "them")}, the interest check may not agree.";
    }

    /// <summary>What the forecast and the interest check go by once the chosen lines are accepted, and how the past charges compare.</summary>
    public static string Effect(NotedTerms noted, DateOnly today)
    {
        if (noted.Lines.Count == 0) return "Nothing is ticked, so nothing would change.";
        var (rate, offsets) = (RateText.On(noted.Result.Rates, today), noted.Result.Offsets.Where(o => !(o.From?.ToDay() > today) && !o.IsOver(today)).Select(o => o.AccountId).Distinct().Count());
        var by = $"With {(noted.Lines.Count == 1 ? "it" : "these")}, the forecast and the interest check go by {(rate is null ? "" : $"{RateText.Format(rate.RateBp)} now and ")}{(offsets == 0 ? "no offset account" : What(0, offsets))}";
        return noted.Result.Interest is { } interest ? $"{by}, and {Agree(interest)}." : $"{by}.";
    }

    /// <summary>What a finished import says of them.</summary>
    public static string InImport(NotedTerms noted, string loan) => $"The bank's notes give {(HasAdded(noted) ? Added(noted) : "something else than you have")} for {loan}";

    /// <summary>Said before an import is removed.</summary>
    public const string Stay = "Rates and offset accounts you took from the bank's notes stay, as they are the loan's own now.";

    /// <summary>Whether a loan has anything that its bank's notes give.</summary>
    public static bool HasSome(NotedTerms noted) => noted.HasTerms && (noted.Rates.Any(r => r.Effect == NotedEffect.Same) || noted.Offsets.Any(o => o.Effect == NotedEffect.Same));

    /// <summary>A rate to tick, and beneath it what the loan has then.</summary>
    public static (string Words, string Now) Line(NotedRate rate) => ($"{RateText.Format(rate.NotedBp)} {From(rate)}", !rate.HasCurrentBp ? "" : rate.Effect == NotedEffect.Differs ? $"You entered {RateText.Format(rate.CurrentBp)}" : $"Now {RateText.Format(rate.CurrentBp)}");

    /// <summary>The same for an offset. The bank's row only says that it was one on that day. A savings account changes kind, which is said.</summary>
    public static (string Words, string Now) Line(NotedOffset offset, HouseholdNames names, DateOnly today) =>
        (OffsetText.Named(names.AccountName(offset.AccountId), Period(offset), today), $"The bank named it on {DayText.Short(offset.NamedOn)}{(offset.Current.Count == 0 ? "" : $". You have it {Entered(offset, today)}")}{(!Period(offset).IsOver(today) && names.Accounts.Any(a => a.Id == offset.AccountId && a.Kind == AccountKind.Savings) ? ". It becomes an offset account" : "")}");

    /// <summary>What accepting did, with the offset accounts by name while they are few.</summary>
    /// <param name="noted">With no lines chosen, so that its result is what the loan has.</param>
    public static string Done(NotedTerms noted, Func<string, string> name, DateOnly today)
    {
        var offsets = noted.Result.Offsets.Where(o => !noted.Undo.Offsets.Contains(o)).Select(o => o.AccountId).Distinct().ToList();
        var added = What(noted.Result.Rates.Count(r => !noted.Undo.Rates.Contains(r)), offsets.Count);
        var named = offsets.Count is 0 or > MostNamed ? "" : $": {AccountText.List([.. offsets.Select(name)])}";
        var done = $"{(added.Length == 0 ? "What your bank's notes give is in" : $"{added} added from your bank's notes{named}")}. The rate is {RateText.Format(RateText.On(noted.Result.Rates, today)!.RateBp)} now";
        return noted.Result.Interest is { } interest ? $"{done}, and {Agree(interest)}." : $"{done}.";
    }

    /// <summary><c>all 19 past charges agree</c>, <c>17 of 19 past charges agree</c>, <c>all 18 past charges that can be checked agree</c>.</summary>
    private static string Agree(NotedInterest interest)
    {
        var known = interest.Charges - interest.Unknown;
        if (known == 0) return "none of the past charges can be checked";
        var past = $"past {(known == 1 ? "charge" : "charges")}{(interest.Unknown > 0 ? " that can be checked" : "")}";
        return interest.Agreeing == known ? known == 1 ? $"the one {past} agrees" : $"all {known} {past} agree" : $"{interest.Agreeing} of {known} {past} {(interest.Agreeing == 1 ? "agrees" : "agree")}";
    }

    /// <summary>An account can be the loan's offset for more than one time, and is one account.</summary>
    private static List<string> AddedAccounts(NotedTerms noted) => [.. Offsets(noted, NotedEffect.Added).Select(o => o.AccountId).Distinct()];

    private static string What(int rates, int offsets) => string.Join(" and ", new[] { rates == 0 ? "" : ImportWords.Count(rates, "rate"), offsets == 0 ? "" : ImportWords.Count(offsets, "offset account") }.Where(w => w.Length > 0));

    private static OffsetPeriod Period(NotedOffset offset) => new() { AccountId = offset.AccountId, From = offset.From, To = offset.To };

    private static string Entered(NotedOffset offset, DateOnly today) => string.Join(" and ", offset.Current.Select(c => OffsetText.When(c, today) is { Length: > 0 } when ? when : "for as long as the records go"));

    private static string From(NotedRate rate) => $"{(rate.ByThen ? "by" : "from")} {DayText.Short(rate.From)}";
}
