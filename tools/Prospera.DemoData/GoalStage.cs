using System.Net;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>Stage 5: a few goals on the household's own accounts and set aside envelopes. One that has the name of an existing goal is left alone.</summary>
internal sealed class GoalStage(Ready ready, TextWriter output)
{
    private readonly ProsperaApi api = ready.Api;
    private readonly List<string> done = [];

    public string Current { get; private set; } = "starting";

    /// <summary>The goals that were added.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server has goals yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        try
        {
            await api.GetAsync<ListGoalsResponse>("/prospera/v1/goals", ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    /// <returns>Nothing: a goal is as it was sent.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var names = (await api.GetAsync<ListGoalsResponse>("/prospera/v1/goals", ct)).Goals.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, HouseholdAccounts.ForForecast, ct);
        var month = new DateOnly(ready.Today.Year, ready.Today.Month, 1);
        // The first two share an account, so the trip waits for the emergency fund.
        (string Name, AccountKey Account, long Cents, DateOnly? By)[] goals =
        [
            ("Emergency fund", Rainy, 18_000_00, month.AddMonths(19).AddDays(-1)),
            ("Trip to Japan", Rainy, 9_000_00, month.AddMonths(28).AddDays(-1)),
            ("Clear the car loan", CarLoan, 0, null),
        ];
        // Each is on the envelope that has its name, in one person's budget and in the joint one.
        (string Name, string Envelope, AccountKey Budget, long Cents, DateOnly? By)[] saving =
        [
            ("New kitchen", "New kitchen", First, 45_000_00, month.AddMonths(19).AddDays(-1)),
            ("Two weeks away", "Holidays", Joint, 6_000_00, month.AddMonths(10).AddDays(-1)),
        ];
        foreach (var goal in goals) await AddOneAsync(new() { Name = goal.Name, AccountId = accounts[goal.Account].Id, TargetCents = goal.Cents }, goal.By);
        foreach (var goal in saving.Where(g => !names.Contains(g.Name)))
        {
            Current = $"looking for the envelope \"{goal.Envelope}\"";
            if (await EnvelopeAsync(goal.Envelope, accounts[goal.Budget], ct) is { } id) await AddOneAsync(new() { Name = goal.Name, EnvelopeId = id, TargetCents = goal.Cents }, goal.By);
            else output.WriteLine($"  {goal.Name} left out: there is no set aside envelope called \"{goal.Envelope}\"");
        }

        output.WriteLine($"  {done.Count} goals added");
        return [];

        async Task AddOneAsync(CreateGoalRequest goal, DateOnly? by)
        {
            if (names.Contains(goal.Name)) return;
            Current = $"adding \"{goal.Name}\"";
            if (by is { } day) goal.TargetDate = HistoryStage.ToDate(day);
            await api.PostAsync<Goal>("/prospera/v1/goals", goal, ct);
            done.Add(goal.Name);
        }
    }

    /// <summary>The id of a set aside envelope that goes on, in the budget that spends from an account. Null when it was renamed or stopped.</summary>
    private async Task<string?> EnvelopeAsync(string name, Account account, CancellationToken ct)
    {
        var budget = (await api.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets", ct)).Budgets.FirstOrDefault(b => b.AccountIds.Contains(account.Id));
        if (budget is null) return null;
        return (await api.GetAsync<ListEnvelopesResponse>($"/prospera/v1/budgets/{budget.Id}/envelopes", ct)).Envelopes
            .FirstOrDefault(e => e.Kind == EnvelopeKind.SetAside && e.ArchivedFrom is null && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))?.Id;
    }
}
