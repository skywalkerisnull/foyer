using System.Globalization;
using Prospera.Server.Transactions;
using Caution = Prospera.Server.Forecasts.Signals.Caution;

namespace Prospera.Server;

/// <summary>Budgets, bills and income, transfers, forecasts and What if.</summary>
internal static partial class ProsperaSettings
{
    private const string Section = "Prospera:";

    /// <summary>What a choice between two budgets, periods or graphs is kept as.</summary>
    public const string Joint = "joint", Mine = "own", Week = "week", Month = "month", Cash = "cash", Off = "0", On = "1";

    public static readonly Setting<string> BudgetOpens = Own(Setting.Choice("prospera.budget_opens", Section + nameof(BudgetOpens), "Budget that opens first",
        "Whose budget you see when you open Budget. You can always change to the other one there.", Joint, [(Joint, "The joint budget"), (Mine, "Your own")])) with { Group = Budgets, Everyday = true };

    public static readonly Setting<string> BudgetPeriod = Own(Setting.Choice("prospera.budget_period", Section + nameof(BudgetPeriod), "Budget opens on",
        "Whether Budget opens on this week or this month.", Week, [(Week, "The week"), (Month, "The month")])) with { Group = Budgets };

    /// <summary>Kept beside the budgets, and changed only at <see cref="Web.BudgetForms.WeekStartsPage"/>: read it from <see cref="Prospera.Server.Budgets.WeekRule"/>, never from the settings.</summary>
    public static readonly Setting<DayOfWeek> WeekStarts = Homes(Setting.Weekday("prospera.week_starts", null, "Budget weeks start on",
        "Weekly totals change with it, past weeks' too. No balance and no record does.", DayOfWeek.Monday)) with { Takes = Takes.Converts, Group = Budgets, Everyday = true };

    // At most three months: AccountCover and SafeToSpend look at every bill in it on every page that shows a budget.
    public static readonly Setting<int> SafeWindow = Homes(Setting.Number("prospera.safe_window", Section + nameof(SafeWindow), "Safe to spend looks ahead",
        "Safe to spend keeps money for the bills due up to the next payday, or for this long when no pay is planned. The warning that an account will run short looks as far. Longer keeps more money back.", 35, 7, 92)) with { Measure = "days", Group = Budgets, Everyday = true };

    public static readonly Setting<int> MissedFor = Homes(Setting.Number("prospera.missed_for", Section + nameof(MissedFor), "Keep warning about a missed payment",
        "How long after its date a bill or pay that never came stays in Needs a look and in the budget's warnings.", 35, 28, 92)) with { Measure = "days", Group = Recurring };

    // Longer than the 7 days that are the other choice there, and than a payment can be early.
    public static readonly Setting<int> RecurringAhead = Homes(Setting.Number("prospera.recurring_ahead", Section + nameof(RecurringAhead), "Bills and income shows",
        "How far ahead Bills and income lists what's due. You can always look at the next 7 days instead.", 35, 14, 92)) with { Measure = "days", Group = Recurring };

    /// <summary>Said of each whose usual value Prospera goes by when it links, marks or settles without asking (<see cref="TransferRules.Usually"/>, <see cref="PaymentMatch.Usually"/>).</summary>
    internal const string Alone = "What Prospera links or settles by itself always goes by the usual value.";

    public static readonly Setting<int> MatchBefore = Homes(Setting.Number("prospera.match_before", Section + nameof(MatchBefore), "A payment can be early by",
        "How long before its date a payment still counts as paying a bill. A change also applies to past bills. "
        + Alone, 4, 0, 14)) with { Measure = "days", Group = Recurring };

    public static readonly Setting<int> MatchLoanBefore = Homes(Setting.Number("prospera.match_loan_before", Section + nameof(MatchLoanBefore), "A loan repayment can be early by",
        "The same for a repayment to a loan. A change also applies to past repayments. " + Alone, 7, 0, 14)) with { Measure = "days", Group = Recurring };

    // Less than half of a fortnight: a payment midway between two dates of a fortnightly bill could be for either, and which would go by the days that are looked at.
    public static readonly Setting<int> MatchAfter = Homes(Setting.Number("prospera.match_after", Section + nameof(MatchAfter), "A payment can come after its date by",
        "How long after its date a payment still counts as paying a bill. A change also applies to past bills. " + Alone, 6, 0, 6)) with { Measure = "days", Group = Recurring };

    // Never less than a payment may come after its date, so nothing is called missed while it can still be paid; and always less than MissedFor, so what's missed is warned of.
    public static readonly Setting<int> LateFor = Homes(Setting.Number("prospera.late_for", Section + nameof(LateFor), "Call a payment late for",
        "How long after its date an unpaid bill is late and still expected. After that it's missed, and Safe to spend stops keeping money for it.", 14, 7, 21)) with { Measure = "days", Group = Recurring };

