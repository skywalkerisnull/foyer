using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of the bank feeds page and its panels. A key goes from the form to the API and is never shown again, not even after a refusal.</summary>
internal static class BankFeedForms
{
    public const string Page = "/prospera/bank-feeds";
    public const string AccountPage = "/prospera/bank-feeds/accounts/{id:guid}";

    public static string Account(string id) => $"{Page}/accounts/{id}";

    public static void MapBankFeedForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/bank-feeds/add", Page, async (HttpContext context, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var provider = form["provider"].ToString();
            await api.CreateBankFeedAsync(new() { Provider = provider, Name = form["name"].ToString(), Values = { await ValuesAsync(api, provider, form, ct) } }, ct);
            context.Say("Connected. Its banks are listed in a minute or two");
            return Results.LocalRedirect(Page);
        });

        app.MapForm("/prospera/bank-feeds/{id:guid}/key", Page, async (Guid id, HttpContext context, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var feed = (await api.ListBankFeedsAsync(ct)).FirstOrDefault(f => f.Id == id.ToString()) ?? throw new ApiNotFoundException();
            await api.SetBankFeedKeyAsync(new() { Id = feed.Id, Values = { await ValuesAsync(api, feed.Provider, form, ct) } }, ct);
            context.Say("Key changed");
            return Results.LocalRedirect(Page);
        });

        app.MapForm("/prospera/bank-feeds/{id:guid}/fetch", Page, (Guid id, ProsperaApiClient api, CancellationToken ct) => (Task)api.FetchBankFeedAsync(id.ToString(), ct));
        app.MapForm("/prospera/bank-feeds/{id:guid}/pause", Page, (Guid id, ProsperaApiClient api, CancellationToken ct) => (Task)api.PauseBankFeedAsync(id.ToString(), true, ct));
        app.MapForm("/prospera/bank-feeds/{id:guid}/resume", Page, (Guid id, ProsperaApiClient api, CancellationToken ct) => (Task)api.PauseBankFeedAsync(id.ToString(), false, ct));
        app.MapForm("/prospera/bank-feeds/{id:guid}/remove", Page, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DeleteBankFeedAsync(id.ToString(), ct);
            return Results.LocalRedirect(Page);
        });

        app.MapForm("/prospera/bank-feeds/accounts/{id:guid}/match", Page, async (Guid id, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new MatchBankFeedAccountRequest { Id = id.ToString(), Version = version, AccountId = form["account_id"].ToString() };
            if (request.AccountId.Length == 0) typed.Wrong("account_id", "Choose one.");
            if (form["fetch_from"].ToString() is { Length: > 0 } day) request.FetchFrom = typed.Day("fetch_from", day);
            typed.ThrowIfWrong();
            await api.MatchBankFeedAccountAsync(request, ct);
            return Results.LocalRedirect(Page);
        });

        // An address of its own, so that leaving one out never depends on what is chosen in the list.
        app.MapForm("/prospera/bank-feeds/accounts/{id:guid}/leave-out", Page, async (Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.MatchBankFeedAccountAsync(new() { Id = id.ToString(), Version = version }, ct);
            return Results.LocalRedirect(Page);
        });

        app.MapForm("/prospera/bank-feeds/accounts/{id:guid}/new", Page, async (Guid id, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new AccountFormReader(form);
            var request = typed.NewFrom("fetch_from");
            typed.ThrowIfInvalid();
            // Before the account is made, not after.
            if ((await api.GetBankFeedAccountAsync(id.ToString(), ct)).Account.Version != version) throw new ApiStaleException("The account at the bank changed.");
            var account = await api.CreateAccountAsync(request, ct);
            await api.MatchBankFeedAccountAsync(new() { Id = id.ToString(), Version = version, AccountId = account.Id, FetchFrom = request.OpeningDate }, ct);
            return Results.LocalRedirect(Page);
        });

        app.MapForm("/prospera/bank-feeds/accounts/{id:guid}/restart", Page, (Guid id, ProsperaApiClient api, CancellationToken ct) => (Task)api.RestartBankFeedAccountAsync(id.ToString(), ct));

        app.MapForm("/prospera/bank-feeds/accounts/{id:guid}/bring-back", AccountPage, (Guid id, [FromForm(Name = "feed_id")] string? feedId, ProsperaApiClient api, CancellationToken ct) =>
            api.BringBackLeftOutAsync(new() { AccountId = id.ToString(), FeedId = feedId ?? "" }, ct));

        app.MapForm("/prospera/bank-feeds/accounts/{id:guid}/separate", AccountPage, (Guid id, [FromForm(Name = "feed_id")] string? feedId, ProsperaApiClient api, CancellationToken ct) =>
            api.SeparateBankFeedPaymentAsync(new() { AccountId = id.ToString(), FeedId = feedId ?? "" }, ct));

        // The bank's own balance, by the same change as correcting it by hand. Nothing is taken that the person wasn't shown.
        app.MapForm("/prospera/bank-feeds/accounts/{id:guid}/take-balance", AccountPage, async (Guid id, [FromForm] uint version, [FromForm(Name = "bank_cents")] long bank, [FromForm(Name = "here_cents")] long here, ProsperaApiClient api, CancellationToken ct) =>
        {
            var feed = (await api.GetBankFeedAccountAsync(id.ToString(), ct)).Account;
            if (feed is not { HasBankBalanceCents: true, HasHereCents: true, CanTakeBalance: true } || (feed.BankBalanceCents, feed.HereCents) != (bank, here)) throw new ApiStaleException("The balances changed.");
            await AccountForms.CorrectAsync(await api.GetAccountAsync(feed.AccountId, ct), version, bank - here, api, ct);
        });

        // The way round that is wanted, and not "the other way": a second tap changes nothing.
        app.MapForm("/prospera/import/{id:guid}/turn-amounts", "/prospera/import/{id:guid}", (Guid id, [FromForm] string? turned, ProsperaApiClient api, CancellationToken ct) =>
            TurnAsync(id, request => request.AmountsTurned = turned == "true", api, ct));
        app.MapForm("/prospera/import/{id:guid}/turn-balance", "/prospera/import/{id:guid}", (Guid id, [FromForm] string? turned, ProsperaApiClient api, CancellationToken ct) =>
            TurnAsync(id, request => request.BalanceTurned = turned == "true", api, ct));

        app.MapForm("/prospera/import/{id:guid}/signs", "/prospera/import/{id:guid}", async (Guid id, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var fetch = (await api.GetImportPreviewAsync(id.ToString(), ct)).Fetch ?? throw new ApiNotFoundException();
            var typed = new TypedFields();
            var request = new AnswerBankFeedSignsRequest { Id = fetch.FeedAccountId };
            if (fetch.AsksAmounts && Turned(typed, form, "amounts") is { } amounts) request.AmountsTurned = amounts;
            if (fetch.AsksBalance && Turned(typed, form, "balance") is { } balance) request.BalanceTurned = balance;
            typed.ThrowIfWrong();
            await api.AnswerBankFeedSignsAsync(request, ct);
        });
    }

    private static bool? Turned(TypedFields typed, IFormCollection form, string field)
    {
        if (form[field] == "same") return false;
        if (form[field] == "turned") return true;
        typed.Wrong(field, "Choose one.");
        return null;
    }

    /// <summary>What was typed into the provider's own fields.</summary>
    private static async Task<Dictionary<string, string>> ValuesAsync(ProsperaApiClient api, string provider, IFormCollection form, CancellationToken ct) =>
        ((await api.ListFeedProvidersAsync(ct)).FirstOrDefault(p => p.Id == provider) ?? throw new ApiValidationException("Choose a company first.", new Dictionary<string, string>()))
            .Fields.ToDictionary(f => f.Id, f => form[f.Id].ToString());

    private static async Task TurnAsync(Guid id, Action<AnswerBankFeedSignsRequest> turn, ProsperaApiClient api, CancellationToken ct)
    {
        var request = new AnswerBankFeedSignsRequest { Id = ((await api.GetImportPreviewAsync(id.ToString(), ct)).Fetch ?? throw new ApiNotFoundException()).FeedAccountId };
        turn(request);
        await api.AnswerBankFeedSignsAsync(request, ct);
    }
}
