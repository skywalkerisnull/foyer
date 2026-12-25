using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>How a line of an answer is marked, in a word and an icon.</summary>
public enum AnswerMark { None, Worse, Better, Same, Unknown }

/// <param name="Label">The word of the mark; empty without one.</param>
public sealed record AnswerLine(string Text, AnswerMark Mark = AnswerMark.None, string Label = "");

/// <summary>
/// What a what-if does to week-to-week money, to accounts that run out and to goals, in words. All figures are the API's. When two true
/// readings exist, the more cautious one leads and the other is told beneath it.
/// </summary>
public sealed class BudgetAnswer
{
    /// <summary>What isn't worth saying a week.</summary>
    private const long Little = 500;
    /// <summary>Money that moves once leads when the weeks wouldn't add up to it in ten years.</summary>
    private const int ManyWeeks = 520;
    private const int MostOnce = 3;
    private const long WorthSaying = 100_00;

    /// <summary>A worse time leads unless it comes to less than a twentieth of what a better one brings.</summary>
    private const int Trifle = 20;

    private enum Lead { Nothing, Later, Stretch, Once, InAll }

    private readonly ScenarioOutcome outcome;
    private readonly WeekToWeek money;
    private readonly long once, inAll;
    private readonly Lead lead;
    private readonly MoneyStretch? main;
    /// <summary>What the thirty years have after the period shown that it doesn't tell: something that starts then, or a worse time.</summary>
    private readonly MoneyStretch? later;
    private readonly IReadOnlyList<MoneyOnce> onceLater = [];
    private readonly DateOnly? startsOn;

    public BudgetAnswer(ScenarioOutcome outcome)
    {
        this.outcome = outcome;
        money = outcome.Result.Summary.WeekToWeek;
        once = money.Once.Sum(o => o.Cents);
        inAll = money.Stretches.Sum(s => s.ToUseCents) + once + money.TaxDifferenceCents;
        main = Pick(money.Stretches);
        lead = Leads();
        if (outcome.Far.Forecast.End.ToDay() <= outcome.End) return;

        var far = outcome.Far.Summary.WeekToWeek;
        later = Pick([.. far.Stretches.Where(s => s.From.ToDay() > outcome.End)]);
        onceLater = [.. far.Once.Where(o => o.On.ToDay() > outcome.End)];
        if (lead == Lead.Nothing && money.Once.Count == 0 && !far.Stretches.Any(s => s.From.ToDay() <= outcome.End && Differs(s)))
        {
            startsOn = far.Stretches.Where(Differs).Select(s => s.From.ToDay()).Concat(onceLater.Select(o => o.On.ToDay())).Select(d => (DateOnly?)d).Min();
            if (startsOn is not null) lead = Lead.Later;
        }

        // Otherwise only what is worse than anything told so far.
        if (startsOn is null && later is not null && !(IsWorse(later) && (later.Short || Cents(later) < Math.Min(0, money.Stretches.Where(s => !s.Short).Select(Cents).DefaultIfEmpty().Min()) - Little))) later = null;
        if (startsOn is null) onceLater = [.. onceLater.Where(o => o.Cents < 0)];
    }

    /// <summary>"$143 less a week", "$4,500 less in all", "$12,000 out of your cash, once" or "No change".</summary>
    public string Headline => lead switch
    {
        Lead.Once => Moved(once),
        Lead.InAll => $"{Size(inAll)} less in all",
        Lead.Stretch => HowMuch(main!),
        Lead.Later => "No change yet",
        _ => "No change",
    };

    /// <summary>The same where no heading says what it is of.</summary>
    public string HeadlineInFull => lead is Lead.Stretch or Lead.InAll ? $"{Headline} to spend or save" : Headline;

    /// <summary>When that is, as a sentence.</summary>
    public string When => lead switch
    {
        Lead.Once => money.Once.Count == 1 ? $"On {DayText.Short(money.Once[0].On)}: {money.Once[0].Name}." : $"In {money.Once.Count} parts, from {DayText.Short(money.Once[0].On)}.",
        Lead.InAll => $"By {ScenarioOutcome.Month(outcome.End)}, with what moves once and tax time counted.",
        Lead.Stretch => IsWorstYear(main!) ? $"{Days(main!)}, in the {(main!.FirstYearToUseCents < main.LastYearToUseCents ? "first" : "last")} year." : $"{Days(main!)}.",
        Lead.Later => $"This starts on {DayText.Short(startsOn!.Value)}, after the period shown.",
        _ => "As much to spend or save each week as on today's plan.",
    };