    public static readonly Setting<int> MatchAmount = Homes(Setting.Number("prospera.match_amount", Section + nameof(MatchAmount), "A payment can differ from its bill by",
        "How far a payment can be from a bill's amount and still pay it. Bills whose amount changes each time take any amount. A change also applies to past bills. "
        + Alone, 5, 0, 20)) with { Measure = "%", Group = Recurring };

    // Never less than MatchAmount, or what counts as the same amount would be too different to be found.
    public static readonly Setting<int> FoundAmount = Homes(Setting.Number("prospera.recurring_found", Section + nameof(FoundAmount), "Suggest a bill when amounts are within",
        "Payments that come regularly are suggested as a bill when their amounts are this alike. Higher suggests more, such as weekly shopping.", 25, 20, 50)) with { Measure = "%", Group = Recurring };

    /// <summary>Of <see cref="BillsWhose"/>.</summary>
    public const string Everyones = "all";

    public static readonly Setting<int> BillsFrom = Own(Setting.Number("prospera.bills_from", Section + nameof(BillsFrom), "Remind me of bills from",
        "You aren't reminded of smaller ones, or of weekly and fortnightly ones, unless the bill itself says so.", 100, 0, 5000)) with { Measure = "dollars", Group = Reminders };

    public static readonly Setting<int> BillsDays = Own(Setting.Number("prospera.bills_days", Section + nameof(BillsDays), "Remind me before a bill by",
        "None is on the day itself.", 3, 0, 14)) with { Measure = "days", Group = Reminders };

    public static readonly Setting<int> BillsBigFrom = Own(Setting.Number("prospera.bills_big_from", Section + nameof(BillsBigFrom), "A big bill is from",
        "You're reminded of a big bill twice: well ahead, and again shortly before. One that comes every month is only said shortly before.", 500, 0, 20_000)) with { Measure = "dollars", Group = Reminders };

    // Foyer remembers for thirty days what it sent.
    public static readonly Setting<int> BillsBigDays = Own(Setting.Number("prospera.bills_big_days", Section + nameof(BillsBigDays), "Remind me before a big bill by",
        "How long ahead the first of the two comes.", 21, 0, Data.RecurringItemEntity.RemindDaysMax)) with { Measure = "days", Group = Reminders };

    public static readonly Setting<TimeOnly> BillsAt = Own(Setting.TimeOfDay("prospera.bills_at", Section + nameof(BillsAt), "Bill reminders come at", "By the time where you are.", new(8, 0), most: new(22, 0))) with { Group = Reminders };

    public static readonly Setting<string> BillsWhose = Own(Setting.Choice("prospera.bills_whose", Section + nameof(BillsWhose), "Whose bills to remind me of",
        "Whose bills, by the account that pays them.", Mine, [(Mine, "Mine and joint ones"), (Everyones, "Everyone's")])) with { Group = Reminders };

    public static readonly Setting<int> TransferApart = Homes(Setting.Number("prospera.transfer_apart", Section + nameof(TransferApart), "The two sides of a transfer can be apart by",
        "How far apart the two banks can date one transfer. More days suggest more, and those further apart than usual are confirmed one at a time. " + Alone, 3, 2, 6)) with { Measure = "days", Group = Transfers };

    public static readonly Setting<int> ThroughApart = Homes(Setting.Number("prospera.through_apart", Section + nameof(ThroughApart), "Money can go straight through an account within",
        "How many days after it came in the same amount can leave and be asked about as one. More days ask about more. Nothing further apart than usual is zeroed out without asking.", 3, 0, 7)) with { Measure = "days", Group = Transfers };

    public static readonly Setting<int> TransferWaits = Homes(Setting.Number("prospera.transfer_waits", Section + nameof(TransferWaits), "Money can take this long to arrive",
        "When only one side of a transfer is here, how long Prospera looks for the other. With shared spending, fewer days than usual can also alter what budgets owed each other in past weeks. "
        + Alone, 10, 7, 20)) with { Measure = "days", Group = Transfers };

    public static readonly Setting<int> TransferFee = Homes(Setting.Number("prospera.transfer_fee", Section + nameof(TransferFee), "Treat a small shortfall as a fee",
        "When a little less arrives than left, the difference is a fee if it's no more than 1 part in this many: 33 is about 3%. Any more is still on its way. With shared spending, a change can also alter past weeks. "
        + Alone, 33, 17, 66)) with { Group = Transfers };

