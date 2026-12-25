using System.Net;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>Stage 5: a few goals on the household's own accounts. One that has the name of an existing goal is left alone.</summary>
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
            await api.GetAsync<ListGoalsResponse>("/v1/goals", ct);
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
        var names = (await api.GetAsync<ListGoalsResponse>("/v1/goals", ct)).Goals.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, HouseholdAccounts.ForForecast, ct);
        var month = new DateOnly(ready.Today.Year, ready.Today.Month, 1);
        // The first two share an account, so the trip waits for the emergency fund.
        (string Name, AccountKey Account, long Cents, DateOnly? By)[] goals =
        [
            ("Emergency fund", Rainy, 18_000_00, month.AddMonths(19).AddDays(-1)),
            ("Trip to Japan", Rainy, 9_000_00, month.AddMonths(28).AddDays(-1)),
            ("Clear the car loan", CarLoan, 0, null),
        ];
        foreach (var goal in goals.Where(g => !names.Contains(g.Name)))
        {
            Current = $"adding \"{goal.Name}\"";
            await api.PostAsync<Goal>("/v1/goals", new CreateGoalRequest { Name = goal.Name, AccountId = accounts[goal.Account].Id, TargetCents = goal.Cents, TargetDate = goal.By is { } by ? HistoryStage.ToDate(by) : null }, ct);
            done.Add(goal.Name);
        }

        output.WriteLine($"  {done.Count} goals added");
        return [];
    }
}
