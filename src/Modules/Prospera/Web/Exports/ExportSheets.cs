using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Excel;
using Prospera.Server.Web.Components.Forecast;

namespace Prospera.Server.Web;

/// <summary>The sheets of the Excel files. Amounts have the signs the API gives them.</summary>
internal static class ExportSheets
{
    /// <summary>For a file made while its transactions kept changing.</summary>
    public const string MayBeMissing = "Transactions were being changed while this file was made, so one may be missing. Export again to be sure.";

    public static void AddTransactions(this Workbook book, AllTransactions all, HouseholdNames names, TransactionFilter filter, DateOnly today)
    {
        var transactions = all.Rows;
        var notes = new List<string> { $"Exported on {DayText.Short(today)}. {(filter.IsSet ? $"Only: {filter.Words(names)}." : "All transactions.")}" };
        if (!all.Complete) notes.Add(MayBeMissing);
        if (filter.PersonId.Length > 0) notes.Add("Transactions of joint accounts are shown in full, not as a share.");
        if (transactions.Any(t => t.Parts.Count > 0))
        {
            notes.Add("A transaction split between categories has a row for each part." + (filter.CategoryId.Length > 0 ? " Only the parts in this category are here." : ""));
        }

        var sheet = book.AddSheet("Transactions", "Transactions", notes, new("Date"), new("Account"), new("Owners"), new("Description"), new("Category"), new("Category group"), new("Money back"),
            new("Amount", Total: true), new("Transfer to or from"), new("Part"), new("Whole transaction"), new("Note"), new("For"), new("Settled by"));
        foreach (var row in transactions)
        {
            if (row.Parts.Count == 0) Add(row, row.CategoryId, row.AmountCents, "", row.Note, row.CountsForBudgetId);
            foreach (var (i, part) in row.Parts.Index().Where(p => filter.CategoryId.Length == 0 || p.Item.CategoryId == filter.CategoryId))
            {
                Add(row, part.CategoryId, part.AmountCents, $"{i + 1} of {row.Parts.Count}", string.Join("; ", new[] { part.Note, row.Note }.Where(n => n.Length > 0)), part.CountsForBudgetId);
            }
        }

        sheet.AddTotals();

        void Add(Transaction row, string categoryId, long cents, string part, string note, string forId)
        {
            var (account, category) = (names.Account(row.AccountId), names.Category(categoryId));
            sheet.AddRow(Day(row.Date), Cell.Text(names.AccountName(row.AccountId)), Cell.Text(account is null ? "" : AccountText.Owners(account, names.People)), Cell.Text(row.Description),
                Cell.Text(category?.Name), Cell.Text(category?.Group), Cell.Text(MoneyBackText.Name(row.MoneyBack)), Cell.Money(cents), Cell.Text(row.StraightThrough ? TransferText.StraightThrough : row.TransferAccountId.Length > 0 ? names.AccountName(row.TransferAccountId) : ""),
                Cell.Text(part), Cell.Money(part.Length > 0 ? row.AmountCents : null), Cell.Text(note), Cell.Text(forId.Length > 0 ? SharingText.For(forId, names) : ""),
                Cell.Text(SettlingText.PaidFrom(row, names) ?? ""));
        }
    }

    /// <param name="budgets">Budgets for the same week or month.</param>
    /// <param name="envelopes">Every envelope, for telling two with one name apart.</param>
    public static void AddEnvelopes(this Workbook book, IReadOnlyList<(BudgetAddress At, BudgetPeriod Period)> budgets, GoalEnvelopes envelopes)
    {
        var at = budgets[0].At;
        var sheet = book.AddSheet(BudgetText.Title(at), $"Envelopes, {Days(at)}", ["Spent is less refunds. Left is carried in plus budget, less spent, plus moved.", UpTo(budgets)],
            new("Whose budget"), new("Envelope"), new("Kind"), new("Carried in", Total: true), new("Budget", Total: true), new("Spent", Total: true), new("Moved in or out", Total: true), new("Left", Total: true));
        foreach (var (address, period) in budgets)
        {
            foreach (var line in period.Envelopes.OrderBy(e => e.Kind))
            {
                sheet.AddRow(Cell.Text(address.Budget.Name), Cell.Text(envelopes.NameApart(line.EnvelopeId) ?? line.Name), Cell.Text(BudgetText.Name(line.Kind)),
                    Cell.Money(line.CarriedInCents), Cell.Money(line.BudgetCents), Cell.Money(line.SpentCents), Cell.Money(line.MovedCents), Cell.Money(line.LeftCents));
            }
        }

        sheet.AddTotals();
    }

