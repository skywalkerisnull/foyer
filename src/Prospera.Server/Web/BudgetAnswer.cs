using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>How a line of an answer is marked, in a word and an icon.</summary>
public enum AnswerMark { None, Worse, Better, Same }

/// <param name="Label">The word of the mark; empty without one.</param>
public sealed record AnswerLine(string Text, AnswerMark Mark = AnswerMark.None, string Label = "");

/// <summary>What a what-if does to week-to-week money, to accounts that run out and to goals, in words. All figures are the API's.</summary>
public sealed class BudgetAnswer
{
    /// <summary>What isn't worth saying a week.</summary>
    private const long Little = 500;
    /// <summary>Money that moves once leads when the weeks wouldn't add up to it in ten years.</summary>
    private const int ManyWeeks = 520;
    private const int MostOnce = 3;

    private readonly ScenarioOutcome outcome;
    private readonly WeekToWeek money;
    private readonly long once;

    public BudgetAnswer(ScenarioOutcome outcome)
    {
        this.outcome = outcome;
        money = outcome.Result.Summary.WeekToWeek;
        once = money.Once.Sum(o => o.Cents);
        Main = money.Stretches.FirstOrDefault(Differs);
        LeadsWithOnce = ScenarioOutcome.ToTheDollar(once) != 0 && (Main is null || (Int128)Math.Abs(once) > (Main.Short ? Math.Abs(Main.DifferenceCents) : (Int128)Math.Abs(Main.WeeklyDifferenceCents) * ManyWeeks));
        // Short ones aren't averages, and nothing is tight about more money.
        var tightest = money.Stretches.Where(s => !s.Short && Differs(s) && s.WeeklyDifferenceCents < 0).MinBy(s => s.WeeklyLeftCents);
        Tightest = tightest ?? (Main is { Short: false } ? Main : null);
    }

    /// <summary>The first days with a difference in weekly money; null when there are none.</summary>
    private MoneyStretch? Main { get; }

    private MoneyStretch? Tightest { get; }

    /// <summary>Whether what moves once matters more than the weeks.</summary>
    private bool LeadsWithOnce { get; }

    /// <summary>"$143 less a week", "$4,500 less in all", "$12,000 out of your cash, once" or "No change".</summary>
    public string Headline => LeadsWithOnce ? $"{Size(once)} {(once < 0 ? "out of" : "into")} your cash, once" : Main is null ? "No change" : HowMuch(Main);

    /// <summary>When that is, as a sentence.</summary>
    public string When => LeadsWithOnce ? money.Once.Count == 1 ? $"On {DayText.Short(money.Once[0].On)}: {money.Once[0].Name}." : $"In {money.Once.Count} parts, from {DayText.Short(money.Once[0].On)}."
        : Main is null ? "As much is left over each week as on today's plan." : $"{Days(Main)}.";

