using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Prospera.Contracts.V1;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Mcp;

internal sealed record ForecastFigures(
    bool Estimate, string Note, string From, string To, IReadOnlyList<YearFigures> ByYear, Money LowestCash, string? LowestCashOn, IReadOnlyList<DebtFigures> Debts,
    IReadOnlyList<WarningFigures> Warnings, AssumptionFigures AssumedPerYear, IReadOnlyList<GapFigures> TakenForGranted);
internal sealed record YearFigures(string Date, Money NetWorth, Money Owned, Money Cash, Money Owed);
internal sealed record DebtFigures(string Name, string? ClearedOn);
internal sealed record WarningFigures(string Kind, string Date, string? Name, Money? Amount);
internal sealed record AssumptionFigures(string Inflation, string WageGrowth, string PropertyGrowth, string SharesGrowth, string SuperGrowth, string VehicleGrowth);
internal sealed record GapFigures(string Kind, string Name, int? DaysFilledIn);

internal sealed record WhatIfList(IReadOnlyList<WhatIfSaved> WhatIfs);
internal sealed record WhatIfSaved(string Id, string Name, IReadOnlyList<WhatIfPart> Changes);
internal sealed record WhatIfPart(string Kind, string? Name);

internal sealed record WhatIfComparison(bool Estimate, string Note, bool Saved, string From, string To, WhatIfFigures Forecast, IReadOnlyList<WhatIfFigures> WhatIfs);
internal sealed record WhatIfFigures(
    string Name, Money NetWorthAtEnd, Money NetWorthDifference, Money InterestCharged, Money LowestCash, string? LowestCashOn, IReadOnlyList<YearFigures> ByYear, IReadOnlyList<DebtFigures> Debts,
    IReadOnlyList<BelowZeroFigures> AccountsBelowZero, IReadOnlyList<StretchFigures> WeekToWeek, IReadOnlyList<OnceFigures> Once, IReadOnlyList<GoalThen> Goals, int ChangesNotMade);
internal sealed record BelowZeroFigures(string Name, string From, Money Lowest, string LowestOn, int Days);
internal sealed record StretchFigures(string From, string To, Money Difference, Money? DifferencePerWeek, Money? LeftOverPerWeek);
internal sealed record OnceFigures(string Name, string On, Money Amount);
internal sealed record GoalThen(string Name, string? WantedBy, string? ReachedOn, bool? InTime);

/// <summary>Where everything leads. All of it is an estimate.</summary>
[McpServerToolType]
internal sealed class ForecastTools(ProsperaApiClient api, AssistantGate gate, AssistantNote note, HomeChoices home)
{
    private const int ComparedMost = 3;
    // The home chooses which there are, and this is written before anybody has: get_overview says which.
    private const string YearsMeans = "How many years ahead: one of the numbers in get_overview. Leave out for 10, or the nearest to it.";

