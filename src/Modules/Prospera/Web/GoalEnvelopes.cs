using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Every budget's envelopes, for the goals on them and those still to add.</summary>
public sealed class GoalEnvelopes
{
    private readonly Dictionary<string, (Envelope Envelope, Budget Budget)> all;

    private readonly IReadOnlyList<Budget> budgets;
    private readonly Lazy<IReadOnlyDictionary<string, string>> toldApart;

    private GoalEnvelopes(IReadOnlyList<Budget> budgets, IReadOnlyList<(Envelope Envelope, Budget Budget)> all, DateOnly today)
    {
        this.budgets = budgets;
        this.all = all.ToDictionary(e => e.Envelope.Id);
        toldApart = new(() => all.GroupBy(e => e.Budget.Id).SelectMany(b => ToldApart.Names(b.Select(e => (e.Envelope.Id, e.Envelope.Name, "")))).ToDictionary());
        Open = [.. all.Select(e => e.Envelope).Where(e => e.Kind == EnvelopeKind.SetAside && !(e.ArchivedFrom?.ToDay() <= today))];
    }

    /// <summary>Those that can have a goal: set aside and not stopped. The joint budget's come first.</summary>
    public IReadOnlyList<Envelope> Open { get; }

    public static async Task<GoalEnvelopes> LoadAsync(ProsperaApiClient api, DateOnly today, CancellationToken ct = default)
    {
        var budgets = await api.ListBudgetsAsync(ct);
        return new(budgets, [.. (await Task.WhenAll(budgets.Select(async b => (await api.ListEnvelopesAsync(b.Id, includeArchived: true, ct)).Select(e => (e, b))))).SelectMany(e => e)], today);
    }

    public Budget? Budget(string id) => budgets.FirstOrDefault(b => b.Id == id);

    public Envelope? Find(string id) => all.TryGetValue(id, out var found) ? found.Envelope : null;

    /// <summary>An envelope's name, with a number when another in its budget has the same; null when there is no such envelope.</summary>
    internal string? NameApart(string id) => toldApart.Value.GetValueOrDefault(id);

    internal Budget? BudgetIn(string envelopeId) => all.TryGetValue(envelopeId, out var found) ? found.Budget : null;

    /// <summary>"the joint budget" or "Alex's budget".</summary>
    public string BudgetOf(string envelopeId) => BudgetText.Budget(all.TryGetValue(envelopeId, out var found) ? found.Budget.Name : null);
}
