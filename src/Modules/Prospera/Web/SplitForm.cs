using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Reads the form that splits a transaction between categories.</summary>
internal static class SplitForm
{
    private const int PartsMax = 24;

    /// <summary>A part's input, as the API names the field.</summary>
    public static string Name(int part, string field) => $"parts[{part}].{field}";

    /// <summary>What is left of the amount: <c>$0.50 left over</c>.</summary>
    public static string Left(long cents) =>
        cents == 0 ? "All allocated" : $"{MoneyText.Format(Math.Abs(cents))} {(cents > 0 ? "left over" : "too much")}";

    /// <summary>The parts that were filled in, with the transaction's sign, saved. An error goes beside the input it is about.</summary>
    public static async Task SaveAsync(ProsperaApiClient api, string id, uint version, IFormCollection form, CancellationToken ct)
    {
        var total = (await api.GetTransactionAsync(id, ct)).AmountCents;
        var typed = new TypedFields();
        var request = new SplitTransactionRequest { Id = id, Version = version };
        var rows = new List<int>();
        for (var i = 0; i < PartsMax; i++)
        {
            string Typed(string field) => form[Name(i, field)].ToString().Trim();
            if (Typed("amount_cents").Length + Typed("category_id").Length + Typed("note").Length == 0) continue;
            rows.Add(i);
            var cents = typed.PositiveCents(Name(i, "amount_cents"), Typed("amount_cents"));
            if (Typed("category_id").Length == 0) typed.Wrong(Name(i, "category_id"), "Choose a category.");
            request.Parts.Add(new SplitPart { AmountCents = total < 0 ? -cents : cents, CategoryId = Typed("category_id"), Note = Typed("note"), ForBudgetId = Typed("for_budget_id") });
        }

        typed.ThrowIfWrong();
        var left = Math.Abs(total) - request.Parts.Sum(p => Math.Abs(p.AmountCents));
        if (request.Parts.Count >= 2 && left != 0) typed.Wrong("parts", $"The parts have to total {MoneyText.Format(Math.Abs(total))}: {Left(left)}.");
        typed.ThrowIfWrong();
        try
        {
            await api.SplitTransactionAsync(request, ct);
        }
        catch (ApiValidationException ex)
        {
            // The API counts the parts it was sent, which leave out the blank rows.
            var fields = ex.Fields.ToDictionary(
                e => Enumerable.Range(0, rows.Count).Where(n => e.Key.StartsWith($"parts[{n}].", StringComparison.Ordinal))
                    .Select(n => Name(rows[n], e.Key[(e.Key.IndexOf('.', StringComparison.Ordinal) + 1)..])).FirstOrDefault() ?? e.Key,
                e => e.Value);
            throw new ApiValidationException(ex.Message, fields);
        }
    }
}
