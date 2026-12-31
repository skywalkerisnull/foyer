using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.Server.Web;

/// <summary>The forms of /transactions. Each goes back to the page with its filters.</summary>
internal static class TransactionForms
{
    private const string Page = "/prospera/transactions";

    public static void MapTransactionForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/transactions/add", Page, async (HttpContext context, [FromForm(Name = "account_id")] string? accountId, [FromForm] string? date,
            [FromForm] string? direction, [FromForm(Name = "amount_cents")] string? amount, [FromForm] string? description,
            [FromForm(Name = "category_id")] string? categoryId, [FromForm] string? note, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new CreateTransactionRequest
            {
                AccountId = accountId ?? "",
                Date = typed.Day("date", date),
                AmountCents = typed.FlowCents("amount_cents", amount, "direction", direction),
                Description = description ?? "",
                CategoryId = categoryId ?? "",
                Note = note ?? "",
            };
            if (request.AccountId.Length == 0) typed.Wrong("account_id", "Choose an account.");
            if (string.IsNullOrWhiteSpace(description)) typed.Wrong("description", "Enter a description.");
            typed.ThrowIfWrong();
            await api.CreateTransactionAsync(request, ct);
            return Back(context, ("saved", "1"));
        });

        // One row's category. The version is the one shown, so it isn't chosen over someone else's choice.
        app.MapForm("/prospera/transactions/{id}/categorise", Page, async Task<IResult> (HttpContext context, string id, [FromForm] uint version,
            [FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "money_back")] string? back, ProsperaApiClient api, CancellationToken ct) =>
        {
            var request = new UpdateTransactionRequest { Id = id, Version = version, CategoryId = Chosen(categoryId) };
            // The menu's second step says which it is. The first says nothing of it.
            if (MoneyBackText.Of(back) is not MoneyBack.Unspecified and var kind) request.MoneyBack = kind;
            var saved = await api.UpdateTransactionAsync(request, ct);
            var filter = TransactionFilter.Of(context.Request.Query);
            if (!context.Request.IsHtmx()) return Back(context, ("offer", id));

            var names = await HouseholdNames.LoadAsync(api, ct);
            var (offer, left) = (RuleSuggestion.ForAsync(api, saved, names, ct), api.ListTransactionsAsync(filter.ToRequest(), ct));
            await Task.WhenAll(offer, left);
            return new RazorComponentResult<TransactionSaved>(new { Row = saved, Names = names, Filter = filter, Uncategorised = (await left).UncategorisedCount, Offer = await offer });
        });

        // The menu's second step as a panel of its own: what a refund or a rebate is of.
        foreach (var kind in MoneyBackText.Kinds)
        {
            app.MapForm($"/prospera/transactions/{{id}}/{MoneyBackText.Slug(kind)}", Page, async (HttpContext context, string id, [FromForm] uint version,
                [FromForm(Name = "category_id")] string? categoryId, ProsperaApiClient api, CancellationToken ct) =>
            {
                await api.UpdateTransactionAsync(new() { Id = id, Version = version, CategoryId = Chosen(categoryId), MoneyBack = kind }, ct);
                return Back(context, ("offer", id));
            });
        }

        // The categories a row's button opens, for htmx. Anything else goes to the transaction's own page, which has them too.
        app.MapGet(ProsperaAddress.Within("/prospera/transactions/{id:guid}/choices"), async Task<IResult> (HttpContext context, Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            if (!context.Request.IsHtmx()) return Results.Redirect(LocalUrl.Safe($"{Page}/{id}{context.Request.QueryString}"));
            var (row, names) = (api.GetTransactionAsync(id.ToString(), ct), HouseholdNames.LoadAsync(api, ct));
            await Task.WhenAll(row, names);
            return new RazorComponentResult<TransactionChoices>(new { Row = await row, Names = await names });
        }).WithMetadata(new FormPageMetadata(Page)).RequireAuthorization(ProsperaPolicies.Change);

        app.MapForm("/prospera/transactions/categorise", Page, async (HttpContext context, [FromForm] string[]? ids,
            [FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "for_budget_id")] string? budgetId, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            if (ids is not { Length: > 0 }) typed.Wrong("ids", "Tick at least one transaction.");
            // Each is the id with the version the page had, so that a split made since then isn't replaced unseen.
            var picked = (ids ?? []).Select(id => id.Split(':')).ToList();
            ids = [.. picked.Select(p => p[0])];
            var versions = picked.Where(p => p.Length == 2).Select(p => uint.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : 0).ToList();
            // One of the buttons that say whom they were for, which leaves the category alone.
            if (!string.IsNullOrEmpty(budgetId))
            {
                typed.ThrowIfWrong();
                var request = new SetForRequest { Ids = { ids }, ForBudgetId = budgetId };
                if (versions.Count == ids.Length) request.Versions.AddRange(versions);
                var said = await api.SetForAsync(request, ct);
                return Back(context, ("shared", Number(said.Count)), ("left", Number(said.LeftCount)));
            }

            if (string.IsNullOrEmpty(categoryId)) typed.Wrong("category_id", "Choose a category.");
            typed.ThrowIfWrong();
            var count = await api.CategoriseTransactionsAsync(new() { Ids = { ids }, CategoryId = categoryId == TransactionFilter.NoCategory ? "" : categoryId }, ct);
            return Back(context, ("saved", Number(count)));
        });

        // An imported transaction's form has no date, amount or description, and a transfer's has no category: what isn't sent stays.
        app.MapForm("/prospera/transactions/{id}", Page, async (HttpContext context, string id, [FromForm] uint version, [FromForm] string? date,
            [FromForm] string? direction, [FromForm(Name = "amount_cents")] string? amount, [FromForm] string? description,
            [FromForm(Name = "category_id")] string? categoryId, [FromForm] string? note, ProsperaApiClient api, CancellationToken ct) =>
        {
            var form = context.Request.Form;
            var typed = new TypedFields();
            var request = new UpdateTransactionRequest { Id = id, Version = version };
            if (form.ContainsKey("date")) request.Date = typed.Day("date", date);
            if (form.ContainsKey("amount_cents")) request.AmountCents = typed.FlowCents("amount_cents", amount, "direction", direction);
            if (form.ContainsKey("description")) request.Description = description ?? "";
            if (form.ContainsKey("category_id")) request.CategoryId = categoryId ?? "";
            if (form.ContainsKey("note")) request.Note = note ?? "";
            // Changed to money out, it is none, whatever the form still says.
            if (form.ContainsKey("money_back") && !(request.HasAmountCents && request.AmountCents < 0)) request.MoneyBack = MoneyBackText.Of(form["money_back"]);
            typed.ThrowIfWrong();
            var before = await api.GetTransactionAsync(id, ct);
            var saved = await api.UpdateTransactionAsync(request, ct);
            if (form.ContainsKey("for_budget_id") && form["for_budget_id"].ToString() is var budgetId && budgetId != before.ForBudgetId)
            {
                await api.SetForAsync(new() { Ids = { id }, Versions = { saved.Version }, ForBudgetId = budgetId }, ct);
            }

            // A new category may suit others like it.
            return saved.CategoryId.Length > 0 && saved.CategoryId != before.CategoryId ? Back(context, ("saved", "1"), ("offer", id)) : Back(context, ("saved", "1"));
        });

        app.MapForm("/prospera/transactions/{id}/delete", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DeleteTransactionAsync(id, ct);
            return Back(context);
        });

        app.MapForm("/prospera/transactions/{id}/rule", Page, async (HttpContext context, string id, [FromForm] string? text,
            [FromForm(Name = "account_id")] string? accountId, [FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "money_back")] string? back, [FromForm] bool? run,
            ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.CreateRuleAsync(new() { Text = text ?? "", AccountId = accountId ?? "", CategoryId = categoryId ?? "", MoneyBack = MoneyBackText.Of(back) }, ct);
            var ran = run == true ? await api.ApplyRulesAsync(ct) : -1;
            context.Say(RuleAdded(ran));
            return Back(context, ("ran", Number(ran)));
        });

        // To or from an account whose side isn't here: one with a recorded value, or a file not imported yet.
        app.MapForm("/prospera/transactions/{id}/transfer", Page, async (HttpContext context, string id, [FromForm(Name = "account_id")] string? accountId, [FromForm] bool? alike, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            if (string.IsNullOrEmpty(accountId)) typed.Wrong("account_id", "Choose an account.");
            typed.ThrowIfWrong();
            // A person stands for their account that isn't here yet.
            var isPerson = accountId!.StartsWith(PersonPrefix, StringComparison.Ordinal);
            var asked = new MarkTransferToAccountRequest { TransactionId = id, Alike = alike == true };
            if (isPerson) asked.PersonId = accountId[PersonPrefix.Length..];
            else asked.AccountId = accountId;
            var marked = await api.MarkTransferToAccountAsync(asked, ct);
            if (marked.Followed is { } others)
            {
                context.Say($"Marked as a transfer, with {Others(others.Count)}");
                return BackWith(context, others);
            }

            if (isPerson)
            {
                context.Say("Marked as a transfer");
                return Back(context, ("saved", "1"));
            }

            // Its value is a figure someone records, so this is the time to ask for the new one.
            var account = await api.GetAccountAsync(accountId!, ct);
            if (account.Source != BalanceSource.Transactions) return Results.Redirect(LocalUrl.Safe($"{Page}/value/{account.Id}{context.Request.QueryString}"));
            context.Say("Marked as a transfer");
            return Back(context, ("saved", "1"));
        });

        app.MapForm("/prospera/transactions/{id}/split", Page, async (HttpContext context, string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await SplitForm.SaveAsync(api, id, version, context.Request.Form, ct);
            return Back(context, ("saved", "1"));
        });

        app.MapForm("/prospera/transactions/{id}/unsplit", Page, async (HttpContext context, string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UnsplitTransactionAsync(new() { Id = id, Version = version }, ct);
            return Back(context, ("saved", "1"));
        });

        // The two halves of a transfer, found from either.
        app.MapForm("/prospera/transactions/{id}/link/{otherId}", Page, async (HttpContext context, string id, string otherId, [FromForm] bool? alike, ProsperaApiClient api, CancellationToken ct) =>
        {
            var isOut = (await api.GetTransactionAsync(id, ct)).AmountCents < 0;
            var (outId, inId) = isOut ? (id, otherId) : (otherId, id);
            // The panel says how many others there are, so none that it didn't say follow.
            var linked = await api.LinkTransferAsync(new() { OutId = outId, InId = inId, AlikeId = alike == true ? id : "", OnlyThese = true }, ct);
            if (linked.Followed is { } others)
            {
                context.Say($"Linked as a transfer, with {Others(others.Count)}");
                return BackWith(context, others);
            }

            return Back(context, ("linked", "true"));
        });

        // The two of what went straight through one account, found from either.
        app.MapForm("/prospera/transactions/{id}/through/{otherId}", Page, async (HttpContext context, string id, string otherId, ProsperaApiClient api, CancellationToken ct) =>
        {
            var isOut = (await api.GetTransactionAsync(id, ct)).AmountCents < 0;
            await api.SetStraightThroughAsync([isOut ? new() { OutId = id, InId = otherId } : new() { OutId = otherId, InId = id }], ct);
            return Back(context, ("saved", "1"));
        });

        app.MapForm("/prospera/transactions/undo-lot", Page, async (HttpContext context, [FromForm] string? token, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, ("undone", Number(await api.UndoLinkedLotAsync(token ?? "", ct)))));

        app.MapForm("/prospera/transactions/{id}/unlink", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UnlinkTransferAsync(id, ct);
            return Back(context, ("saved", "1"));
        });

        // Each goes back to the panel its buttons are in, which then has the answer and a way to take it back.
        app.MapForm("/prospera/transactions/{id:guid}/answer/{answer}", "/prospera/transactions/{id:guid}", AnswerAsync);
        app.MapForm("/prospera/forecast/details/{id:guid}/{answer}", "/prospera/forecast/details", AnswerAsync);

        app.MapForm("/prospera/transactions/value/{accountId}", Page, async (HttpContext context, string accountId, [FromForm(Name = "amount_cents")] string? amount,
            [FromForm] string? date, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var (cents, day) = (typed.PositiveCents("amount_cents", amount, orZero: true), typed.Day("date", date));
            typed.ThrowIfWrong();
            // What is owed is typed as it is said, and kept as a negative value.
            var account = await api.GetAccountAsync(accountId, ct);
            await api.RecordValueAsync(new() { AccountId = accountId, Date = day, AmountCents = account.IsDebt ? -cents : cents }, ct);
            return Back(context, ("recorded", "true"));
        });
    }

    /// <summary>What a new rule did: how many transactions the rules then changed, or -1 when they weren't run.</summary>
    public static string RuleAdded(int ran) => "Rule added. " + ran switch
    {
        < 0 => "It works on later imports.",
        0 => "No other transaction matched your rules.",
        1 => "Your rules gave 1 transaction a category.",
        _ => $"Your rules gave {ran} transactions a category.",
    };

    /// <summary>How many now say whom they were for, and how many couldn't.</summary>
    public static string SaidFor(int count, int left) => (count == 1 ? "1 transaction now says whom it was for." : $"{count} transactions now say whom they were for.")
        + (left > 0 ? $" {left} can't be for anyone else: income, or money moved between your own accounts." : "");

    /// <summary>The page with its filters, told once what happened. A panel says it itself, and goes back to the page exactly as it was.</summary>
    private static IResult Back(HttpContext context, params (string Name, string Value)[] told) => Results.Redirect(LocalUrl.Safe(
        context.Request.IsFromPanel() ? Page + context.Request.QueryString : TransactionFilter.Of(context.Request.Query).Url(told)));

    /// <summary>Before a person's id, where an account's could be: their account that isn't in Prospera yet.</summary>
    public const string PersonPrefix = "person:";

    /// <summary>"12 others that say the same".</summary>
    public static string Others(int count) => FormattableString.Invariant($"{count:N0} {(count == 1 ? "other that says" : "others that say")} the same");

    /// <summary>The page, with what was linked besides, so that it can be undone together. A panel goes there too.</summary>
    private static IResult BackWith(HttpContext context, LinkedLot others) => Results.Redirect(LocalUrl.Safe(
        TransactionFilter.Of(context.Request.Query).Url(("alike", Number(others.Count)), ("lot", others.Token))));

    private static Task AnswerAsync(Guid id, string answer, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        api.SetPaymentAnswerAsync(new() { TransactionId = id.ToString(), Kind = AnswerButtons.KindOf(answer), Version = version }, ct);

    private static string Chosen(string? categoryId) =>
        string.IsNullOrEmpty(categoryId) ? throw new ApiValidationException("Choose a category.", new Dictionary<string, string> { ["category_id"] = "Choose a category." }) : categoryId;

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
