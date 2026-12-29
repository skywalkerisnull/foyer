using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>An envelope to offer, from what a budget has been spending.</summary>
/// <param name="Id">The id of the spending category it would cover, or of the account outside the budgets.</param>
/// <param name="IsAccount">Whether it is for transfers to an account, such as a loan's repayments.</param>
/// <param name="Name">What the category or account is called.</param>
/// <param name="Kind">What it looks to be for.</param>
/// <param name="WeeklyCents">The weekly amount to start with.</param>
/// <param name="SpentCents">What was spent on it in the weeks looked at.</param>
/// <param name="Count">In how many transactions.</param>
public sealed record OfferedEnvelope(string Id, bool IsAccount, string Name, EnvelopeKind Kind, long WeeklyCents, long SpentCents, int Count);

/// <summary>
/// Reads the form of <c>EnvelopeOffers</c>, which adds many envelopes at once: a tick for each one wanted, by its id, and a name,
/// a weekly amount and a kind under names that end in that id. Those given the same name become one envelope.
/// </summary>
internal static class EnvelopeSetup
{
    public const string Take = "take";
    /// <summary>Beside a tick whose id is an account's, not a category's.</summary>
    public const string Accounts = "accounts";

    public static string Name(string id) => $"name_{id}";
    public static string Weekly(string id) => $"weekly_cents_{id}";
    public static string Kind(string id) => $"kind_{id}";

    /// <summary>The envelopes to add, each with the id of the row that speaks for it. Everything unreadable is said at once.</summary>
    public static IReadOnlyList<(string Row, CreateEnvelopeRequest Request)> Read(IFormCollection form)
    {
        var typed = new TypedFields();
        var accounts = form[Accounts].OfType<string>().ToHashSet();
        var wanted = new List<(string Row, CreateEnvelopeRequest Request)>();
        foreach (var id in form[Take].OfType<string>().Distinct())
        {
            var name = form[Name(id)].ToString().Trim();
            if (name.Length is 0 or > 60) typed.Wrong(Name(id), name.Length == 0 ? "Enter a name." : "Use 60 characters or fewer.");
            var weekly = typed.PositiveCents(Weekly(id), form[Weekly(id)], orZero: true);
            var kind = form[Kind(id)] == nameof(EnvelopeKind.SetAside) ? EnvelopeKind.SetAside : EnvelopeKind.Spending;
            var request = wanted.Find(w => string.Equals(w.Request.Name, name, StringComparison.OrdinalIgnoreCase)).Request;
            if (request is null) wanted.Add((id, request = new() { BudgetId = form["budget_id"].ToString(), Name = name, Kind = kind, WeekNumber = BudgetForms.WeekNumber(form) }));
            else if (request.Kind != kind) typed.Wrong(Kind(id), $"{request.Name} is one envelope, so choose the same for each part of it.");
            request.WeeklyCents += weekly;
            (accounts.Contains(id) ? request.AccountIds : request.CategoryIds).Add(id);
        }

        if (wanted.Count == 0) typed.Wrong(Take, "Tick at least one envelope to add.");
        typed.ThrowIfWrong();
        return wanted;
    }
}