    /// <summary>How many years to look ahead to see what comes after the period shown; null when nothing does.</summary>
    public int? LookAhead
    {
        get
        {
            var from = startsOn ?? later?.From.ToDay() ?? (onceLater.Count > 0 ? onceLater[0].On.ToDay() : (DateOnly?)null) ?? outcome.FirstConcernAfter();
            return from is { } day ? ForecastAsk.Periods.Where(y => EndOf(y) >= day).Select(y => (int?)y).Min() : null;

            DateOnly EndOf(int years)
            {
                var end = outcome.Plan.Forecast.Start.ToDay().AddYears(years);
                return new(end.Year, end.Month, DateTime.DaysInMonth(end.Year, end.Month));
            }
        }
    }

    /// <summary>For a table that shows only the headline: what is worse besides it.</summary>
    public IReadOnlyList<string> Also()
    {
        var also = new List<string>();
        if (money.Stretches.Where(s => (s != main || lead != Lead.Stretch) && IsWorse(s)).MinBy(s => s.ToUseCents) is { } other) also.Add($"{Days(other)}: {HowMuch(other)}.");
        if (once < 0 && lead is not (Lead.Once or Lead.InAll)) also.Add($"{Moved(once)}.");
        if (money.TaxDifferenceCents <= -WorthSaying && lead != Lead.InAll) also.Add($"{Size(money.TaxDifferenceCents)} worse at tax time.");
        also.AddRange(After());
        return also;
    }

    /// <summary>What else there is to say of the weeks, most important first.</summary>
    public IReadOnlyList<AnswerLine> Money()
    {
        var lines = new List<string>();
        var parts = lead == Lead.Stretch && HasSpared(main!) ? main : money.Stretches.FirstOrDefault(HasSpared);
        if (lead == Lead.Stretch)
        {
            if (parts == main && Parts(main!) is { } why) lines.Add(why);
            if (!main!.Short) lines.Add(Left(main));
            if (Drift(main) is { } drift) lines.Add(drift);
        }

        if (lead != Lead.Once || money.Once.Count > 1) lines.AddRange(money.Once.Take(MostOnce).Select(Told));
        if (money.Once.Count > MostOnce) lines.Add($"{money.Once.Count - MostOnce} more like that. All of them together {(once < 0 ? "take" : "bring")} {Size(once)}.");
        // Those that differ, and when it is over.
        var before = true;
        foreach (var stretch in money.Stretches)
        {
            if (Differs(stretch)) before = false;
            if (before || lead == Lead.Stretch && stretch == main) continue;
            lines.Add($"{Days(stretch)}: {(Differs(stretch) ? HowMuch(stretch) : "the same as on today's plan")}.");
        }

        if (parts is not null && (parts != main || lead != Lead.Stretch) && Parts(parts) is { } apart) lines.Add($"{Days(parts)}: {Lower(apart)}");
        var cut = lead == Lead.Stretch ? main!.WeeklyCutCents : money.Stretches.Where(s => !s.Short).Select(s => s.WeeklyCutCents).DefaultIfEmpty().Max();
        if (cut >= Little && main is { Short: false }) lines.Add($"This counts on spending {Size(cut)} a week less than on today's plan.");
        if (Math.Abs(money.TaxDifferenceCents) >= WorthSaying)
        {
            lines.Add($"At tax time {Size(money.TaxDifferenceCents)} {(money.TaxDifferenceCents > 0 ? "more comes back, or less is owed," : "less comes back, or more is owed,")} by {ScenarioOutcome.Month(outcome.End)}. The weekly figures leave that out.");
        }

        lines.AddRange(After());
        return [.. lines.Select(l => new AnswerLine(l))];
    }

    /// <summary>"By each person's share of the accounts: Alex $72 less, Sam $71 less." Empty when there is only one person.</summary>
    public string SharesOf(IReadOnlyList<Person> people)
    {
        if (lead != Lead.Stretch || IsWorstYear(main!)) return "";
        var parts = main!.People.Select(p => (Name: people.FirstOrDefault(each => each.Id == p.PersonId)?.DisplayName, Cents: main.Short ? p.ToUseCents : p.WeeklyToUseCents))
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
            var longer = now.Days - was.Days;
            var (worse, better) = (deeper > 0 || longer > 0 || earlier > 0, deeper < 0 || longer < 0 || earlier < 0);
            var how = (worse && better, Math.Sign(deeper), Math.Sign(longer)) switch
            {
                (false, _, _) => "",
                (_, < 0, > 0) => " It is less deep, but for longer.",
                (_, > 0, < 0) => " It is for less long, but deeper.",
                _ => " It is worse in one way and better in another.",
            };
            return new($"{now.Name} would go below zero from {from}{(earlier == 0 ? "" : $", not {DayText.Short(was.From)}")}, down to {low}{(deeper == 0 ? "" : $", not {MoneyText.Dollars(was.LowestCents)}")}. {(longer == 0 ? $"{days[..^1]}, as on today's plan." : $"{days} On today's plan it is on {was.Days:N0}.")}{how}",
                worse ? AnswerMark.Worse : AnswerMark.Better, worse && better ? "Mixed" : worse ? "Worse" : "Better");
        }
    }

