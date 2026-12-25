using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Every budget's envelopes, for the goals on them and those still to add.</summary>
public sealed class GoalEnvelopes
{
    private readonly Dictionary<string, (Envelope Envelope, Budget Budget)> all;

    private GoalEnvelopes(IReadOnlyList<(Envelope Envelope, Budget Budget)> all, DateOnly today)
    {
        this.all = all.ToDictionary(e => e.Envelope.Id);
        Open = [.. all.Select(e => e.Envelope).Where(e => e.Kind == EnvelopeKind.SetAside && !(e.ArchivedFrom?.ToDay() <= today))];
    }

    /// <summary>Those that can have a goal: set aside and not stopped. The joint budget's come first.</summary>
    public IReadOnlyList<Envelope> Open { get; }

    public static async Task<GoalEnvelopes> LoadAsync(ProsperaApiClient api, DateOnly today, CancellationToken ct = default) =>
        new([.. (await Task.WhenAll((await api.ListBudgetsAsync(ct)).Select(async b => (await api.ListEnvelopesAsync(b.Id, includeArchived: true, ct)).Select(e => (e, b))))).SelectMany(e => e)], today);

    public Envelope? Find(string id) => all.TryGetValue(id, out var found) ? found.Envelope : null;

    /// <summary>"the joint budget" or "Alex's budget".</summary>
    public string BudgetOf(string envelopeId) => BudgetText.Budget(all.TryGetValue(envelopeId, out var found) ? found.Budget.Name : null);
}
