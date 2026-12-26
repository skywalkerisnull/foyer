using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The form posts of /accounts/{id}/reconcile. Each goes back to the page of transactions it was on.</summary>
internal static class ReconcileForms
{
    private const string Page = "/accounts/{id:guid}/reconcile";

    public static void MapReconcileForms(this WebApplication app)
    {
        app.MapForm(Page + "/start", Page, async (Guid id, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var (date, cents) = await StatementAsync(id, form, api, ct);
            await api.StartReconciliationAsync(new() { AccountId = id.ToString(), StatementDate = date, ClosingCents = cents }, ct);
        });

        app.MapForm(Page + "/change", Page, async (Guid id, [FromForm(Name = "reconciliation")] string reconciliation, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var (date, cents) = await StatementAsync(id, form, api, ct);
            await api.UpdateReconciliationAsync(new() { Id = reconciliation, Version = version, StatementDate = date, ClosingCents = cents }, ct);
        });

        app.MapForm(Page + "/tick/{transaction:guid}", Page, async (HttpContext context, Guid transaction, [FromForm(Name = "reconciliation")] string reconciliation,
            [FromForm] bool ticked, ProsperaApiClient api, CancellationToken ct) =>
        {
            var request = new TickTransactionsRequest { Id = reconciliation, Ticked = ticked };
            request.TransactionIds.Add(transaction.ToString());
            await api.TickTransactionsAsync(request, ct);
            // Without scripts the page loads afresh, so it opens where the tick was.
            return Results.Redirect($"{FormPage.Of(context)}#line-{transaction}");
        });

        app.MapForm(Page + "/all/{ticked:bool}", Page, (bool ticked, [FromForm(Name = "reconciliation")] string reconciliation, ProsperaApiClient api, CancellationToken ct) =>
            api.TickTransactionsAsync(new() { Id = reconciliation, Ticked = ticked, All = true }, ct));

        app.MapForm(Page + "/add", Page, async (Guid id, [FromForm(Name = "reconciliation")] string reconciliation, [FromForm] string? date, [FromForm] string? direction,
            [FromForm(Name = "amount_cents")] string? amount, [FromForm] string? description, [FromForm(Name = "category_id")] string? categoryId,
            ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new CreateTransactionRequest
            {
                AccountId = id.ToString(),
                Date = typed.Day("date", date),
                AmountCents = typed.FlowCents("amount_cents", amount, "direction", direction),
                Description = description ?? "",
                CategoryId = categoryId ?? "",
            };
            typed.ThrowIfWrong();
            var added = await api.CreateTransactionAsync(request, ct);
            // Ticked at once, because it is being added from the statement. One dated later isn't on it.
            var open = (await api.GetReconciliationAsync(id.ToString(), ct: ct)).Open;
            if (open?.Id != reconciliation || added.Date.ToDay() > open.StatementDate.ToDay()) return;
            var tick = new TickTransactionsRequest { Id = reconciliation, Ticked = true };
            tick.TransactionIds.Add(added.Id);
            await api.TickTransactionsAsync(tick, ct);
        });

        app.MapForm(Page + "/finish", Page, async (Guid id, [FromForm(Name = "reconciliation")] string reconciliation, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.FinishReconciliationAsync(new() { Id = reconciliation, Version = version }, ct);
            return Results.Redirect($"/accounts/{id}/reconcile?finished=true");
        });

        app.MapForm(Page + "/discard", Page, async (Guid id, [FromForm(Name = "reconciliation")] string reconciliation, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DiscardReconciliationAsync(new() { Id = reconciliation, Version = version }, ct);
            return Results.Redirect($"/accounts/{id}/reconcile");
        });

        app.MapForm(Page + "/undo", Page, async (Guid id, [FromForm(Name = "reconciliation")] string reconciliation, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UndoReconciliationAsync(new() { Id = reconciliation, Version = version }, ct);
            return Results.Redirect($"/accounts/{id}/reconcile");
        });
    }

    /// <summary>The statement's date and closing balance, which for a debt is typed as what is owed.</summary>
    private static async Task<(Google.Type.Date Date, long Cents)> StatementAsync(Guid id, IFormCollection form, ProsperaApiClient api, CancellationToken ct)
    {
        var account = await api.GetAccountAsync(id.ToString(), ct);
        var typed = new AccountFormReader(form);
        var date = typed.Day("statement_date");
        var cents = typed.Balance("closing_cents", account.IsDebt, required: true);
        typed.ThrowIfInvalid();
        return (date!, cents!.Value);
    }
}