    /// <summary>A month's weeks.</summary>
    public static void AddWeeks(this Workbook book, IReadOnlyList<(BudgetAddress At, BudgetPeriod Period)> months)
    {
        var sheet = book.AddSheet("Weeks of the month", $"Spending envelopes by week, {Days(months[0].At)}", ["Only the days in the month, and only spending envelopes, not those that set money aside.", UpTo(months)],
            new("Whose budget"), new("From"), new("To"), new("Budget", Total: true), new("Spent", Total: true));
        foreach (var (at, period) in months)
        {
            foreach (var week in period.Weeks) sheet.AddRow(Cell.Text(at.Budget.Name), Day(week.From), Day(week.To), Cell.Money(week.BudgetCents), Cell.Money(week.SpentCents));
        }

        sheet.AddTotals();
    }

    public static void AddPlanned(this Workbook book, IReadOnlyList<(BudgetAddress At, BudgetPeriod Period)> budgets)
    {
        var sheet = book.AddSheet("Planned and actual", $"Planned against actual, {Days(budgets[0].At)}", ["Bills due are counted in the rows above them too.", UpTo(budgets)],
            new("Whose budget"), new("What"), new("Planned"), new("Actual"));
        foreach (var (at, period) in budgets)
        {
            foreach (var (kind, planned, cents) in BudgetText.Actual(period)) sheet.AddRow(Cell.Text(at.Budget.Name), Cell.Text(BudgetText.Row(kind)), Cell.Money(planned), Cell.Money(cents));
            if (period.BillsPlannedCents != 0 || period.BillsActualCents != 0) sheet.AddRow(Cell.Text(at.Budget.Name), Cell.Text("Bills due"), Cell.Money(period.BillsPlannedCents), Cell.Money(period.BillsActualCents));
        }
    }

    public static void AddSharing(this Workbook book, SharedSpending sharing, HouseholdNames names, DateOnly today)
    {
        var sheet = book.AddSheet("Settling up", $"What is owed, by month, up to {DayText.Short(today)}", [sharing.On ? $"Shared spending started on {DayText.Short(sharing.From)}. Owed is what the other owes at the end of the month, negative when it is owed." : "Shared spending is off."],
            new("Whose budget"), new("With"), new("Month"), new("Bought for the other"), new("Bought by the other"), new("Paid back"), new("Owed"));
        foreach (var owed in sharing.Owed)
        {
            if (owed.OpeningCents != 0)
            {
                sheet.AddRow(Cell.Text(names.BudgetName(owed.BudgetId)), Cell.Text(SharingText.For(owed.OtherBudgetId, names)), Cell.Text("At the start"), Cell.Blank, Cell.Blank, Cell.Blank, Cell.Money(owed.OpeningCents));
            }

            foreach (var month in owed.Months.Reverse())
            {
                sheet.AddRow(Cell.Text(names.BudgetName(owed.BudgetId)), Cell.Text(SharingText.For(owed.OtherBudgetId, names)), Day(month.Month), Cell.Money(month.BoughtCents), Cell.Money(month.BoughtForCents), Cell.Money(month.PaidBackCents), Cell.Money(month.OwedCents));
            }
        }
    }

    private const string ByPerson = "A joint account, and money in or out of it, is divided by what each person owns of it. The parts add up to the household's.";

    /// <summary>The figures of a month that each person has a part of.</summary>
    private static readonly IReadOnlyList<(string Name, Func<ForecastPoint, long> Cents)> PartsOf =
    [
        ("Money in", p => p.MoneyInCents), ("Money out", p => p.MoneyOutCents), ("One-off transfers", p => p.OneOffCents), ("Loan repayments", p => p.LoanRepaymentsCents), ("Interest charged", p => p.InterestChargedCents),
        ("Interest earned", p => p.InterestEarnedCents), ("Assets", p => p.AssetsCents), ("Debts", p => p.DebtsCents), ("Net worth", p => p.NetWorthCents),
    ];