    [Rpc("CompareScenarios", "RecordAssistantCall")]
    [McpServerTool(Name = "get_forecast", Title = "Forecast", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("An estimate of where the household is heading if things go on as entered: net worth, cash and debts a year at a time, when debts are cleared, what to watch out for, and what was assumed. It leaves out what goes into super from pay, and all tax.")]
    public Task<Answer<ForecastFigures>> ForecastAsync(RequestContext<CallToolRequestParams> call, [Description(YearsMeans)] int? years = null, CancellationToken ct = default) => gate.RunAsync<ForecastFigures>(call, async () =>
    {
        // The baseline of a comparison with nothing has the summary too.
        var baseline = (await api.CompareScenariosAsync(new() { Years = Said.ReadYears(years, Horizons.Offered(home)) }, ct)).Baseline;
        var (forecast, summary) = (baseline.Forecast, baseline.Summary);
        var byYear = ByYear(forecast);
        (note.From, note.To, note.Rows) = (forecast.Start.ToDay(), forecast.End.ToDay(), byYear.Count);
        var a = forecast.Assumptions;
        return new(true, Said.EstimateNote, Said.Day(forecast.Start), Said.Day(forecast.End), byYear, Said.Money(summary.LowestCashCents), Said.DayOrNone(summary.LowestCashOn), Debts(summary),
            Warnings(forecast),
            new(Said.Percent(a.InflationBp), Said.Percent(a.WageGrowthBp), Said.Percent(a.PropertyGrowthBp), Said.Percent(a.SharesGrowthBp), Said.Percent(a.SuperGrowthBp), Said.Percent(a.VehicleGrowthBp)),
            // What it is, never the message, which has amounts in it.
            [.. forecast.Gaps.Select(g => new GapFigures(Said.Words(g.Kind), Said.Name(g.Name), g.DaysFilled > 0 ? g.DaysFilled : null))]);
    });

    [Rpc("ListScenarios", "RecordAssistantCall")]
    [McpServerTool(Name = "list_what_ifs", Title = "What-ifs", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The what-ifs someone saved in Prospera, and what kinds of change each one makes.")]
    public Task<Answer<WhatIfList>> WhatIfsAsync(RequestContext<CallToolRequestParams> call, CancellationToken ct) => gate.RunAsync<WhatIfList>(call, async () =>
    {
        var scenarios = await api.ListScenariosAsync(ct);
        note.Rows = scenarios.Count;
        return new([.. scenarios.Select(s => new WhatIfSaved(s.Id, Said.Name(s.Name), [.. s.Changes.Select(c => new WhatIfPart(Said.Words(c.ChangeCase), Named(c)))]))]);

        // Only what is a name and nothing else: a change's summary has its amounts.
        static string? Named(ScenarioChange change) => change.ChangeCase switch
        {
            ScenarioChange.ChangeOneofCase.OneOff => Said.Name(change.OneOff.Name),
            ScenarioChange.ChangeOneofCase.AddFlow => Said.Name(change.AddFlow.Name),
            ScenarioChange.ChangeOneofCase.BuyCar => Said.Name(change.BuyCar.Name),
            ScenarioChange.ChangeOneofCase.BuyProperty => Said.Name(change.BuyProperty.Name),
            _ => null,
        };
    });

    [Rpc("CompareScenarios", "ListScenarios", "RecordAssistantCall")]
    [McpServerTool(Name = "compare_what_ifs", Title = "Compare what-ifs", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Estimates up to three saved what-ifs beside the forecast without them: net worth, cash, debts, money left over from week to week, and goals. What each does to tax is left out. One that changes someone's pay can't be compared here, only in Prospera.")]
    public Task<Answer<WhatIfComparison>> CompareAsync(RequestContext<CallToolRequestParams> call,
        [Description("One to three ids from list_what_ifs. Each is compared on its own.")] string[] ids, [Description(YearsMeans)] int? years = null, CancellationToken ct = default) => gate.RunAsync<WhatIfComparison>(call, async () =>
    {
        if (ids.Length is < 1 or > ComparedMost) throw new AssistantRefusal($"ids: give 1 to {ComparedMost}.");
        var asked = ids.Select(id => Said.ReadId("ids", id)).ToList();
        var answer = await api.CompareScenariosAsync(new() { Years = Said.ReadYears(years, Horizons.Offered(home)), Combinations = { asked.Select(id => new Combination { ScenarioIds = { id } }) } }, ct);
        var names = (await api.ListScenariosAsync(ct)).ToDictionary(s => s.Id, s => Said.Name(s.Name));
        return Compared(true, answer.Baseline, [.. answer.Combinations.Select((c, i) => Figures(names.GetValueOrDefault(asked[i], ""), c))]);
    });

    [Rpc("TryChanges", "RecordAssistantCall")]
    [McpServerTool(Name = "try_what_if", Title = "Try a what-if", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Estimates what some changes would do, beside the forecast without them, such as buying a car, paying more off a loan or spending less. "
        + "What it does to tax is left out, which matters most for an investment property. Nothing is saved: to keep one, the person enters it in Prospera under What if. Changes to pay, wages or tax can't be tried here.")]
    public Task<Answer<WhatIfComparison>> TryAsync(RequestContext<CallToolRequestParams> call,
        [Description("1 to 20 changes, made in this order.")] WhatIfChange[] changes, [Description(YearsMeans)] int? years = null, CancellationToken ct = default) => gate.RunAsync<WhatIfComparison>(call, async () =>
    {
        var request = new TryChangesRequest { Years = Said.ReadYears(years, Horizons.Offered(home)) };
        foreach (var (i, change) in changes.Index()) request.Changes.Add((change ?? throw new AssistantRefusal($"changes[{i}]: this is empty.")).ToChange($"changes[{i}]"));
        var answer = await api.TryChangesAsync(request, ct);
        return Compared(false, answer.Baseline, [Figures("These changes", answer.Changed)]);
    });

    private WhatIfComparison Compared(bool saved, ScenarioResult baseline, IReadOnlyList<WhatIfFigures> whatIfs)
    {
        var forecast = baseline.Forecast;
        (note.From, note.To, note.Rows) = (forecast.Start.ToDay(), forecast.End.ToDay(), whatIfs.Count);
        return new(true, Said.EstimateNote, saved, Said.Day(forecast.Start), Said.Day(forecast.End), Figures("The forecast without changes", baseline), whatIfs);
    }

    // Left out on purpose: tax, which an assistant's forecast doesn't have, and each person's part of the money.
    private static WhatIfFigures Figures(string name, ScenarioResult result)
    {
        var s = result.Summary;
        return new(
            name, Said.Money(s.EndNetWorthCents), Said.Money(s.NetWorthDifferenceCents), Said.Money(s.InterestChargedCents), Said.Money(s.LowestCashCents), Said.DayOrNone(s.LowestCashOn),
            ByYear(result.Forecast), Debts(s),
            [.. s.BelowZero.Select(b => new BelowZeroFigures(Said.Name(b.Name), Said.Day(b.From), Said.Money(b.LowestCents), Said.Day(b.LowestOn), b.Days))],
            [.. s.WeekToWeek.Stretches.Select(w => new StretchFigures(
                Said.Day(w.From), Said.Day(w.To), Said.Money(w.DifferenceCents), w.Short ? null : Said.Money(w.WeeklyDifferenceCents), w.Short ? null : Said.Money(w.WeeklyLeftCents)))],
            [.. s.WeekToWeek.Once.Select(o => new OnceFigures(Said.Name(o.Name), Said.Day(o.On), Said.Money(o.Cents)))],
            [.. s.Goals.Where(g => g.InForecast).Select(g => new GoalThen(Said.Name(g.Name), Said.DayOrNone(g.WantedBy), Said.DayOrNone(g.ReachedOn), g.WantedBy is null ? null : g.InTime))],
            result.Forecast.LeftOut.Count);
    }

    private static IReadOnlyList<DebtFigures> Debts(ScenarioSummary summary) => [.. summary.Debts.Select(d => new DebtFigures(Said.Name(d.Name), Said.DayOrNone(d.ClearedOn)))];

    /// <summary>
    /// The last day and the same day of each year before it, from a month away. Not today: a run starts from yesterday's balances, and with today's
    /// from the accounts that would be what moved in one day.
    /// </summary>
    private static List<YearFigures> ByYear(RunForecastResponse forecast)
    {
        var cash = forecast.Accounts.Index().Where(a => a.Item.Kind is AccountKind.Transaction or AccountKind.Savings or AccountKind.Offset).Select(a => a.Index).ToList();
        var (soon, end) = (forecast.Start.ToDay().AddMonths(1), forecast.End.ToDay());
        return [.. forecast.Points.Where(p => p.Date.ToDay() is var day && (day == end || (day > soon && day.Month == end.Month && day.AddDays(1).Day == 1)))
            .Select(p => new YearFigures(Said.Day(p.Date), Said.Money(p.NetWorthCents), Said.Money(p.AssetsCents), Said.Money(cash.Sum(i => p.BalancesCents[i])), Said.Money(-p.DebtsCents)))];
    }

    private static IReadOnlyList<WarningFigures> Warnings(RunForecastResponse forecast)
    {
        var accounts = forecast.Accounts.ToDictionary(a => a.Id, a => Said.Name(a.Name));
        return [.. forecast.Warnings.Select(Of).OfType<WarningFigures>()];

        // Written out kind by kind: a label may be a sentence with amounts.
        WarningFigures? Of(ForecastWarning w) => w.Kind switch
        {
            ForecastWarningKind.Shortfall or ForecastWarningKind.LoanNotCleared or ForecastWarningKind.InterestOnlyEnded or ForecastWarningKind.LoanPaidOff =>
                new(Said.Words(w.Kind), Said.Day(w.Date), accounts.GetValueOrDefault(w.AccountId), Said.Money(w.Cents)),
            ForecastWarningKind.BillsPassAmount => new(Said.Words(w.Kind), Said.Day(w.Date), null, Said.Money(w.Cents)),
            ForecastWarningKind.ChangeLeftOut => new(Said.Words(w.Kind), Said.Day(w.Date), null, null),
            _ => null,
        };
    }
}