    /// <summary>What becomes of each goal, in the goals' order.</summary>
    public IReadOnlyList<AnswerLine> Goals() =>
        [.. outcome.PlanGoals.Join(outcome.Goals, g => g.GoalId, g => g.GoalId, (was, now) => Say(was, now, outcome.Plan.Forecast.Start.ToDay()))];

    /// <summary>The goals that change, and in a sentence each those that don't and those that can't be told.</summary>
    public IReadOnlyList<AnswerLine> GoalsInBrief()
    {
        var goals = outcome.Goals.Zip(Goals(), (goal, line) => (goal.Name, Line: line)).ToList();
        var lines = goals.Where(g => g.Line.Mark is not (AnswerMark.Same or AnswerMark.Unknown)).Select(g => g.Line).ToList();
        var (same, unknown) = (goals.Where(g => g.Line.Mark == AnswerMark.Same).Select(g => g.Name).ToList(), goals.Where(g => g.Line.Mark == AnswerMark.Unknown).Select(g => g.Name).ToList());
        if (lines.Count == 0 && same.Count > 0) lines.Add(new($"It makes no difference to when {AccountText.List(same)} {(same.Count == 1 ? "is" : "are")} reached."));
        if (unknown.Count > 0) lines.Add(new($"{AccountText.List(unknown)} can't be forecast here, so this doesn't say what the choice does to {(unknown.Count == 1 ? "it" : "them")}."));
        return lines;
    }