    public static void AddForecast(this Workbook book, RunForecastResponse run, HouseholdNames names, string personId, IReadOnlyList<TaxTable> tables, int oldAfter)
    {
        // The forecast has the names as they were entered.
        string Name(string accountId, string otherwise) => names.Account(accountId) is { } account && run.Accounts.Any(a => a.Id == accountId && a.Name == otherwise) ? account.Name : otherwise;
        var whose = names.People.FirstOrDefault(p => p.Id == personId) is { } one ? $"{one.DisplayName}'s share" : "household";
        var (from, to) = (DayText.Short(run.Start), DayText.Short(run.End));
        // Each person's part, when the page shows them.
        var people = PersonAhead.Of(run, names);
        var months = book.AddSheet("Forecast by month", $"Forecast, {whose}, {from} to {to}", [EstimateNote.Words, "Money, repayments and interest are what happened since the row above. Assets, debts and net worth are on the date.", .. people.Count > 0 ? [ByPerson] : Array.Empty<string>()],
            [new("Date"), new("Money in"), new("Money out"), new("One-off transfers"), new("Loan repayments"), new("Interest charged"), new("Interest earned"), new("Assets"), new("Debts"), new("Net worth"),
                .. people.SelectMany(p => PartsOf.Select(f => new Column($"{f.Name}, {p.Name}")))]);
        foreach (var (at, p) in run.Points.Index())
        {
            months.AddRow([Day(p.Date), Cell.Money(p.MoneyInCents), Cell.Money(p.MoneyOutCents), Cell.Money(p.OneOffCents), Cell.Money(p.LoanRepaymentsCents),
                Cell.Money(p.InterestChargedCents), Cell.Money(p.InterestEarnedCents), Cell.Money(p.AssetsCents), Cell.Money(p.DebtsCents), Cell.Money(p.NetWorthCents),
                .. people.SelectMany(each => PartsOf.Select(f => Cell.Money(f.Cents(each.Points[at]))))]);
        }

        var look = book.AddSheet("Worth a look", "What the forecast warns of", [EstimateNote.Words, .. run.Warnings.Count > 0 ? Array.Empty<string>() : ["The forecast itself warns of nothing."]],
            new("Date"), new("Kind"), new("What"), new("Details"));
        var capConfirmed = tables.Count > 0 && tables[0].ConcessionalCapSource?.Standing == FigureStanding.Confirmed;
        foreach (var warning in run.Warnings)
        {
            var (kind, _, what, details) = WorthALook.Say(new(warning) { Label = Name(warning.AccountId, warning.Label) }, personId.Length > 0, capConfirmed, run.Gaps);
            look.AddRow(Day(warning.Date), Cell.Text(kind), Cell.Text(what), Cell.Text(details));
        }

        foreach (var account in WorthALook.Old(run, oldAfter))
        {
            look.AddRow(Day(account.ValuedOn), Cell.Text("Old value"), Cell.Text($"{Name(account.Id, account.Name)} was last valued on {DayText.Short(account.ValuedOn)}"), Cell.Text(WorthALook.OldMore));
        }

        var balances = book.AddSheet("Forecast balances", $"Forecast balance of each account, {whose}", [EstimateNote.Words, .. people.Count > 0 ? [ByPerson] : Array.Empty<string>()],
            [new("Date"), .. run.Accounts.Select(a => new Column(Name(a.Id, a.Name))), .. people.SelectMany(p => run.Accounts.Select(a => new Column($"{Name(a.Id, a.Name)}, {p.Name}")))]);
        foreach (var (at, p) in run.Points.Index()) balances.AddRow([Day(p.Date), .. p.BalancesCents.Concat(people.SelectMany(each => each.Points[at].BalancesCents)).Select(c => Cell.Money(c))]);

        var years = book.AddSheet("Tax years", "Tax for each financial year", [EstimateNote.Words, "Still to pay is below zero for a refund."],
            new("Person"), new("Tax year"), new("Taxable income"), new("Tax for the year"), new("Taken from pay"), new("Still to pay"), new("Paid or refunded on"), new("Assumed rates"), new("Partly estimated before today"));
        var parts = book.AddSheet("Tax working", "How each year's tax is worked out", [EstimateNote.Words], new("Person"), new("Tax year"), new("Part"), new("What"), new("Amount"));
        foreach (var year in run.TaxYears.OrderBy(y => y.EndsIn).ThenBy(y => names.OrderOf(y.PersonId)))
        {
            var (person, called) = (Cell.Text(names.People.FirstOrDefault(p => p.Id == year.PersonId)?.DisplayName ?? "Someone"), Cell.Text(TaxFigures.YearName(year.EndsIn)));
            years.AddRow(person, called, Cell.Money(year.TaxableCents), Cell.Money(year.PayableCents), Cell.Money(year.WithheldCents), Cell.Money(year.SettledCents),
                year.SettledCents == 0 ? Cell.Blank : Day(year.SettledOn), Yes(year.Assumed), Yes(year.PartEstimated));
            foreach (var line in year.Lines) parts.AddRow(person, called, Cell.Text("Income"), Cell.Text(TaxAhead.Words(line.Kind, line.Label)), Cell.Money(line.Cents));
            foreach (var line in year.Components) parts.AddRow(person, called, Cell.Text("Tax"), Cell.Text(line.Name), Cell.Money(line.Cents));
        }

        var assumed = book.AddSheet("Assumptions", "What the forecast takes for granted", ["Rates are for a year. An account with a rate of its own uses that."], new("What it lacks or left out"), new("What was done"));
        foreach (var (name, rate) in new[]
        {
            ("Inflation", run.Assumptions.InflationBp), ("Wage growth", run.Assumptions.WageGrowthBp), ("Property", run.Assumptions.PropertyGrowthBp), ("Shares", run.Assumptions.SharesGrowthBp),
            ("Super, after fees and tax", run.Assumptions.SuperGrowthBp), ("Vehicles", run.Assumptions.VehicleGrowthBp),
        })
        {
            assumed.AddFact(name, Cell.Rate(rate));
        }

        foreach (var gap in run.Gaps) assumed.AddRow(Cell.Text(Name(gap.AccountId, gap.Name)), Cell.Text(gap.Message));
        foreach (var said in run.Answered) assumed.AddRow(Cell.Text(NextSteps.Which(said, names)), Cell.Text(NextSteps.Became(said)));
    }