    public static readonly Setting<int> SettleBefore = Homes(Setting.Number("prospera.settle_before", Section + nameof(SettleBefore), "A card payment covers purchases from the last",
        "How far back Prospera looks for the purchases that a payment to your card was for. Payments already settled stay as they are. " + Alone, 14, 7, 28)) with { Measure = "days", Group = Transfers };

    public static readonly Setting<int> SettleOlder = Homes(Setting.Number("prospera.settle_older", Section + nameof(SettleOlder), "Look back for a card's older purchases for up to",
        "How far back it looks when you ask for older purchases.", 60, 30, 120)) with { Measure = "days", Group = Transfers };

    public static readonly Setting<int> SettleAfter = Homes(Setting.Number("prospera.settle_after", Section + nameof(SettleAfter), "A purchase can show up after its card payment by",
        "Cards can date a purchase a few days after you paid for it. With shared spending, a change can also alter what budgets owed each other in past weeks.", 3, 0, 6)) with { Measure = "days", Group = Transfers };

    // Thirty years is as far as the engine is asked for anything, and what its memory is measured by.
    public static readonly Setting<IReadOnlyList<int>> Horizons = Homes(Setting.Numbers("prospera.horizons", Section + nameof(Horizons), "Forecasts can look ahead",
        "The numbers of years you can choose between, with commas. Up to four are offered, the shortest first.", [1, 5, 10, 30], 1, 30)) with { Measure = "years", Group = Forecasts, Everyday = true };

    public static readonly Setting<string> FirstGraph = Own(Setting.Choice("prospera.first_graph", Section + nameof(FirstGraph), "Forecast opens on",
        "The graph you see first on Forecast.", Cash, [(Cash, "Cash"), ("balances", "Balances"), ("worth", "Net worth"), ("debts", "Debts")])) with { Group = Forecasts, Everyday = true };

    // A choice and not a flag, since the screens that have the cookie already have it as "1".
    public static readonly Setting<string> EachPerson = Screens(Setting.Choice("prospera.each_person", Section + nameof(EachPerson), "Show each person in graphs",
        "Whether the forecast's graphs show each person as well as the household. Changing it on Forecast changes it for that screen.", Off, [(Off, "The household only"), (On, "Each person too")])) with { Cookie = "prospera.each-person", Group = Forecasts };

    public static readonly Setting<string> LikelyRange = Screens(Setting.Choice("prospera.likely_range", Section + nameof(LikelyRange), "Show the likely range of money at hand",
        "Between which amounts your money at hand is likely to be, going by your own past. Changing it on Forecast changes it for that screen.", On, [(On, "Yes"), (Off, "No")])) with { Cookie = "prospera.likely-range", Group = Forecasts };

    // No is the rule there was before: a payment of OneOffSize or more that is far bigger than all the rest is still left out.
    public static readonly Setting<bool> LeaveOutUnusual = Homes(Setting.Flag("prospera.leave_out_unusual", Section + nameof(LeaveOutUnusual), "Forecasts leave out what's unusual",
        "Payments far bigger than usual for their category aren't repeated. If no, only large one-offs are left out.", true)) with { Group = Forecasts };

    public static readonly Setting<bool> ExpectDearMonths = Homes(Setting.Flag("prospera.expect_dear_months", Section + nameof(ExpectDearMonths), "Expect dear months",
        "If a category cost more or less in the same months of each of the last two or three years, forecasts expect that again. If no, every month is the same.", true)) with { Group = Forecasts };

    // No less than RecentPayments.LeastToSpreadCents: a smaller one always counts as it is, and has no buttons to say that it will happen again.
    public static readonly Setting<int> OneOffSize = Homes(Setting.Number("prospera.one_off_size", Section + nameof(OneOffSize), "A large one-off is from",
        "A payment or transfer this big isn't repeated in forecasts if it's more than four weeks of all the rest and nothing like it came before. This matters most while unusual payments aren't left out, as otherwise smaller ones can be left out too.",
        (int)(Server.Forecasts.RecentPayments.UsualOnceCents / 100), (int)(Server.Forecasts.RecentPayments.LeastToSpreadCents / 100), 20_000)) with { Measure = "dollars", Group = Forecasts };

    // The values are the names in Caution: four, three and two and a half spreads.
    public static readonly Setting<string> UnusualCaution = Homes(Setting.Choice("prospera.unusual_caution", Section + nameof(UnusualCaution), "Which payments forecasts leave out",
        "How far from the usual a payment must be to be left out.", nameof(Caution.Usual),
        [(nameof(Caution.OnlyWhatIsPlain), "Only what is plainly a one-off"), (nameof(Caution.Usual), "What is probably a one-off"), (nameof(Caution.More), "Anything that may be a one-off")])) with { Group = Forecasts };