    private static AnswerLine Say(GoalAhead was, GoalAhead now, DateOnly today)
    {
        var name = now.Name;
        if (!now.InForecast) return new($"{name}: {(now.OnEnvelope ? "goals on envelopes can't be forecast here" : "its account isn't in the forecast")}, so this doesn't say what the choice does to it.", AnswerMark.Unknown, "Not forecast");
        if (now.ReachedOn is null)
        {
            return was.ReachedOn is null ? new($"{name}: not within reach in ten years, as on today's plan.", AnswerMark.Same, "No change")
                : new($"{name}: no longer within reach in ten years. On today's plan it is {There(was)}.", AnswerMark.Worse, "Out of reach");
        }

        var gap = now.ShortAgainOn is null ? "" : $", but short again {By(now.ShortAgainOn)}. {Back(now)}";
        if (was.ReachedOn is null)
        {
            return new($"{name}: now within reach, {By(now.ReachedOn)}{(gap.Length > 0 ? gap : ".")}{Wanted()} On today's plan it isn't in ten years.", AnswerMark.Better, now.Kept ? "In reach" : "For a while");
        }

        var (before, after) = (was.ReachedOn.ToDay(), now.ReachedOn.ToDay());
        var months = ScenarioOutcome.Months(before, after);
        var late = was.InTime && !now.InTime;
        if (was.ShortAgainOn is null && now.ShortAgainOn is null)
        {
            if (months != 0)
            {
                return new($"{name}: {ScenarioOutcome.Apart(before, after)}, {By(now.ReachedOn)} instead of {ScenarioOutcome.Month(before)}.{Wanted()}",
                    months > 0 || late ? AnswerMark.Worse : AnswerMark.Better, months > 0 ? "Later" : late ? "Too late" : "Sooner");
            }

            return Wanted() is { Length: > 0 } wanted ? new($"{name}: {There(now)}, the same month as on today's plan.{wanted}", now.InTime ? AnswerMark.Better : AnswerMark.Worse, now.InTime ? "In time" : "Too late")
                : new($"{name}: no change, {There(now)}.", AnswerMark.Same, "No change");
        }

        // It falls short again in one of them at least. Whether it is there in the end matters most, then each day by itself.
        var said = $"{name}: {There(now)}{(gap.Length > 0 ? gap : ", and it stays there.")}{Wanted()}";
        var plan = was.ShortAgainOn is null ? "On today's plan it stays there." : $"On today's plan it is short again {By(was.ShortAgainOn)}, {(was.BackOn is null ? "and not there again within ten years." : $"and there again {By(was.BackOn)}{(was.Kept ? "" : ", but not to stay")}.")}";
        var (gone, back) = (Compare(now.ShortAgainOn, was.ShortAgainOn), Compare(now.BackOn, was.BackOn));
        // Not falling short at all is better than any day of coming back.
        if (now.ShortAgainOn is null || was.ShortAgainOn is null) back = 0;
        var (worse, better) = (months > 0 || gone < 0 || back > 0 || late, months < 0 || gone > 0 || back < 0);
        if (was.Kept != now.Kept) return new($"{said} {plan}", now.Kept ? AnswerMark.Better : AnswerMark.Worse, now.Kept ? "Stays" : "Out of reach");
        if (!worse && !better) return new($"{said} That is just as on today's plan.", AnswerMark.Same, "No change");
        return new($"{said} {plan}", worse ? AnswerMark.Worse : AnswerMark.Better, worse && better ? "Mixed" : worse ? "Falls back" : "Better");

        static string Back(GoalAhead goal) => goal.BackOn is null ? "It isn't there again within ten years." : $"It is there again {By(goal.BackOn)}{(goal.Kept ? "." : ", but not to stay.")}";

        // Never comes after every day.
        static int Compare(Google.Type.Date? one, Google.Type.Date? other) => (one?.ToDay() ?? DateOnly.MaxValue).CompareTo(other?.ToDay() ?? DateOnly.MaxValue);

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

    private Lead Leads()
    {
        if (main is null && once == 0 && money.TaxDifferenceCents > -WorthSaying) return Lead.Nothing;
        if (main is not null && IsWorse(main))
        {
            // What comes in once doesn't make up for a worse time, whatever its size.
            return once < 0 && Outweighs(once, main) ? Lead.Once : Lead.Stretch;
        }

        if (inAll < 0 && (main is not null || money.TaxDifferenceCents <= -WorthSaying) && ScenarioOutcome.ToTheDollar(inAll) != 0) return Lead.InAll;
        if (main is null) return ScenarioOutcome.ToTheDollar(once) == 0 ? Lead.Nothing : Lead.Once;
        return once > 0 && Outweighs(once, main) ? Lead.Once : Lead.Stretch;
    }

    /// <summary>Whether ten years of a weekly difference wouldn't add up to an amount. A short time's is the whole of it.</summary>
    private static bool Outweighs(long cents, MoneyStretch stretch) => Int128.Abs((Int128)cents) > Int128.Abs((Int128)Cents(stretch)) * (stretch.Short ? 1 : ManyWeeks);

    /// <summary>
    /// The time to lead with. When any is worse than today's plan, it is the one in which least is left, of those at least half as bad as
    /// the worst. Otherwise the longest with a difference.
    /// </summary>
    private static MoneyStretch? Pick(IReadOnlyList<MoneyStretch> stretches)
    {
        var differing = stretches.Where(Differs).ToList();
        var most = differing.Select(s => s.ToUseCents).DefaultIfEmpty().Max();
        var worse = differing.Where(s => IsWorse(s) && (IsWorstYear(s) || -(Int128)s.ToUseCents * Trifle >= most)).ToList();
        if (worse.Count == 0) return differing.MaxBy(s => s.To.ToDay().DayNumber - s.From.ToDay().DayNumber);
        var averages = worse.Where(s => !s.Short).ToList();
        var deepest = averages.Select(Cents).DefaultIfEmpty().Min();
        var tightest = averages.Where(s => 2 * Cents(s) <= deepest).MinBy(s => s.WeeklyLeftCents - s.WeeklySparedCents);
        var brief = worse.Where(s => s.Short).MinBy(s => s.ToUseCents);
        return tightest is null || brief is not null && Outweighs(brief.ToUseCents, tightest) ? brief : tightest;
    }

    private static bool Differs(MoneyStretch stretch) => ScenarioOutcome.ToTheDollar(Cents(stretch)) != 0;

    private static bool IsWorse(MoneyStretch stretch) => Differs(stretch) && Cents(stretch) < 0;

    /// <summary>Whether an average that is no worse hides a first or last year that is.</summary>
    private static bool IsWorstYear(MoneyStretch stretch) =>
        stretch.HasFirstYearToUseCents && stretch.WeeklyToUseCents > -100 && Math.Min(stretch.FirstYearToUseCents, stretch.LastYearToUseCents) <= -Little;

    /// <summary>How much more there is to spend or save, a week or in all. What an envelope gives up to a repayment isn't spare.</summary>
    private static long Cents(MoneyStretch stretch) =>
        stretch.Short ? stretch.ToUseCents : IsWorstYear(stretch) ? Math.Min(stretch.FirstYearToUseCents, stretch.LastYearToUseCents) : stretch.WeeklyToUseCents;

    private static string HowMuch(MoneyStretch stretch) => $"{Size(Cents(stretch))} {(Cents(stretch) < 0 ? "less" : "more")} {(stretch.Short ? "in all" : "a week")}";

    private static string Moved(long cents) => $"{Size(cents)} {(cents < 0 ? "out of" : "into")} your cash, once";

    private static string Told(MoneyOnce each) => $"{Size(each.Cents)} {(each.Cents < 0 ? "goes out" : "comes in")} once, on {DayText.Short(each.On)}: {each.Name}.";

    /// <summary>What comes after the period shown.</summary>
    private IEnumerable<string> After()
    {
        if (later is not null)
        {
            var when = later.To.Equals(outcome.Far.Forecast.End) ? $"from {DayText.Short(later.From)} on" : $"from {DayText.Short(later.From)} to {DayText.Short(later.To)}";
            yield return startsOn is null ? $"After the period shown it gets worse: {when}, {HowMuch(later)}." : $"F{when[1..]}: {HowMuch(later)}.";
        }

        foreach (var each in onceLater.Take(MostOnce)) yield return startsOn is null ? $"After the period shown, {Lower(Told(each))}" : Told(each);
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
        // An envelope that gives something up leaves more over without making anyone richer.
        if (HasSpared(stretch) && then >= 0 && now >= 0) return $"About {Size(then)} a week is left over after what envelopes spend. On today's plan it is {Size(now)}.";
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
        if (!stretch.HasFirstYearToUseCents) return null;
        var (first, last) = (stretch.FirstYearToUseCents, stretch.LastYearToUseCents);
        return Math.Abs(first - last) <= Math.Max(Little, Math.Abs(stretch.WeeklyToUseCents) / 10) ? null : $"{(IsWorstYear(stretch) ? "It changes over the years" : "That is an average")}: {Say(first)} in the first year, and {Say(last)} in the last.";

        static string Say(long cents) => ScenarioOutcome.ToTheDollar(cents) == 0 ? "nothing" : $"{Size(cents)} {(cents < 0 ? "less" : "more")} a week";
    }

    private static bool HasSpared(MoneyStretch stretch) => ScenarioOutcome.ToTheDollar(stretch.Short ? stretch.SparedCents : stretch.WeeklySparedCents) != 0;

    /// <summary>
    /// The two parts of a figure when an envelope makes up for a changed repayment: "That is $71 a week less to spend from the Housing
    /// envelope, because the higher repayment comes out of it, and $6 a week more left over."
    /// </summary>
    private string? Parts(MoneyStretch stretch)
    {
        var (whole, spared, each) = stretch.Short ? (stretch.ToUseCents, stretch.SparedCents, "") : (stretch.WeeklyToUseCents, stretch.WeeklySparedCents, " a week");
        var less = spared > 0;
        var names = outcome.Result.Summary.Spared.Where(s => s.Cents > 0 == less).Select(s => s.Name).ToList();
        if (names.Count == 0) return null;
        // Worked out from the rounded figures, so that what is read adds up.
        var left = 100 * (ScenarioOutcome.ToTheDollar(whole) + ScenarioOutcome.ToTheDollar(spared));
        var rest = left == 0 ? "and just as much left over" : $"{(left < 0 == less ? "and" : "but")} {Size(left)}{each} {(left < 0 ? "less" : "more")} left over";
        return $"That is {Size(spared)}{each} {(less ? "less" : "more")} to spend {ScenarioOutcome.FromEnvelopes(names, less)[..^1]}, {rest}.";
    }

    private static string Size(long cents) => MoneyText.Dollars(Math.Abs(cents));

    private static string Lower(string words) => char.ToLowerInvariant(words[0]) + words[1..];
}