    public static void AddGoals(this Workbook book, IReadOnlyList<GoalProgress> goals, HouseholdNames names, GoalEnvelopes envelopes, DateOnly today)
    {
        var sheet = book.AddSheet("Goals", "Goals", [$"As at {DayText.Short(today)}. For a debt, amounts are what is owed.", EstimateNote.Words],
            new("Goal"), new("Account or envelope"), new("Kind"), new("Amount wanted"), new("Wanted by"), new("Now"), new("Of the way"), new("Status"), new("Recent change a month"), new("Date at that pace"),
            new("Forecast or plan date"), new("Short on its date"), new("More a week needed"));
        var over = book.AddSheet("Goals over time", "Goals over time", ["For a debt, amounts are what is owed.", EstimateNote.Words], new("Goal"), new("Date"), new("Figures"), new("Amount"));
        var called = ToldApart.Names(goals.Select(g => (g.Goal.Id, g.Goal.Name, "")));
        foreach (var each in goals)
        {
            var name = Cell.Text(called[each.Goal.Id]);
            sheet.AddRow(name, Cell.Text(Place(each.Goal)), Cell.Text(each.IsDebt ? "Pay down" : "Save"), Cell.Money(each.Goal.TargetCents), Day(each.Goal.TargetDate),
                Cell.Money(each.NowCents), Cell.Rate(each.ProgressBp), Cell.Text(GoalText.Status(each, today)), Cell.Money(each.PaceKnown ? each.PaceMonthlyCents : null), Day(each.PaceDate),
                Day(GoalText.Expected(each, today)), Cell.Money(each.ShortCents == 0 ? null : each.ShortCents), Cell.Money(each.ExtraWeeklyCents == 0 ? null : each.ExtraWeeklyCents));
            foreach (var (figures, points) in new[] { ("Recorded", each.History), ("At the recent pace", each.Pace), ("Forecast", each.Forecast), ("Your plan", each.Plan) })
            {
                foreach (var point in points) over.AddRow(name, Day(point.Date), Cell.Text(figures), Cell.Money(point.AmountCents));
            }
        }

        string Place(Goal goal) => goal.EnvelopeId.Length == 0 ? names.AccountName(goal.AccountId)
            : $"{envelopes.NameApart(goal.EnvelopeId) ?? "An envelope"}, in {BudgetText.Budget(envelopes.BudgetIn(goal.EnvelopeId) is { } budget ? ToldApart.Of(budget, names).Name : null)}";
    }