    public static readonly Setting<string> IndexMonth = Homes(Setting.Choice("prospera.index_month", Section + nameof(IndexMonth), "Prices and pay rise in",
        "The month when forecasts raise pay, bills, rent and spending each year. Tax years always start on 1 July.", "7",
        [.. Enumerable.Range(1, 12).Select(m => (m.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m)))])) with { Group = Forecasts };

    // Every month has a 28th.
    public static readonly Setting<int> IndexDay = Homes(Setting.Number("prospera.index_day", Section + nameof(IndexDay), "Day of the month prices and pay rise on", "From the 1st to the 28th.", 1, 1, 28)) with { Group = Forecasts };

    public static readonly Setting<int> CarLoanGuess = Homes(Setting.Number("prospera.loan_guess_car", Section + nameof(CarLoanGuess), "Guess for a car loan's rate",
        "The interest a What if starts with for a new car loan. You can change it in each one.", 8, 0, 30)) with { Measure = "% a year", Group = Forecasts };

    public static readonly Setting<int> HomeLoanGuess = Homes(Setting.Number("prospera.loan_guess_home", Section + nameof(HomeLoanGuess), "Guess for a home loan's rate",
        "The interest a What if starts with when you have no home loan to go by.", 6, 0, 30)) with { Measure = "% a year", Group = Forecasts };

    // Kept in hundredths of a percent, as the engine has rates.
    public static readonly Setting<string> WhatIfRate = Homes(Setting.Choice("prospera.what_if_rate", Section + nameof(WhatIfRate), "What if: interest rate rise to start with",
        "How much a What if about interest rates raises them to begin with.", "50", [("25", "0.25%"), ("50", "0.5%"), ("75", "0.75%"), ("100", "1%"), ("150", "1.5%"), ("200", "2%"), ("300", "3%")])) with { Group = Forecasts };

    public static readonly Setting<int> WhatIfCarMonths = Homes(Setting.Number("prospera.what_if_car_months", Section + nameof(WhatIfCarMonths), "What if: length of a car loan to start with",
        "How long a What if gives a new car loan to begin with.", 60, 12, 84)) with { Measure = "months", Group = Forecasts };

    // Never nothing: with no deposit and no costs, savings would say nothing about a price.
    public static readonly Setting<int> WhatIfDeposit = Homes(Setting.Number("prospera.what_if_deposit", Section + nameof(WhatIfDeposit), "What if: deposit to start with",
        "How much of a property's price a What if pays as the deposit to begin with.", 20, 5, 100)) with { Measure = "% of the price", Group = Forecasts };

    public static readonly Setting<int> WhatIfCosts = Homes(Setting.Number("prospera.what_if_costs", Section + nameof(WhatIfCosts), "What if: buying costs to start with",
        "Stamp duty, legal work and the rest, as a What if about buying a property begins with them.", 5, 0, 15)) with { Measure = "% of the price", Group = Forecasts };

    public static readonly Setting<int> ForecastsRemembered = Runs(Setting.Number("prospera.forecasts_remembered", Section + "Forecast:Remembered", "Forecasts kept ready",
        "How many worked-out forecasts are kept in memory, so opening one again is quick.", 40, 10, 200));

    public static readonly Setting<int> ForecastMemory = Runs(Setting.Number("prospera.forecast_memory", Section + "Forecast:MemoryMegabytes", "Memory for forecasts kept ready",
        "How much memory they can take together. One bigger than this is worked out each time.", 16, 4, 128)) with { Measure = "MB" };

    public static readonly Setting<int> ForecastsAtOnce = Runs(Setting.Number("prospera.forecasts_at_once", Section + "Forecast:AtOnce", "Processors for forecasts",
        "How many processors can work on forecasts at once. It's never more than the server has.", 2, 1, 8));

    private static IReadOnlyList<Setting> Planning =>
    [
        BudgetOpens, WeekStarts, BudgetPeriod, SafeWindow, RecurringAhead, LateFor, MissedFor, MatchBefore, MatchLoanBefore, MatchAfter, MatchAmount, FoundAmount,
        BillsFrom, BillsDays, BillsBigFrom, BillsBigDays, BillsAt, BillsWhose,
        TransferApart, ThroughApart, TransferWaits, TransferFee, SettleBefore, SettleOlder, SettleAfter,
        Horizons, FirstGraph, EachPerson, LikelyRange, LeaveOutUnusual, UnusualCaution, OneOffSize, ExpectDearMonths, IndexMonth, IndexDay, CarLoanGuess, HomeLoanGuess, WhatIfRate, WhatIfCarMonths, WhatIfDeposit, WhatIfCosts,
        ForecastsRemembered, ForecastMemory, ForecastsAtOnce,
    ];
}
