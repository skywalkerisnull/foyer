using System.Net;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// Stage 4: a few what-ifs, on the household's own accounts and items as they are now. One that has the name of an existing
/// scenario is left alone, whatever is in that one.
/// </summary>
internal sealed class ScenarioStage(Ready ready, TextWriter output)
{
    private const int Whole = 10_000;
    private const int MonthsOff = 6;
    /// <summary>The most that can be compared with the baseline at once.</summary>
    private const int AtOnce = 3;

    private readonly ProsperaApi api = ready.Api;
    private readonly DateOnly today = ready.Today;
    private readonly List<string> done = [];

    private sealed record Draft(string Name, string Note, IReadOnlyList<ScenarioChange> Changes);

    public string Current { get; private set; } = "starting";

    /// <summary>The what-ifs that were added whole.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server has scenarios yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        try
        {
            await api.GetAsync<ListScenariosResponse>("/prospera/v1/scenarios", ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    /// <summary>Works out every what-if, then adds those that aren't there.</summary>
    /// <returns>The changes that the forecast can't make.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var names = (await api.GetAsync<ListScenariosResponse>("/prospera/v1/scenarios", ct)).Scenarios.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leftOut = new List<string>();
        var drafts = await DraftAsync(leftOut, ct);
        var there = drafts.Where(d => names.Contains(d.Name)).Select(d => d.Name).ToList();

        var added = new List<Scenario>();
        foreach (var draft in drafts.Where(d => !names.Contains(d.Name)))
        {
            Current = $"adding \"{draft.Name}\", which may be there without all of its changes: remove it before you run this again";
            var scenario = await api.PostAsync<Scenario>("/prospera/v1/scenarios", new CreateScenarioRequest { Name = draft.Name, Note = draft.Note }, ct);
            foreach (var change in draft.Changes) scenario = await api.PostAsync<Scenario>($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { ScenarioId = scenario.Id, Change = change }, ct);
            added.Add(scenario);
            done.Add(draft.Name);
        }

        output.WriteLine($"  {added.Count} what-ifs added");
        output.WriteLine($"  {there.Count} already there and left alone{(there.Count > 0 ? $": {string.Join(", ", there)}" : "")}");
        foreach (var line in leftOut) output.WriteLine($"  Left out: {line}");

        Current = "comparing the what-ifs";
        return await CompareAsync(added, ct);
    }

    private async Task<IReadOnlyList<Draft>> DraftAsync(List<string> leftOut, CancellationToken ct)
    {
        var (accounts, _, second) = await HouseholdAccounts.FindAsync(api, HouseholdAccounts.ForForecast, ct);
        var month = new DateOnly(today.Year, today.Month, 1);
        var drafts = new List<Draft>();
        if (await SpendLessAsync(accounts, month.AddMonths(2), leftOut, ct) is { } less) drafts.Add(less);
        drafts.Add(new("Rates up 1%", "Every variable loan and the savings account go up by one point. The car loan is fixed.",
            [new() { ShiftRates = new() { Scope = RateScope.Both, From = HistoryStage.ToDate(month.AddMonths(3)), DeltaBp = 100 } }]));
        if (await TimeOffAsync(accounts, second, month.AddMonths(3), leftOut, ct) is { } off) drafts.Add(off);
        drafts.Add(BuyCar(accounts, second, month.AddMonths(6)));
        return drafts;
    }

    /// <summary>
    /// Paying more off a loan with an offset gains nothing by itself, because the money would have sat in the offset or the everyday
    /// account. So this one spends less, and pays off the loan what that saves.
    /// </summary>
    private async Task<Draft?> SpendLessAsync(IReadOnlyDictionary<AccountKey, Account> accounts, DateOnly from, List<string> leftOut, CancellationToken ct)
    {
        const string name = "Spend less, pay off the home loan";
        var joint = (await api.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets", ct)).Budgets.Single(b => b.PersonId.Length == 0);
        var envelopes = (await api.GetAsync<ListEnvelopesResponse>($"/prospera/v1/budgets/{joint.Id}/envelopes", ct)).Envelopes;
        var changes = new List<ScenarioChange>();
        var savedWeekly = 0L;
        foreach (var (envelope, keptBp) in new[] { (BudgetDesign.Overspent, 6_000), (BudgetDesign.MovedFrom, 8_500), ("Holidays", 7_500) })
        {
            if (envelopes.FirstOrDefault(e => e.Name == envelope && e.WeeklyCents > 0) is not { } there) continue;
            savedWeekly += there.WeeklyCents * (Whole - keptBp) / Whole;
            changes.Add(new() { ChangeSpending = new() { SpendingId = there.Id, From = HistoryStage.ToDate(from), PercentBp = keptBp } });
        }

        var repayment = (await api.GetAsync<AccountTerms>($"/prospera/v1/accounts/{accounts[HomeLoan].Id}/terms", ct)).Loan is { RepaymentFrequency: Frequency.Monthly } loan ? loan.SetRepaymentCents : 0;
        if (changes.Count == 0 || repayment == 0)
        {
            leftOut.Add($"\"{name}\", because {(repayment == 0 ? "the home loan has no monthly repayment of its own" : "its envelopes aren't there")}");
            return null;
        }

        // Four weeks of it, so that the joint account keeps a little: it gets by on little more than it needs.
        var extra = savedWeekly * 4 / 1000 * 1000;
        changes.Add(new() { SetRepayment = new() { LoanId = accounts[HomeLoan].Id, From = HistoryStage.ToDate(from), RepaymentCents = repayment + extra } });
        return new(name, $"Less eating out, groceries and holidays: {Report.Money(savedWeekly)} a week. Four weeks of that, {Report.Money(extra)}, goes on the home loan each month.", changes);
    }

    /// <summary>Six months without the second person's pay. Their share of the costs comes out of the offset meanwhile.</summary>
    private async Task<Draft?> TimeOffAsync(IReadOnlyDictionary<AccountKey, Account> accounts, string second, DateOnly from, List<string> leftOut, CancellationToken ct)
    {
        var name = $"{second} takes six months off";
        var items = (await api.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring", ct)).Items;
        var account = accounts[Second].Id;
        var pay = items.FirstOrDefault(i => i.Kind == RecurringKind.Income && i.AccountId == account && BudgetStage.Text(i.MatchText) == "NORTHSHORE HEALTH SALARY");
        var contributions = items.Where(i => i.Kind == RecurringKind.Transfer && i.AccountId == account && i.OtherAccountId == accounts[Joint].Id && i.AmountCents < 0).ToList();
        var hasDetails = false;
        try
        {
            hasDetails = pay is not null && await api.GetAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay", ct) is not null;
        }
        catch (ApiException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            // Said below.
        }

        if (!hasDetails || contributions.Count == 0 || contributions.Any(i => i.Frequency != Frequency.Monthly))
        {
            leftOut.Add($"\"{name}\", because {(hasDetails ? "the monthly contribution isn't there" : "the pay or its details aren't there")}");
            return null;
        }

        var (back, day) = (from.AddMonths(MonthsOff), HistoryStage.ToDate(from));
        var changes = new List<ScenarioChange> { new() { ChangePay = new() { PayId = pay!.Id, From = day, To = HistoryStage.ToDate(back.AddDays(-1)), PercentBp = 0 } } };
        foreach (var item in contributions)
        {
            changes.Add(new() { ChangeFlow = new() { FlowId = item.Id, From = day, PercentBp = 0 } });
            changes.Add(new() { ChangeFlow = new() { FlowId = item.Id, From = HistoryStage.ToDate(back), AmountCents = -item.AmountCents } });
        }

        var share = -contributions.Sum(i => i.AmountCents);
        changes.Add(new()
        {
            AddFlow = new()
            {
                Name = "From the offset meanwhile", Kind = RecurringKind.Transfer, AccountId = accounts[Offset].Id, ToAccountId = accounts[Joint].Id, AmountCents = share, Frequency = Frequency.Monthly,
                First = HistoryStage.ToDate(from.AddDays(14)), Last = HistoryStage.ToDate(back.AddDays(-1)), Indexation = Indexation.None,
            },
        });
        return new(name, $"No pay and no contributions from {from:MMMM yyyy} to {back.AddDays(-1):MMMM yyyy}. {Report.Money(share)} a month comes out of the home offset instead.", changes);
    }

    private static Draft BuyCar(IReadOnlyDictionary<AccountKey, Account> accounts, string second, DateOnly on) => new($"A newer car for {second}",
        $"$42,000.00 with $7,000.00 from {accounts[Rainy].Name}, and the rest over five years at 8.50%. The car there is now is kept, because selling one can't be forecast yet.",
        [new()
        {
            BuyCar = new()
            {
                On = HistoryStage.ToDate(on), Name = $"{second}'s newer car", PriceCents = 42_000_00, DepositCents = 7_000_00, DepositFromAccountId = accounts[Rainy].Id, RateBp = 850, Months = 60,
                Frequency = Frequency.Monthly, PaidFromAccountId = accounts[Second].Id, DepreciationBp = 1_500,
                Owners = { new AccountOwner { PersonId = accounts[Second].Owners[0].PersonId, BasisPoints = Whole } },
            },
        }]);

    /// <summary>Runs what was added beside the baseline, says what each comes to, and returns the changes that couldn't be made.</summary>
    private async Task<IReadOnlyList<string>> CompareAsync(IReadOnlyList<Scenario> added, CancellationToken ct)
    {
        const int years = 5;
        var problems = new List<string>();
        foreach (var some in added.Chunk(AtOnce))
        {
            var compared = await api.PostAsync<CompareScenariosResponse>("/prospera/v1/scenarios:compare",
                new CompareScenariosRequest { Years = years, Combinations = { some.Select(s => new Combination { ScenarioIds = { s.Id } }) } }, ct);
            foreach (var (scenario, result) in some.Zip(compared.Combinations))
            {
                var (summary, interest) = (result.Summary, result.Summary.InterestChargedCents - compared.Baseline.Summary.InterestChargedCents);
                output.WriteLine($"  {scenario.Name}: in {years} years {Difference(summary.NetWorthDifferenceCents, "net worth")} and {Difference(interest, "interest")}; least cash {Report.Money(summary.LowestCashCents)}{Overdrawn(result, compared.Baseline)}");
                problems.AddRange(result.Forecast.Warnings.Where(w => w.Kind == ForecastWarningKind.ChangeLeftOut).Select(w => $"{scenario.Name}: {w.Label}"));
            }
        }

        return problems;
    }

    private static string Difference(long cents, string what) => cents == 0 ? $"the same {what}" : $"{Report.Money(Math.Abs(cents))} {(cents > 0 ? "more" : "less")} {what}";

    /// <summary>The accounts that are overdrawn sooner than they would be anyway.</summary>
    private static string Overdrawn(ScenarioResult result, ScenarioResult baseline)
    {
        static Dictionary<string, DateOnly> First(ScenarioResult of) => of.Forecast.Warnings.Where(w => w.Kind == ForecastWarningKind.Shortfall).GroupBy(w => w.Label).ToDictionary(g => g.Key, g => g.Min(w => HistoryStage.FromDate(w.Date)));
        var before = First(baseline);
        return string.Concat(First(result).Where(f => !before.TryGetValue(f.Key, out var was) || f.Value < was).Select(f => $"; {f.Key} is overdrawn from {f.Value:yyyy-MM-dd}"));
    }
}