    public static void AddLoans(this Workbook book, IReadOnlyList<LoanView> loans, HouseholdNames names, DateOnly today)
    {
        var sheet = book.AddSheet("Loans", "Loans", [$"As at {DayText.Short(today)}. Amounts owed are positive.", EstimateNote.Words],
            new("Loan"), new("Kind"), new("Owed"), new("Rate now"), new("Fixed until"), new("Repayment"), new("How often"), new("Next due"), new("From"), new("Offset by"), new("Interest charged on"), new("Paid off about"), new("Interest check"));
        var called = ToldApart.Names(loans.Select(l => (l.Account.Id, l.Account.Name, "")));
        foreach (var loan in loans)
        {
            var (rate, item) = (loan.Terms is { } terms ? RateText.On(terms.Rates, today) : null, loan.Repayments.Count > 0 ? loan.Repayments[0] : null);
            sheet.AddRow(Cell.Text(called[loan.Account.Id]), Cell.Text(AccountText.Name(loan.Account.Kind)), Cell.Money(loan.OwedCents), rate is null ? Cell.Blank : Cell.Rate(rate.RateBp), Day(loan.Terms?.FixedUntil),
                Cell.Money(item is null ? null : Math.Abs(item.AmountCents)), Cell.Text(item?.Frequency.Words() ?? ""), Day(item?.NextDue),
                Cell.Text(item is null ? "" : names.AccountName(item.AmountCents < 0 ? item.AccountId : item.OtherAccountId)),
                Cell.Text(string.Join(", ", (loan.Terms?.OffsetPeriods?.Periods ?? []).Where(p => !p.IsOver(today)).Select(p => OffsetText.Named(names.AccountName(p.AccountId), p, today)))), Cell.Money(loan.ChargedOnCents),
                Cell.Date(loan.Payoff.Kind == LoanPayoffKind.On ? loan.Payoff.On : (DateOnly?)null), Cell.Text(InterestText.InShort(loan.Check).Words));
        }
    }

    public static void AddNetWorth(this Workbook book, IReadOnlyList<NetWorthHistoryPoint> points, HouseholdNames names, DateOnly today)
    {
        var sheet = book.AddSheet("Net worth", "Net worth over time", [$"The end of each month, then {DayText.Short(today)}. An account that is added makes a step, which isn't a change in wealth."],
            [new("Date"), .. names.People.Select(p => new Column(p.DisplayName)), new("Household"), new("Accounts added")]);
        foreach (var point in points)
        {
            sheet.AddRow([
                Day(point.Date), .. names.People.Select(p => Cell.Money(point.People.FirstOrDefault(a => a.PersonId == p.Id)?.AmountCents)), Cell.Money(point.HouseholdCents),
                Cell.Text(string.Join(", ", point.AddedAccountIds.Select(id => names.Account(id)?.Name ?? "a deleted account"))),
            ]);
        }
    }

    /// <param name="person">Only this person's accounts, as the page's address says it; everyone's when it is empty or nobody.</param>
    /// <param name="show">"assets" or "debts" for only those.</param>
    /// <param name="at">What the page shows, whose grouping the rows follow. Null for every account, without groups.</param>
    /// <param name="goals">How the goals are going, when grouping by them.</param>
    public static void AddAccounts(this Workbook book, HouseholdNames names, DateOnly today, AccountsAddress? at = null, IReadOnlyList<GoalProgress>? goals = null)
    {
        var who = names.People.FirstOrDefault(p => p.Id == at?.Person);
        var sign = at?.Show;
        var byGoals = at?.By == AccountGrouping.Goals;
        var sheet = book.AddSheet("Accounts", $"Accounts{(who is null ? "" : $" of {who.DisplayName}")}{(sign is null ? "" : $", only {sign}")}", [$"Balances on {DayText.Short(today)}. What is owed is below zero. A closed account has no balance.", .. byGoals ? [EstimateNote.Words] : Array.Empty<string>()],
        [
            .. at is null ? Array.Empty<Column>() : [new("Group")],
            new("Account"), new("Kind"), new("Bank or fund"), new("Number ends in"), new("Owners"), new("Balance", Total: true), .. names.People.Select(p => new Column($"{p.DisplayName}'s part", Total: true)),
            new("Value from"), new("Closed on"), .. byGoals ? [new("Goals")] : Array.Empty<Column>(),
        ]);
        var shown = names.Accounts.Where(a => who is null || a.Owners.Any(o => o.PersonId == who.Id))
            .Where(a => sign is null || (a.HasBalanceCents && (sign == "debts" ? a.BalanceCents < 0 : a.BalanceCents > 0)))
            .OrderBy(a => a.Kind.IsDebt()).ThenBy(a => a.Kind).ThenBy(a => a.Name, StringComparer.CurrentCulture).ToLookup(a => a.ClosedOn is null, a => new AccountRow(a, PartOf(a)));
        var groups = at is null ? [new("", [.. shown[true]])] : AccountGroups.Of(shown[true].WithGoals(goals ?? []), at.By);
        foreach (var group in groups.Append(new("Closed", [.. shown[false]])))
        {
            foreach (var row in group.Rows)
            {
                var account = row.Account;
                var parts = account.HasBalanceCents ? AccountText.Parts(account, account.BalanceCents) : new Dictionary<string, long>();
                sheet.AddRow([
                    .. at is null ? Array.Empty<Cell>() : [Cell.Text(group.Name)],
                    Cell.Text(account.Name), Cell.Text(AccountText.Name(account.Kind)), Cell.Text(account.Institution), Cell.Text(account.LastFour), Cell.Text(AccountText.Owners(account, names.People)),
                    Cell.Money(account.HasBalanceCents ? account.BalanceCents : null), .. names.People.Select(p => Cell.Money(parts.TryGetValue(p.Id, out var part) ? part : null)),
                    Day(account.ValueDate), Day(account.ClosedOn),
                    .. byGoals ? [Cell.Text(string.Join("; ", row.Goals.Select(g => Said(row, g))))] : Array.Empty<Cell>(),
                ]);
            }
        }

        sheet.AddTotals();

        long? PartOf(Account account) => !account.HasBalanceCents ? null : who is null ? account.BalanceCents : AccountText.Parts(account, account.BalanceCents)[who.Id];
        string Said(AccountRow row, GoalProgress goal) =>
            string.Join(", ", new[] { $"{goal.Goal.Name}: {GoalText.Status(goal, today)}", AccountGroups.Position(row, goal) }.Where(t => t.Length > 0));
    }

