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
    public static bool HasAdded(NotedTerms noted) => noted.Rates.Any(r => r.Effect == NotedEffect.Added) || noted.Offsets.Any(o => o.Effect == NotedEffect.Added || o.FirstDate);

    /// <summary><c>3 rates and 1 offset account</c>: what the loan doesn't have. Empty when that is nothing.</summary>
    public static string Added(NotedTerms noted) => What(Rates(noted, NotedEffect.Added).Select(r => r.From).Distinct().Count(), AddedAccounts(noted).Count);

    /// <summary><c>3 rates you don't have, and the first dates of 2 offset accounts</c>.</summary>
    public static string Missing(NotedTerms noted) => Missing(noted, null);

    private static string Missing(NotedTerms noted, Func<string, string>? name)
    {
        var (added, dated) = (Added(noted), Dated(noted));
        return string.Join(", and ", new[] { added.Length == 0 ? "" : $"{added} you don't have{Named(AddedAccounts(noted), name)}", dated.Count == 0 ? "" : $"{FirstDates(dated.Count)}{Named(dated, name)}" }.Where(w => w.Length > 0));
    }

    /// <summary>What is on offer, in a sentence or two. Its offset accounts are named, however many: a wrong one is then seen at a glance.</summary>
    public static string Offer(NotedTerms noted, Func<string, string> name, DateOnly today)
    {
        var (rates, offsets) = (Rates(noted, NotedEffect.Added), AddedAccounts(noted));
        var named = Named(offsets, name);
        if (!noted.HasTerms)
        {
            var now = noted.NotedNowBp == 0 ? "" : $", now {RateText.Format(noted.NotedNowBp)}";
            return offsets.Count == 0 ? $"Your bank's notes give this loan's rate{now}." : rates.Count == 0 ? $"Your bank's notes give this loan {What(0, offsets.Count)}{named}." : $"Your bank's notes give this loan's rate{now}, and {What(0, offsets.Count)}{named}.";
        }

        if (HasAdded(noted)) return $"Your bank's notes give {(Added(noted).Length > 0 ? "this loan " : "")}{Missing(noted, name)}.";
        return string.Join(" ", [
            .. Rates(noted, NotedEffect.Differs).Where(d => !d.Undecided).GroupBy(d => d.From).Select(g => $"Your bank's notes give {string.Join(" or ", g.Select(d => RateText.Format(d.NotedBp)))} {(g.First().ByThen ? "already by" : "on")} {DayText.Short(g.Key)}, where you have {RateText.Format(g.First().CurrentBp)}."),
            .. Offsets(noted, NotedEffect.Differs).Select(o => $"Your bank's notes have {OffsetText.Named(name(o.AccountId), Period(o), today)} as its offset. You have it {Entered(o, today)}."),
            .. Undecided(noted),
        ]);
    }

    /// <summary>What has to be known before accepting, whether the choice is open or not. Never more than a few sentences, however much there is: the choice has it line by line.</summary>
    public static IEnumerable<string> Besides(NotedTerms noted, Func<string, string> name)
    {
        var undecided = Undecided(noted);
        if (!noted.HasTerms) foreach (var one in undecided) yield return one;
        // With nothing missing, those that differ are what the offer itself is about.
        else if (HasAdded(noted))
        {
            var (rates, offsets) = (LeftOut(r => r is { Effect: NotedEffect.Differs, Undecided: false }), Offsets(noted, NotedEffect.Differs).Count(o => !o.FirstDate && !noted.Lines.Contains(o.Line)));
            var days = LeftOut(r => r.Undecided);
            List<string> without = [];
            if (rates + offsets > 0) without.Add($"{What(rates, offsets)} that {(rates + offsets == 1 ? "differs" : "differ")} from what you entered");
            if (days > 0) without.Add($"{(days == 1 ? "a day" : $"{days} days")} that the bank gives two rates for");
            if (without.Count > 0) yield return $"Not ticked: {AccountText.List(without)}.";
        }

        var left = NotOffered(noted, name);
        if (left.Count == 0) yield break;
        // With all of the past charges right, nothing is missing.
        var isMissed = !(noted.Result?.Interest is { } interest && interest.Agreeing > 0 && interest.Agreeing == interest.Charges - interest.Unknown);
        if (left.Count > 1) yield return $"The bank also names {left.Count} offset accounts that can't be offered{(isMissed ? ", so the interest check may not agree" : "")}.";
        else yield return isMissed ? $"{left[0]} Without it, the interest check may not agree." : left[0];

        // Of two rates for one day at most one can be ticked, and then the day is seen to.
        int LeftOut(Func<NotedRate, bool> which) => noted.Rates.Where(which).GroupBy(r => r.From).Count(day => !day.Any(r => noted.Lines.Contains(r.Line)));
    }

    /// <summary>Beside the rates to tick: an entry that goes, as long as the lines that make it needless are ticked, and two notes that disagree.</summary>
    public static IEnumerable<string> BesideRates(NotedTerms noted)
    {
        foreach (var gone in Rates(noted, NotedEffect.Joined).Where(r => noted.Result.Rates.All(left => !left.From.Equals(r.From))
            && !noted.Rates.Any(other => other.Effect == NotedEffect.Differs && other.From.Equals(r.From) && noted.Lines.Contains(other.Line))))
        {
            var bank = noted.Rates.LastOrDefault(r => r.Effect == NotedEffect.Added && noted.Lines.Contains(r.Line) && r.NotedBp == gone.NotedBp && r.From.ToDay() < gone.From.ToDay());
            yield return $"Your {RateText.Format(gone.NotedBp)} from {DayText.Short(gone.From)} is the bank's {(bank is null ? "from an earlier date" : From(bank))}, so that entry goes.";
        }

        foreach (var twice in noted.Rates.Where(r => r.OtherNotedBp.Count > 0 && !r.Undecided && r.Effect != NotedEffect.Same))
        {
            yield return $"There are notes of {RateText.Format(twice.NotedBp)} and {string.Join(" and ", twice.OtherNotedBp.Select(RateText.Format))} for {DayText.Short(twice.From)}. The {RateText.Format(twice.NotedBp)} came last.";
        }

        foreach (var one in Undecided(noted)) yield return $"{one} Tick the one that holds.";
    }

    /// <summary>Beside the offsets to tick, each account that can't be offered. One alone is said above already.</summary>
    public static IEnumerable<string> BesideOffsets(NotedTerms noted, Func<string, string> name) => NotOffered(noted, name) is { Count: > 1 } left ? left : [];

    private static List<string> Undecided(NotedTerms noted) => [.. noted.Rates.Where(r => r.Undecided).GroupBy(r => r.From)
        .Select(g => $"There are notes of {AccountText.List([.. g.Select(r => RateText.Format(r.NotedBp))])} for {DayText.Short(g.Key)}, and nothing says which came last.")];

    private static List<string> NotOffered(NotedTerms noted, Func<string, string> name) => [.. Offsets(noted, NotedEffect.NotOffered).Select(one => one.Reason switch
    {
        NotedOffsetReason.NotFound => $"The bank also names an offset account ending {one.LastFour}, and no account here ends in that.",
        NotedOffsetReason.Several => $"The bank also names an offset account ending {one.LastFour}. More than one account here ends in that, so none is offered.",
        NotedOffsetReason.Closed => $"The bank also names {name(one.AccountId)}, which is closed, so it isn't offered.",
        NotedOffsetReason.NotWhole => $"The bank counts only a part of {name(one.AccountId)}, which can't be entered here, so it isn't offered.",
        NotedOffsetReason.OtherLoan => $"The bank also names {name(one.AccountId)}, which is another loan's offset on some of the same nights. Change that first.",
        _ => $"The bank also names {name(one.AccountId)}, which isn't an everyday, savings or offset account, so it isn't offered.",
    })];

    /// <summary>What the forecast and the interest check go by once the chosen lines are accepted, how the past charges compare, which accounts change kind, and which a closed loan gives up.</summary>
    public static string Effect(NotedTerms noted, HouseholdNames names, DateOnly today)
    {
        if (noted.Lines.Count == 0) return "Nothing is ticked, so nothing would change.";
        var (rate, offsets) = (RateText.On(noted.Result.Rates, today), noted.Result.Offsets.Where(o => !(o.From?.ToDay() > today) && !o.IsOver(today)).Select(o => o.AccountId).Distinct().Count());
        var by = $"With {(noted.Lines.Count == 1 ? "it" : "these")}, the forecast and the interest check go by {(rate is null ? "" : $"{RateText.Format(rate.RateBp)} now and ")}{(offsets == 0 ? "no offset account" : What(0, offsets))}";
        List<string> becoming = [.. noted.Result.Offsets.Where(o => !o.IsOver(today)).Select(o => names.Accounts.FirstOrDefault(a => a.Id == o.AccountId)).Where(a => a?.Kind == AccountKind.Savings).Select(a => a!.Name).Distinct()];
        var kinds = becoming.Count == 0 ? "" : $" {AccountText.List(becoming)} {(becoming.Count == 1 ? "becomes an offset account" : "become offset accounts")}.";
        var givenUp = noted.Offsets.Where(o => noted.Lines.Contains(o.Line)).SelectMany(o => o.GivenUpBy.Select(old => $" {names.AccountName(old)}, which is closed, gives up {names.AccountName(o.AccountId)} from {DayText.Short(o.From)}.")).Distinct();
        return $"{by}{(noted.Result.Interest is { } interest ? $", and {Agree(interest)}" : "")}.{kinds}{string.Concat(givenUp)}";
    }

    /// <summary>What a finished import says of them.</summary>
    public static string InImport(NotedTerms noted, string loan) => $"The bank's notes give {(HasAdded(noted) ? string.Join(" and ", new[] { Added(noted), Dated(noted) is { Count: > 0 } dated ? FirstDates(dated.Count) : "" }.Where(w => w.Length > 0)) : "something else than you have")} for {loan}";

    /// <summary>Said before an import is removed.</summary>
    public const string Stay = "Rates and offset accounts you took from the bank's notes stay, as they are the loan's own now.";

    /// <summary>Whether a loan has anything that its bank's notes give.</summary>
    public static bool HasSome(NotedTerms noted) => noted.HasTerms && (noted.Rates.Any(r => r.Effect == NotedEffect.Same) || noted.Offsets.Any(o => o.Effect == NotedEffect.Same));

    /// <summary>A rate to tick, and beneath it what the loan has then.</summary>
    public static (string Words, string Now) Line(NotedRate rate) => ($"{RateText.Format(rate.NotedBp)} {From(rate)}", !rate.HasCurrentBp ? "" : rate.Effect == NotedEffect.Differs ? $"You entered {RateText.Format(rate.CurrentBp)}" : $"Now {RateText.Format(rate.CurrentBp)}");

    /// <summary>The same for an offset. The bank's row only says that it was one on that day.</summary>
    public static (string Words, string Now) Line(NotedOffset offset, Func<string, string> name, DateOnly today) =>
        (OffsetText.Named(name(offset.AccountId), Period(offset), today), $"The bank named it on {DayText.Short(offset.NamedOn)}{(offset.Current.Count == 0 ? "" : offset.FirstDate ? $". You gave no first date{(offset.Current[0].To is null ? "" : $", and have it {Entered(offset, today)}")}" : $". You have it {Entered(offset, today)}")}");

    /// <summary>What accepting did, with the offset accounts by name while they are few.</summary>
    /// <param name="noted">With no lines chosen, so that its result is what the loan has.</param>
    public static string Done(NotedTerms noted, Func<string, string> name, DateOnly today)
    {
        var changed = noted.Result.Offsets.Where(o => !noted.Undo.Offsets.Contains(o)).Select(o => o.AccountId).Distinct().ToLookup(id => noted.Undo.Offsets.Any(o => o.AccountId == id && o.From is null));
        var (offsets, dated) = (changed[false].ToList(), changed[true].ToList());
        var added = What(noted.Result.Rates.Count(r => !noted.Undo.Rates.Contains(r)), offsets.Count);
        var (named, dates) = (offsets.Count > MostNamed ? "" : Named(offsets, name), dated.Count > MostNamed ? "" : Named(dated, name));
        var given = (added.Length, dated.Count) switch
        {
            (0, 0) => "What your bank's notes give is in",
            (0, var count) => $"{(count == 1 ? "First date" : "First dates")} of {ImportWords.Count(count, "offset account")} added from your bank's notes{dates}",
            (_, 0) => $"{added} added from your bank's notes{named}",
            (_, var count) => $"{added} added from your bank's notes{named}, with {FirstDates(count)}{dates}",
        };
        var done = $"{given}. The rate is {RateText.Format(RateText.On(noted.Result.Rates, today)!.RateBp)} now";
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

    /// <summary>Those that the loan has without a first date, which the notes give.</summary>
    private static List<string> Dated(NotedTerms noted) => [.. noted.Offsets.Where(o => o.FirstDate).Select(o => o.AccountId).Distinct()];

    private static string FirstDates(int accounts) => $"{(accounts == 1 ? "the first date" : "the first dates")} of {ImportWords.Count(accounts, "offset account")}";

    private static string Named(List<string> accounts, Func<string, string>? name) => accounts.Count == 0 || name is null ? "" : $": {AccountText.List([.. accounts.Select(name)])}";

    private static string What(int rates, int offsets) => string.Join(" and ", new[] { rates == 0 ? "" : ImportWords.Count(rates, "rate"), offsets == 0 ? "" : ImportWords.Count(offsets, "offset account") }.Where(w => w.Length > 0));

    private static OffsetPeriod Period(NotedOffset offset) => new() { AccountId = offset.AccountId, From = offset.From, To = offset.To };

    private static string Entered(NotedOffset offset, DateOnly today) => string.Join(" and ", offset.Current.Select(c => c.To is null && c.From?.ToDay() == today ? "since today" : OffsetText.When(c, today) is { Length: > 0 } when ? when : "for as long as the records go"));

    private static string From(NotedRate rate) => $"{(rate.ByThen ? "already by" : "from")} {DayText.Short(rate.From)}";
}
