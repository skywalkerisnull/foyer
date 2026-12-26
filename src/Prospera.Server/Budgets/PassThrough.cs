namespace Prospera.Server.Budgets;

/// <summary>What went through an account that no budget spends from, over some weeks.</summary>
/// <param name="InCents">Everything that came in.</param>
/// <param name="FromBudgetsCents">The part that came from accounts the budgets spend from.</param>
/// <param name="PassedOnCents">What went out again, but not back to such an account.</param>
public readonly record struct PassThrough(long InCents, long FromBudgetsCents, long PassedOnCents)
{
    /// <summary>How far back to look.</summary>
    public const int Weeks = 13;

    /// <summary>
    /// Whether money only passes through it: at least 80% of it came from the budgets, and at least half went on. Savings that
    /// are kept, or go back where they came from, are not that.
    /// </summary>
    public bool IsHolding => InCents > 0 && 5m * FromBudgetsCents >= 4m * InCents && 2m * PassedOnCents >= InCents;
}