    public static void AddValues(this Workbook book, IReadOnlyList<(Account Account, IReadOnlyList<RecordedValue> Values)> accounts)
    {
        var sheet = book.AddSheet("Recorded values", "Values and statement balances you recorded", ["What is owed is below zero."], new("Account"), new("Date"), new("Amount"));
        foreach (var (account, values) in accounts)
        {
            foreach (var value in values) sheet.AddRow(Cell.Text(account.Name), Day(value.Date), Cell.Money(value.AmountCents));
        }
    }

    public static void AddRecurring(this Workbook book, IReadOnlyList<RecurringItem> items, HouseholdNames names)
    {
        var sheet = book.AddSheet("Bills and income", "Bills, income and regular transfers", ["Money out is below zero."],
            new("Name"), new("Kind"), new("Account"), new("Transfer to or from"), new("Category"), new("Whose income"), new("Amount"), new("Varies"), new("How often"), new("First due"), new("Next due"),
            new("Last due"), new("Later amounts"));
        foreach (var item in items.OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.CurrentCulture))
        {
            sheet.AddRow(Cell.Text(item.Name), Cell.Text(item.Kind.ToString()), Cell.Text(names.AccountName(item.AccountId)), Cell.Text(item.OtherAccountId.Length > 0 ? names.AccountName(item.OtherAccountId) : ""),
                Cell.Text(names.Category(item.CategoryId)?.Name), Cell.Text(names.People.FirstOrDefault(p => p.Id == item.PersonId)?.DisplayName), Cell.Money(item.AmountCents), Yes(item.Varies),
                Cell.Text(item.Frequency.Words()), Day(item.FirstDue), Day(item.NextUnpaid), Day(item.LastDue), Cell.Text(string.Join("; ", item.Coming().Select(a => a.Words()))));
        }
    }

    public static void AddCategories(this Workbook book, IReadOnlyList<Category> categories)
    {
        var sheet = book.AddSheet("Categories", "Categories", [], new("Group"), new("Category"), new("For"), new("Archived"));
        foreach (var category in categories) sheet.AddRow(Cell.Text(category.Group), Cell.Text(category.Name), Cell.Text(category.Kind == CategoryKind.Income ? "Money in" : "Money out"), Yes(category.Archived));
    }

    private static Cell Day(Google.Type.Date? date) => Cell.Date(date?.ToDay());

    private static Cell Yes(bool so) => so ? Cell.Text("Yes") : Cell.Blank;

    private static string Days(BudgetAddress at) => $"{DayText.Short(at.From)} to {DayText.Short(at.To)}";

    private static string UpTo(IReadOnlyList<(BudgetAddress At, BudgetPeriod Period)> budgets) => $"What happened is counted up to {DayText.Short(budgets[0].Period.AsAt)}.";
}