    /// <summary>What else there is to say of the weeks, most important first.</summary>
    public IReadOnlyList<AnswerLine> Money()
    {
        var lines = new List<AnswerLine>();
        if (Tightest is not null && Tightest == Main && !LeadsWithOnce) lines.Add(new(Left(Main)));
        if (Main is not null && !LeadsWithOnce && Drift(Main) is { } drift) lines.Add(new(drift));
        if (!LeadsWithOnce || money.Once.Count > 1) lines.AddRange(OneByOne());
        var after = LeadsWithOnce ? Main is null ? [] : money.Stretches.SkipWhile(s => s != Main) : money.Stretches.SkipWhile(s => s != Main).Skip(1);
        foreach (var stretch in after) lines.Add(new($"{Days(stretch)}: {(Differs(stretch) ? HowMuch(stretch) : "the same as on today's plan")}."));
        if (Tightest is not null && (Tightest != Main || LeadsWithOnce)) lines.Add(new($"{(money.Stretches.Count(Differs) > 1 ? $"The tightest time is {Lower(Days(Tightest))}. " : "")}{Left(Tightest)}"));
        if (Spared() is { } spared) lines.Add(new(spared));
        if (Math.Abs(money.TaxDifferenceCents) >= 100_00)
        {
            lines.Add(new($"At tax time {Size(money.TaxDifferenceCents)} {(money.TaxDifferenceCents > 0 ? "more comes back, or less is owed," : "less comes back, or more is owed,")} by {ScenarioOutcome.Month(outcome.End)}. The weekly figures leave that out."));
        }

        return lines;
    }

    /// <summary>"By your shares of the accounts: Alex $72 less, Sam $71 less." Empty when only one person has any of it.</summary>
    public string Shares(IReadOnlyList<Person> people)
    {
        if (Main is null || LeadsWithOnce) return "";
        var parts = Main.People.Select(p => (Name: people.FirstOrDefault(each => each.Id == p.PersonId)?.DisplayName, Cents: Main.Short ? p.DifferenceCents : p.WeeklyDifferenceCents))
            .Where(p => p.Name is not null && ScenarioOutcome.ToTheDollar(p.Cents) != 0).ToList();
        return parts.Count == 0 || people.Count < 2 ? "" : parts.Count == 1 ? $"All of that is in {parts[0].Name}'s share of the accounts."
            : $"By each person's share of the accounts: {string.Join(", ", parts.Select(p => $"{p.Name} {Size(p.Cents)} {(p.Cents < 0 ? "less" : "more")}"))}.";
    }

    /// <summary>The everyday, offset and savings accounts that go below zero, now or then, and what is different about it.</summary>
    public IReadOnlyList<AnswerLine> BelowZero()
    {
        var (before, after) = (outcome.Plan.Summary.BelowZero.ToDictionary(b => b.AccountId), outcome.Result.Summary.BelowZero);
        var lines = after.Select(a => Say(before.GetValueOrDefault(a.AccountId), a)).ToList();
        lines.AddRange(before.Values.Where(b => after.All(a => a.AccountId != b.AccountId))
            .Select(b => new AnswerLine($"{b.Name} would no longer go below zero. On today's plan it does from {DayText.Short(b.From)}, down to {MoneyText.Dollars(b.LowestCents)}.", AnswerMark.Better, "Better")));
        if (lines.Count == 0) lines.Add(new("No everyday, offset or savings account goes below zero."));
        return [.. lines.OrderBy(l => l.Mark != AnswerMark.Worse)];

        static AnswerLine Say(AccountBelowZero? was, AccountBelowZero now)
        {
            var (from, low) = (DayText.Short(now.From), MoneyText.Dollars(now.LowestCents));
            var days = now.Days == 1 ? "That is on one day." : $"It is below zero on {now.Days:N0} days.";
            if (was is null) return new($"{now.Name} would go below zero from {from}, down to {low} on {DayText.Short(now.LowestOn)}. {days} On today's plan it never does.", AnswerMark.Worse, "Runs short");
            var (deeper, earlier) = (ScenarioOutcome.ToTheDollar(was.LowestCents) - ScenarioOutcome.ToTheDollar(now.LowestCents), was.From.ToDay().DayNumber - now.From.ToDay().DayNumber);
            if ((deeper, earlier, was.Days) == (0, 0, now.Days)) return new($"{now.Name} goes below zero from {from}, down to {low}, just as on today's plan.", AnswerMark.Same, "No change");
            var worse = deeper > 0 || deeper == 0 && (earlier > 0 || earlier == 0 && now.Days > was.Days);
            return new($"{now.Name} would go below zero from {from}{(earlier == 0 ? "" : $", not {DayText.Short(was.From)}")}, down to {low}{(deeper == 0 ? "" : $", not {MoneyText.Dollars(was.LowestCents)}")}. {(was.Days == now.Days ? $"{days[..^1]}, as on today's plan." : $"{days} On today's plan it is on {was.Days:N0}.")}",
                worse ? AnswerMark.Worse : AnswerMark.Better, worse ? "Worse" : "Better");
        }
    }

    /// <summary>What becomes of each goal, in the goals' order.</summary>
    public IReadOnlyList<AnswerLine> Goals() =>
        [.. outcome.PlanGoals.Join(outcome.Goals, g => g.GoalId, g => g.GoalId, (was, now) => Say(was, now, outcome.Plan.Forecast.Start.ToDay()))];

    private static AnswerLine Say(GoalAhead was, GoalAhead now, DateOnly today)
    {
        var name = now.Name;
        if (!now.InForecast) return new($"{name}: not affected by this forecast, which only follows goals on open accounts.", AnswerMark.Same, "Not in it");
        if (now.ReachedOn is null)
        {
            return was.ReachedOn is null ? new($"{name}: not within reach in ten years, as on today's plan.", AnswerMark.Same, "No change")
                : new($"{name}: no longer within reach in ten years. On today's plan it is {There(was)}.", AnswerMark.Worse, "Out of reach");
        }

        if (was.ReachedOn is null) return new($"{name}: now within reach, {By(now.ReachedOn)}.{Wanted()} On today's plan it isn't in ten years.", AnswerMark.Better, "In reach");
        if (now.ShortAgainOn is { } gone && !gone.Equals(was.ShortAgainOn))
        {
            var back = now.BackOn is { } on ? $"It is there again {By(on)}." : "It isn't there again within ten years.";
            return new($"{name}: {There(now)}, but short again {By(gone)}. {back} {(was.ShortAgainOn is { } then ? $"On today's plan it is short again {By(then)}." : "On today's plan it stays there.")}",
                was.ShortAgainOn is null || gone.ToDay() < was.ShortAgainOn.ToDay() ? AnswerMark.Worse : AnswerMark.Better, was.ShortAgainOn is null || gone.ToDay() < was.ShortAgainOn.ToDay() ? "Falls back" : "Lasts longer");
        }

        if (was.ShortAgainOn is not null && now.ShortAgainOn is null) return new($"{name}: {There(now)}, and it stays there. On today's plan it is short again {By(was.ShortAgainOn)}.", AnswerMark.Better, "Stays");
        var (before, after) = (was.ReachedOn.ToDay(), now.ReachedOn.ToDay());
        return ScenarioOutcome.Months(before, after) switch
        {
            0 when Wanted() is { Length: > 0 } wanted => new($"{name}: {There(now)}, the same month as on today's plan.{wanted}", now.InTime ? AnswerMark.Better : AnswerMark.Worse, now.InTime ? "In time" : "Too late"),
            0 => new($"{name}: no change, {There(now)}.", AnswerMark.Same, "No change"),
            var months => new($"{name}: {ScenarioOutcome.Apart(before, after)}, {By(now.ReachedOn)} instead of {ScenarioOutcome.Month(before)}.{Wanted()}",
                months > 0 ? AnswerMark.Worse : AnswerMark.Better, months > 0 ? "Later" : "Sooner"),
        };

        string There(GoalAhead goal) => goal.ReachedOn.ToDay() == today ? "already there" : $"there {By(goal.ReachedOn)}";

        static string By(Google.Type.Date date) => $"by the end of {ScenarioOutcome.Month(date.ToDay())}";

        // Only when it makes the difference.
        string Wanted()
        {
            if (now.WantedBy is null) return "";
            return now.InTime == was.InTime ? "" : now.InTime ? $" That is in time for {DayText.Short(now.WantedBy)}, when it is wanted." : now.ReachedOn.ToDay() <= now.WantedBy.ToDay() ? $" There isn't enough on {DayText.Short(now.WantedBy)}, when it is wanted."
                : $" That is after {DayText.Short(now.WantedBy)}, when it is wanted.";
        }
    }

    private static bool Differs(MoneyStretch stretch) => ScenarioOutcome.ToTheDollar(stretch.Short ? stretch.DifferenceCents : stretch.WeeklyDifferenceCents) != 0;

    private static string HowMuch(MoneyStretch stretch)
    {
        var cents = stretch.Short ? stretch.DifferenceCents : stretch.WeeklyDifferenceCents;
        return $"{Size(cents)} {(cents < 0 ? "less" : "more")} {(stretch.Short ? "in all" : "a week")}";
    }

    private string Days(MoneyStretch stretch)
    {
        var (from, to) = (DayText.Short(stretch.From), DayText.Short(stretch.To));
        return (stretch.From.Equals(outcome.Plan.Forecast.Start), stretch.To.Equals(outcome.Plan.Forecast.End)) switch
        {
            (true, true) => "From today on",
            (true, false) => $"From today to {to}",
            (false, true) => $"From {from} on",
            _ => $"From {from} to {to}",
        };
    }

    /// <summary>What is left over in some weeks, with the what-if and without.</summary>
    private static string Left(MoneyStretch stretch)
    {
        var (then, now) = (stretch.WeeklyLeftCents, stretch.WeeklyLeftCents - stretch.WeeklyDifferenceCents);
        return (then >= 0, now >= 0) switch
        {
            (true, true) => $"About {Size(then)} a week is left over then. On today's plan it is {Size(now)}.",
            (true, false) => $"About {Size(then)} a week is left over then. On today's plan {Size(now)} a week more goes out than comes in.",
            (false, true) => $"About {Size(then)} a week more goes out than comes in then. On today's plan {Size(now)} a week is left over.",
            (false, false) => $"About {Size(then)} a week more goes out than comes in then. On today's plan it is {Size(now)}.",
        };
    }

    /// <summary>For an average that hides a rise or fall over the years.</summary>
    private static string? Drift(MoneyStretch stretch)
    {
        if (!stretch.HasFirstYearWeeklyCents) return null;
        var (first, last) = (stretch.FirstYearWeeklyCents, stretch.LastYearWeeklyCents);
        return Math.Abs(first - last) <= Math.Max(Little, Math.Abs(stretch.WeeklyDifferenceCents) / 10) ? null : $"That is an average: {Say(first)} in the first year, and {Say(last)} in the last.";

        static string Say(long cents) => ScenarioOutcome.ToTheDollar(cents) == 0 ? "nothing" : $"{Size(cents)} {(cents < 0 ? "less" : "more")} a week";
    }

    private IEnumerable<AnswerLine> OneByOne()
    {
        foreach (var each in money.Once.Take(MostOnce)) yield return new($"{Size(each.Cents)} {(each.Cents < 0 ? "goes out" : "comes in")} once, on {DayText.Short(each.On)}: {each.Name}.");
        if (money.Once.Count > MostOnce) yield return new($"{money.Once.Count - MostOnce} more like that. All of them together {(once < 0 ? "take" : "bring")} {Size(once)}.");
    }

    /// <summary>A changed repayment that its envelope makes up for, so that the weekly figure isn't taken for spare money.</summary>
    private string? Spared()
    {
        var stretch = Main is { Short: false } && Math.Abs(Main.WeeklySparedCents) >= Little ? Main : money.Stretches.FirstOrDefault(s => !s.Short && Math.Abs(s.WeeklySparedCents) >= Little);
        if (stretch is null) return null;
        var less = stretch.WeeklySparedCents > 0;
        var names = outcome.Result.Summary.Spared.Where(s => s.Cents > 0 == less).Select(s => s.Name).ToList();
        if (names.Count == 0) return null;
        return $"{Size(stretch.WeeklySparedCents)} a week {(less ? "less" : "more")} is left to spend {ScenarioOutcome.FromEnvelopes(names, less)} The weekly figure counts on that.";
    }

    private static string Size(long cents) => MoneyText.Dollars(Math.Abs(cents));

    private static string Lower(string words) => char.ToLowerInvariant(words[0]) + words[1..];
}
