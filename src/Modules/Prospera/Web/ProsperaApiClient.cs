using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Prospera.Contracts.V1;
using Prospera.Server.Assistant;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;
using Prospera.Server.Mcp;

namespace Prospera.Server.Web;

/// <summary>FAILED_PRECONDITION from the API: not possible as things stand. The message is for the user.</summary>
public sealed class ApiPreconditionException(string message) : Exception(message);

/// <summary>UNAVAILABLE from the API: it isn't remembered, and is being worked out now. Only with <see cref="ProsperaApiClient.OnlyRemembered"/>.</summary>
public sealed class ApiNotReadyException() : Exception("It is still being worked out.");

/// <summary>ABORTED from the API: the record changed since it was opened. The message is for the user.</summary>
public sealed class ApiStaleException(string message) : Exception(message);

/// <summary>Every transaction that some filters find.</summary>
/// <param name="Rows">Each once, newest first.</param>
/// <param name="Complete">False when they were being changed each time they were read, so that one may be missing.</param>
public sealed record AllTransactions(IReadOnlyList<Transaction> Rows, bool Complete);

/// <summary>
/// The web front end's only way to the data: the API's transcoded REST/JSON routes. Messages are the proto-generated types,
/// in proto3 JSON form.
/// </summary>
/// <param name="http">Where the API is.</param>
/// <param name="settings">What is chosen; without it, what is usual.</param>
/// <param name="note">What is noted of an assistant's call.</param>
public sealed partial class ProsperaApiClient(HttpClient http, ISettings? settings = null, AssistantNote? note = null)
{
    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    /// <summary>Whether to get <see cref="ApiNotReadyException"/> rather than wait for a forecast that has to be worked out.</summary>
    public bool OnlyRemembered { get; set; }

    /// <summary>Whether anything sent that may write a record was accepted.</summary>
    public bool HasWritten { get; private set; }

    /// <summary>Who is signed in; <c>Person</c> is null while the sign-in is linked to nobody.</summary>
    public Task<GetMeResponse> GetMeAsync(CancellationToken ct = default) =>
        SendAsync<GetMeResponse>(HttpMethod.Get, "v1/me", null, ct);

    public Task<Person> LinkMeAsync(LinkMeRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, "v1/me:link", request, ct);

    public async Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct = default) =>
        (await SendAsync<ListPeopleResponse>(HttpMethod.Get, "v1/people", null, ct)).People;

    public Task<Person> CreatePersonAsync(CreatePersonRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, "v1/people", request, ct);

    public Task<Person> RenamePersonAsync(RenamePersonRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, $"v1/people/{Uri.EscapeDataString(request.Id)}:rename", request, ct);

    public Task DeletePersonAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeletePersonResponse>(HttpMethod.Delete, $"v1/people/{Uri.EscapeDataString(id)}", null, ct);

    public Task<Person> UnlinkPersonAsync(UnlinkPersonRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, $"v1/people/{Uri.EscapeDataString(request.Id)}:unlink", request, ct);

    public async Task<IReadOnlyList<Account>> ListAccountsAsync(bool includeClosed = false, CancellationToken ct = default) =>
        (await SendAsync<ListAccountsResponse>(HttpMethod.Get, $"v1/accounts{Query(("include_closed", includeClosed ? "true" : ""))}", null, ct)).Accounts;

    public Task<Account> GetAccountAsync(string id, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(id)}", null, ct);

    public Task<Account> CreateAccountAsync(CreateAccountRequest request, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Post, "v1/accounts", request, ct);

    public Task<Account> UpdateAccountAsync(UpdateAccountRequest request, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Put, $"v1/accounts/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task<Account> CloseAccountAsync(CloseAccountRequest request, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.Id)}:close", request, ct);

    public Task<Account> ReopenAccountAsync(ReopenAccountRequest request, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.Id)}:reopen", request, ct);

    public Task DeleteAccountAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteAccountResponse>(HttpMethod.Delete, $"v1/accounts/{Uri.EscapeDataString(id)}", null, ct);

    public async Task<IReadOnlyList<RecordedValue>> ListValuesAsync(string accountId, CancellationToken ct = default) =>
        (await SendAsync<ListValuesResponse>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(accountId)}/values", null, ct)).Values;

    public Task<RecordedValue> RecordValueAsync(RecordValueRequest request, CancellationToken ct = default) =>
        SendAsync<RecordedValue>(HttpMethod.Put, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/values", request, ct);

    public Task DeleteValueAsync(DeleteValueRequest request, CancellationToken ct = default) =>
        SendAsync<DeleteValueResponse>(HttpMethod.Delete, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/values{Query(Day("date", request.Date))}", null, ct);

    public Task<ListHoldingsResponse> ListHoldingsAsync(HoldingPeriod period = HoldingPeriod.All, CancellationToken ct = default) =>
        SendAsync<ListHoldingsResponse>(HttpMethod.Get, $"v1/holdings?period={(int)period}", null, ct);

    public Task<GetHoldingResponse> GetHoldingAsync(string accountId, string securityId, HoldingPeriod period = HoldingPeriod.All, CancellationToken ct = default) =>
        SendAsync<GetHoldingResponse>(HttpMethod.Get, $"v1/holdings/{Uri.EscapeDataString(accountId)}/{Uri.EscapeDataString(securityId)}?period={(int)period}", null, ct);

    public Task<GetHoldingHistoryResponse> GetHoldingHistoryAsync(HoldingPeriod period, string accountId = "", string securityId = "", CancellationToken ct = default) =>
        SendAsync<GetHoldingHistoryResponse>(HttpMethod.Get, $"v1/holdings/history{Query(("period", $"{(int)period}"), ("account_id", accountId), ("security_id", securityId))}", null, ct);

    public Task<SecuritySplit> RecordSplitAsync(RecordSplitRequest request, CancellationToken ct = default) =>
        SendAsync<SecuritySplit>(HttpMethod.Post, $"v1/securities/{Uri.EscapeDataString(request.SecurityId)}/splits", request, ct);

    public Task DeleteSplitAsync(DeleteSplitRequest request, CancellationToken ct = default) =>
        SendAsync<DeleteSplitResponse>(HttpMethod.Delete, $"v1/securities/{Uri.EscapeDataString(request.SecurityId)}/splits{Query(Day("date", request.Date))}", null, ct);

    public async Task<IReadOnlyList<HoldingEntry>> ListEntriesAsync(string accountId = "", string securityId = "", CancellationToken ct = default) =>
        (await SendAsync<ListEntriesResponse>(HttpMethod.Get, $"v1/holdings/entries{Query(("account_id", accountId), ("security_id", securityId))}", null, ct)).Entries;

    public Task<HoldingEntry> CreateEntryAsync(CreateEntryRequest request, CancellationToken ct = default) =>
        SendAsync<HoldingEntry>(HttpMethod.Post, "v1/holdings/entries", request, ct);

    public Task<HoldingEntry> UpdateEntryAsync(UpdateEntryRequest request, CancellationToken ct = default) =>
        SendAsync<HoldingEntry>(HttpMethod.Put, $"v1/holdings/entries/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task DeleteEntryAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteEntryResponse>(HttpMethod.Delete, $"v1/holdings/entries/{Uri.EscapeDataString(id)}", null, ct);

    public async Task<IReadOnlyList<Security>> ListSecuritiesAsync(CancellationToken ct = default) =>
        (await SendAsync<ListSecuritiesResponse>(HttpMethod.Get, "v1/securities", null, ct)).Securities;

    public Task<Security> UpdateSecurityAsync(UpdateSecurityRequest request, CancellationToken ct = default) =>
        SendAsync<Security>(HttpMethod.Put, $"v1/securities/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task DeleteSecurityAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteSecurityResponse>(HttpMethod.Delete, $"v1/securities/{Uri.EscapeDataString(id)}", null, ct);

    public async Task<IReadOnlyList<SecurityPrice>> ListPricesAsync(string securityId, CancellationToken ct = default) =>
        (await SendAsync<ListPricesResponse>(HttpMethod.Get, $"v1/securities/{Uri.EscapeDataString(securityId)}/prices", null, ct)).Prices;

    public Task<RecordPricesResponse> RecordPricesAsync(RecordPricesRequest request, CancellationToken ct = default) =>
        SendAsync<RecordPricesResponse>(HttpMethod.Post, "v1/securities/prices:record", request, ct);

    public async Task<IReadOnlyList<PriceCheck>> CheckPricesAsync(CheckPricesRequest request, CancellationToken ct = default) =>
        (await SendAsync<CheckPricesResponse>(HttpMethod.Post, "v1/securities/prices:check", request, ct)).Checks;

    public Task DeletePriceAsync(DeletePriceRequest request, CancellationToken ct = default) =>
        SendAsync<DeletePriceResponse>(HttpMethod.Delete, $"v1/securities/{Uri.EscapeDataString(request.SecurityId)}/prices{Query(Day("date", request.Date))}", null, ct);

    public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken ct = default) =>
        SendAsync<SearchResponse>(HttpMethod.Post, "v1/search", request, ct);

    public Task<ListTransactionsResponse> ListTransactionsAsync(ListTransactionsRequest request, CancellationToken ct = default) =>
        SendAsync<ListTransactionsResponse>(HttpMethod.Get, "v1/transactions" + Query(
        [
            ("person_id", request.PersonId), ("account_id", request.AccountId), ("category_id", request.CategoryId),
            ("uncategorised", request.Uncategorised ? "true" : ""), .. Day("from", request.From), .. Day("to", request.To),
            ("text", request.Text), ("search", request.Search), ("page_token", request.PageToken), ("rule_text", request.RuleText),
            ("rule_money_back", request.RuleMoneyBack == MoneyBack.Unspecified ? "" : Number((int)request.RuleMoneyBack)),
            ("page_size", request.PageSize == 0 ? "" : Number(request.PageSize)), ("oldest_first", request.OldestFirst ? "true" : ""),
        ]), null, ct);

    /// <summary>Every transaction the filters find, newest first, however many pages that takes.</summary>
    public async Task<AllTransactions> ListAllTransactionsAsync(ListTransactionsRequest request, CancellationToken ct = default)
    {
        var (tries, most) = settings is null ? (ProsperaSettings.OwnApiTries.Usually(), ProsperaSettings.PageMost.Usually()) : (settings.Get(ProsperaSettings.OwnApiTries), settings.Get(ProsperaSettings.PageMost));
        for (var tried = 1; ; tried++)
        {
            var (all, last, totals, next) = (new List<Transaction>(), new Dictionary<string, int>(), new HashSet<int>(), request.Clone());
            (next.PageToken, next.PageSize) = ("", most);
            do
            {
                var page = await ListTransactionsAsync(next, ct);
                foreach (var row in page.Transactions)
                {
                    last[row.Id] = all.Count;
                    all.Add(row);
                }

                totals.Add(page.TotalCount);
                next.PageToken = page.NextPageToken;
            }
            while (next.PageToken.Length > 0);

            // One whose date is changed between two pages can be missed or come twice. Then a count is off, or changes on the way.
            var complete = totals.Count == 1 && totals.Contains(all.Count) && last.Count == all.Count;
            // The last copy of one that came twice is the newer.
            if (complete || tried >= tries) return new([.. all.Where((row, i) => last[row.Id] == i)], complete);
        }
    }

    public Task<Transaction> GetTransactionAsync(string id, CancellationToken ct = default) =>
        SendAsync<Transaction>(HttpMethod.Get, $"v1/transactions/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>What was said of whether a payment will happen again.</summary>
    public Task<PaymentAnswer> GetPaymentAnswerAsync(string id, CancellationToken ct = default) =>
        SendAsync<PaymentAnswer>(HttpMethod.Get, $"v1/transactions/{Uri.EscapeDataString(id)}/answer", null, ct);

    public Task<PaymentAnswer> SetPaymentAnswerAsync(SetPaymentAnswerRequest request, CancellationToken ct = default) =>
        SendAsync<PaymentAnswer>(HttpMethod.Put, $"v1/transactions/{Uri.EscapeDataString(request.TransactionId)}/answer", request, ct);

    public Task<Transaction> CreateTransactionAsync(CreateTransactionRequest request, CancellationToken ct = default) =>
        SendAsync<Transaction>(HttpMethod.Post, "v1/transactions", request, ct);

    /// <summary>Changes only the fields that are set.</summary>
    public Task<Transaction> UpdateTransactionAsync(UpdateTransactionRequest request, CancellationToken ct = default) =>
        SendAsync<Transaction>(HttpMethod.Patch, $"v1/transactions/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task DeleteTransactionAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteTransactionResponse>(HttpMethod.Delete, $"v1/transactions/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>Returns how many transactions were given the category.</summary>
    public async Task<int> CategoriseTransactionsAsync(CategoriseTransactionsRequest request, CancellationToken ct = default) =>
        (await SendAsync<CategoriseTransactionsResponse>(HttpMethod.Post, "v1/transactions:categorise", request, ct)).Count;

    public Task<ListTransfersResponse> ListTransfersAsync(ListTransfersRequest request, CancellationToken ct = default) =>
        SendAsync<ListTransfersResponse>(HttpMethod.Get, $"v1/transfers{Query(("page_token", request.PageToken),
            ("linked_by", request.LinkedBy switch { TransferLinker.Person => "TRANSFER_LINKER_PERSON", TransferLinker.Prospera => "TRANSFER_LINKER_PROSPERA", _ => "" }), ("straight_through", request.StraightThrough ? "true" : ""))}", null, ct);

    public async Task<IReadOnlyList<MissingSide>> ListMissingSidesAsync(CancellationToken ct = default) =>
        (await SendAsync<ListMissingSidesResponse>(HttpMethod.Get, "v1/transfers:missing", null, ct)).Missing;

    public Task<GetUnlinkedPaymentsResponse> GetUnlinkedPaymentsAsync(string budgetId, CancellationToken ct = default) =>
        SendAsync<GetUnlinkedPaymentsResponse>(HttpMethod.Get, $"v1/transfers:unlinked{Query(("budget_id", budgetId))}", null, ct);

    public Task<Transaction> SplitTransactionAsync(SplitTransactionRequest request, CancellationToken ct = default) =>
        SendAsync<Transaction>(HttpMethod.Post, $"v1/transactions/{Uri.EscapeDataString(request.Id)}:split", request, ct);

    public Task<Transaction> UnsplitTransactionAsync(UnsplitTransactionRequest request, CancellationToken ct = default) =>
        SendAsync<Transaction>(HttpMethod.Post, $"v1/transactions/{Uri.EscapeDataString(request.Id)}:unsplit", request, ct);

    /// <summary>Says which budget purchases are for.</summary>
    public Task<SetForResponse> SetForAsync(SetForRequest request, CancellationToken ct = default) =>
        SendAsync<SetForResponse>(HttpMethod.Post, "v1/transactions:setFor", request, ct);

    /// <summary>What could be the other half of a transaction, nearest first.</summary>
    public async Task<IReadOnlyList<Transaction>> ListOtherHalvesAsync(string transactionId, CancellationToken ct = default) =>
        (await SendAsync<ListOtherHalvesResponse>(HttpMethod.Get, $"v1/transactions/{Uri.EscapeDataString(transactionId)}/otherHalves", null, ct)).Transactions;

    public async Task<IReadOnlyList<TransferSuggestion>> ListTransferSuggestionsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListTransferSuggestionsResponse>(HttpMethod.Get, "v1/transfers:suggest", null, ct)).Suggestions;

    public Task<LinkTransferResponse> LinkTransferAsync(LinkTransferRequest request, CancellationToken ct = default) =>
        SendAsync<LinkTransferResponse>(HttpMethod.Post, "v1/transfers", request, ct);

    /// <summary>Returns how many pairs were linked.</summary>
    public async Task<int> LinkUnambiguousTransfersAsync(CancellationToken ct = default) =>
        (await SendAsync<LinkUnambiguousTransfersResponse>(HttpMethod.Post, "v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest(), ct)).Count;

    public async Task<IReadOnlyList<LearntRoute>> ListLearntTransfersAsync(CancellationToken ct = default) =>
        (await SendAsync<ListLearntTransfersResponse>(HttpMethod.Get, "v1/transfers:learnt", null, ct)).Routes;

    public Task<LinkedLot> LinkLearntTransfersAsync(bool oneSide, CancellationToken ct = default) =>
        SendAsync<LinkedLot>(HttpMethod.Post, "v1/transfers:linkLearnt", new LinkLearntTransfersRequest { OneSide = oneSide }, ct);

    /// <summary>Returns how many transfers were undone.</summary>
    public async Task<int> UndoLinkedLotAsync(string token, CancellationToken ct = default) =>
        (await SendAsync<UndoLinkedLotResponse>(HttpMethod.Post, "v1/transfers:undoLot", new UndoLinkedLotRequest { Token = token }, ct)).Count;

    /// <summary>The others that say the same as a transaction, and could go to or come from an account when one is given.</summary>
    public async Task<IReadOnlyList<Transaction>> ListAlikeTransactionsAsync(string transactionId, string? accountId = null, CancellationToken ct = default) =>
        (await SendAsync<ListAlikeTransactionsResponse>(HttpMethod.Get, $"v1/transactions/{Uri.EscapeDataString(transactionId)}/alike{Query(("account_id", accountId ?? ""))}", null, ct)).Transactions;

    /// <summary>What may have come into an account and gone straight out again, the surest first.</summary>
    public async Task<IReadOnlyList<StraightThroughPair>> ListStraightThroughAsync(CancellationToken ct = default) =>
        (await SendAsync<ListStraightThroughResponse>(HttpMethod.Get, "v1/transfers:straightThrough", null, ct)).Pairs;

    /// <summary>Zeroes out what went straight through an account, each pair by the ids of what left and what came in.</summary>
    public Task<SetStraightThroughResponse> SetStraightThroughAsync(IEnumerable<TransactionPair> pairs, CancellationToken ct = default) =>
        SendAsync<SetStraightThroughResponse>(HttpMethod.Post, "v1/transfers:setStraightThrough", new SetStraightThroughRequest { Pairs = { pairs } }, ct);

    /// <summary>What was linked together lately and can still be undone.</summary>
    public async Task<ListLinkedLotsResponse> ListLinkedLotsAsync(string pageToken = "", CancellationToken ct = default) =>
        await SendAsync<ListLinkedLotsResponse>(HttpMethod.Get, "v1/transfers:lots?page_token=" + Uri.EscapeDataString(pageToken), null, ct);

    /// <summary>Returns the transaction, and the others that were marked with it.</summary>
    public Task<MarkTransferToAccountResponse> MarkTransferToAccountAsync(MarkTransferToAccountRequest request, CancellationToken ct = default) =>
        SendAsync<MarkTransferToAccountResponse>(HttpMethod.Post, $"v1/transactions/{Uri.EscapeDataString(request.TransactionId)}:markTransfers", request, ct);

    public Task<Transaction> UnlinkTransferAsync(string transactionId, CancellationToken ct = default) =>
        SendAsync<Transaction>(HttpMethod.Post, $"v1/transactions/{Uri.EscapeDataString(transactionId)}:unlinkTransfer", new UnlinkTransferRequest(), ct);

    public async Task<IReadOnlyList<Category>> ListCategoriesAsync(bool includeArchived = false, CancellationToken ct = default) =>
        (await SendAsync<ListCategoriesResponse>(HttpMethod.Get, $"v1/categories{Query(("include_archived", includeArchived ? "true" : ""))}", null, ct)).Categories;

    public Task<Category> CreateCategoryAsync(CreateCategoryRequest request, CancellationToken ct = default) =>
        SendAsync<Category>(HttpMethod.Post, "v1/categories", request, ct);

    public Task<Category> UpdateCategoryAsync(UpdateCategoryRequest request, CancellationToken ct = default) =>
        SendAsync<Category>(HttpMethod.Put, $"v1/categories/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task<Category> ArchiveCategoryAsync(ArchiveCategoryRequest request, CancellationToken ct = default) =>
        SendAsync<Category>(HttpMethod.Post, $"v1/categories/{Uri.EscapeDataString(request.Id)}:archive", request, ct);

    public Task<Category> RestoreCategoryAsync(RestoreCategoryRequest request, CancellationToken ct = default) =>
        SendAsync<Category>(HttpMethod.Post, $"v1/categories/{Uri.EscapeDataString(request.Id)}:restore", request, ct);

    public Task DeleteCategoryAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteCategoryResponse>(HttpMethod.Delete, $"v1/categories/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>The rules, in the order they are tried.</summary>
    public async Task<IReadOnlyList<CategoryRule>> ListRulesAsync(CancellationToken ct = default) =>
        (await SendAsync<ListRulesResponse>(HttpMethod.Get, "v1/rules", null, ct)).Rules;

    /// <summary>How many transactions here have this text in their description.</summary>
    /// <param name="text">The text.</param>
    /// <param name="word">What lets the question about a rule ask it (<see cref="Auth.RuleQuestion"/>).</param>
    /// <param name="ct">When they gave up.</param>
    public async Task<int> CountRuleMatchesAsync(string text, string word, CancellationToken ct = default) =>
        (await SendAsync<CountRuleMatchesResponse>(HttpMethod.Post, "v1/rules:count", new CountRuleMatchesRequest { Text = text }, ct, (Auth.RuleQuestion.Header, word))).Count;

    public Task<CategoryRule> CreateRuleAsync(CreateRuleRequest request, CancellationToken ct = default) =>
        SendAsync<CategoryRule>(HttpMethod.Post, "v1/rules", request, ct);

    public Task<CategoryRule> UpdateRuleAsync(UpdateRuleRequest request, CancellationToken ct = default) =>
        SendAsync<CategoryRule>(HttpMethod.Put, $"v1/rules/{Uri.EscapeDataString(request.Id)}", request, ct);

    /// <summary>Returns every rule in its new order.</summary>
    public async Task<IReadOnlyList<CategoryRule>> MoveRuleAsync(MoveRuleRequest request, CancellationToken ct = default) =>
        (await SendAsync<MoveRuleResponse>(HttpMethod.Post, $"v1/rules/{Uri.EscapeDataString(request.Id)}:move", request, ct)).Rules;

    public Task DeleteRuleAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteRuleResponse>(HttpMethod.Delete, $"v1/rules/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>Returns how many transactions got a category.</summary>
    public async Task<int> ApplyRulesAsync(CancellationToken ct = default) =>
        (await SendAsync<ApplyRulesResponse>(HttpMethod.Post, "v1/rules:apply", new ApplyRulesRequest(), ct)).CategorisedCount;

    /// <summary>Uploads a bank file as a draft. A file that can't be read is an <see cref="ApiValidationException"/> on "content".</summary>
    public Task<Import> StartImportAsync(StartImportRequest request, CancellationToken ct = default) =>
        SendAsync<Import>(HttpMethod.Post, "v1/imports", request, ct);

    public Task<ImportPreview> GetImportPreviewAsync(string id, CancellationToken ct = default) =>
        SendAsync<ImportPreview>(HttpMethod.Get, $"v1/imports/{Uri.EscapeDataString(id)}/preview", null, ct);

    public Task<ImportPreview> SetCsvMappingAsync(SetCsvMappingRequest request, CancellationToken ct = default) =>
        SendAsync<ImportPreview>(HttpMethod.Put, $"v1/imports/{Uri.EscapeDataString(request.Id)}/mapping", request, ct);

    public Task<ImportPreview> SetImportAccountAsync(SetImportAccountRequest request, CancellationToken ct = default) =>
        SendAsync<ImportPreview>(HttpMethod.Put, $"v1/imports/{Uri.EscapeDataString(request.Id)}/account", request, ct);

    /// <summary>What importing several drafts together would do.</summary>
    /// <param name="ids">Which drafts; none for the caller's own.</param>
    /// <param name="ct">Stops waiting for it.</param>
    public Task<GetImportPlanResponse> GetImportPlanAsync(IEnumerable<string>? ids = null, CancellationToken ct = default) =>
        SendAsync<GetImportPlanResponse>(HttpMethod.Get, $"v1/imports:plan{Query([.. (ids ?? []).Select(id => ("import_ids", id))])}", null, ct);

    /// <summary>Gives the plan's drafts their accounts, adding those that are new: all of it or none.</summary>
    public Task<PrepareImportsResponse> PrepareImportsAsync(PrepareImportsRequest request, CancellationToken ct = default) =>
        SendAsync<PrepareImportsResponse>(HttpMethod.Post, "v1/imports:prepare", request, ct);

    /// <summary>Removes the imports confirmed together: all of them or none.</summary>
    public Task<UndoImportsResponse> UndoImportsAsync(UndoImportsRequest request, CancellationToken ct = default) =>
        SendAsync<UndoImportsResponse>(HttpMethod.Post, "v1/imports:undoBatch", request, ct);

    /// <summary>Remembers what the bank's own words for categories mean.</summary>
    public Task SetBankCategoriesAsync(SetBankCategoriesRequest request, CancellationToken ct = default) =>
        SendAsync<SetBankCategoriesResponse>(HttpMethod.Post, "v1/imports:setBankCategories", request, ct);

    public Task<Import> ConfirmImportAsync(ConfirmImportRequest request, CancellationToken ct = default) =>
        SendAsync<Import>(HttpMethod.Post, $"v1/imports/{Uri.EscapeDataString(request.Id)}:confirm", request, ct);

    public Task DiscardImportAsync(string id, CancellationToken ct = default) =>
        SendAsync<DiscardImportResponse>(HttpMethod.Post, $"v1/imports/{Uri.EscapeDataString(id)}:discard", new DiscardImportRequest(), ct);

    public Task<Import> UndoImportAsync(string id, string planToken, bool removeShared = false, bool reopenAccount = false, CancellationToken ct = default) =>
        SendAsync<Import>(HttpMethod.Post, $"v1/imports/{Uri.EscapeDataString(id)}:undo", new UndoImportRequest { RemoveShared = removeShared, ReopenAccount = reopenAccount, PlanToken = planToken }, ct);

    public Task<GetImportResponse> GetImportAsync(string id, CancellationToken ct = default) =>
        SendAsync<GetImportResponse>(HttpMethod.Get, $"v1/imports/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>Drafts, confirmed imports and undone ones, newest first; for one account when it is given.</summary>
    public async Task<IReadOnlyList<Import>> ListImportsAsync(string accountId = "", CancellationToken ct = default) =>
        (await SendAsync<ListImportsResponse>(HttpMethod.Get, $"v1/imports{Query(("account_id", accountId))}", null, ct)).Imports;

    public Task<GetNetWorthResponse> GetNetWorthAsync(CancellationToken ct = default) =>
        SendAsync<GetNetWorthResponse>(HttpMethod.Get, "v1/net-worth", null, ct);

    public async Task<IReadOnlyList<NetWorthHistoryPoint>> GetNetWorthHistoryAsync(HistoryRange range, CancellationToken ct = default) =>
        (await SendAsync<GetNetWorthHistoryResponse>(HttpMethod.Get, $"v1/net-worth/history?range={(int)range}", null, ct)).Points;

    /// <summary>A month's money in and out, for one person's shares or, without one, the household.</summary>
    public Task<GetMoneyInOutResponse> GetMoneyInOutAsync(int year, int month, string personId = "", CancellationToken ct = default) =>
        SendAsync<GetMoneyInOutResponse>(HttpMethod.Get, "v1/money-in-out" + Query(("year", Number(year)), ("month", Number(month)), ("person_id", personId)), null, ct);

    /// <summary>The same between two days.</summary>
    public Task<GetMoneyInOutResponse> GetMoneyInOutAsync(Google.Type.Date from, Google.Type.Date to, CancellationToken ct = default) =>
        SendAsync<GetMoneyInOutResponse>(HttpMethod.Get, "v1/money-in-out" + Query([.. Day("from", from), .. Day("to", to)]), null, ct);

    /// <summary>Recurring income, bills and transfers, by kind and name.</summary>
    public async Task<IReadOnlyList<RecurringItem>> ListRecurringItemsAsync(bool includeEnded = false, CancellationToken ct = default) =>
        (await SendAsync<ListRecurringItemsResponse>(HttpMethod.Get, $"v1/recurring{Query(("include_ended", includeEnded ? "true" : ""))}", null, ct)).Items;

    /// <summary>What seems to recur in the household's transactions and isn't an item yet.</summary>
    public async Task<IReadOnlyList<RecurringSuggestion>> ListRecurringSuggestionsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListRecurringSuggestionsResponse>(HttpMethod.Get, "v1/recurring/suggestions", null, ct)).Suggestions;

    public Task DismissRecurringSuggestionAsync(DismissRecurringSuggestionRequest request, CancellationToken ct = default) =>
        SendAsync<DismissRecurringSuggestionResponse>(HttpMethod.Post, "v1/recurring/suggestions:dismiss", request, ct);

    public Task<RecurringItem> CreateRecurringItemAsync(CreateRecurringItemRequest request, CancellationToken ct = default) =>
        SendAsync<RecurringItem>(HttpMethod.Post, "v1/recurring", request, ct);

    public Task<RecurringItem> UpdateRecurringItemAsync(UpdateRecurringItemRequest request, CancellationToken ct = default) =>
        SendAsync<RecurringItem>(HttpMethod.Put, $"v1/recurring/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task<RecurringItem> EndRecurringItemAsync(EndRecurringItemRequest request, CancellationToken ct = default) =>
        SendAsync<RecurringItem>(HttpMethod.Post, $"v1/recurring/{Uri.EscapeDataString(request.Id)}:end", request, ct);

    public Task DeleteRecurringItemAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteRecurringItemResponse>(HttpMethod.Delete, $"v1/recurring/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>What is due in a period, by date, paid or not.</summary>
    public async Task<IReadOnlyList<Occurrence>> ListOccurrencesAsync(ListOccurrencesRequest request, CancellationToken ct = default) =>
        (await SendAsync<ListOccurrencesResponse>(HttpMethod.Get, "v1/recurring/occurrences" + Query(
            [.. Day("from", request.From), .. Day("to", request.To), ("account_id", request.AccountId), ("budget_id", request.BudgetId), ("on_my_calendar", request.OnMyCalendar ? "true" : "")]), null, ct)).Occurrences;

    /// <summary>The categories of the home's bills, and which of them this person keeps off their calendar.</summary>
    public async Task<IReadOnlyList<CalendarCategory>> ListCalendarCategoriesAsync(CancellationToken ct = default) =>
        (await SendAsync<ListCalendarCategoriesResponse>(HttpMethod.Get, "v1/calendar-categories", null, ct)).Categories;

    public Task SetCalendarCategoriesAsync(SetCalendarCategoriesRequest request, CancellationToken ct = default) =>
        SendAsync<SetCalendarCategoriesResponse>(HttpMethod.Put, "v1/calendar-categories", request, ct);

    public Task<Occurrence> SkipOccurrenceAsync(SkipOccurrenceRequest request, CancellationToken ct = default) =>
        SendAsync<Occurrence>(HttpMethod.Post, $"v1/recurring/{Uri.EscapeDataString(request.Id)}:skip", request, ct);

    public Task<Occurrence> MatchOccurrenceAsync(MatchOccurrenceRequest request, CancellationToken ct = default) =>
        SendAsync<Occurrence>(HttpMethod.Post, $"v1/recurring/{Uri.EscapeDataString(request.Id)}:match", request, ct);

    /// <summary>Takes back a skip or a chosen transaction.</summary>
    public Task<Occurrence> ClearOccurrenceAsync(ClearOccurrenceRequest request, CancellationToken ct = default) =>
        SendAsync<Occurrence>(HttpMethod.Post, $"v1/recurring/{Uri.EscapeDataString(request.Id)}:clear", request, ct);

    /// <summary>The joint budget, then each person's.</summary>
    public async Task<IReadOnlyList<Budget>> ListBudgetsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListBudgetsResponse>(HttpMethod.Get, "v1/budgets", null, ct)).Budgets;

    /// <summary>Which day weeks start on, and when that was chosen.</summary>
    public Task<WeekStart> GetWeekStartAsync(CancellationToken ct = default) => SendAsync<WeekStart>(HttpMethod.Get, "v1/budget-week", null, ct);

    /// <summary>What another day would do to each budget's week.</summary>
    public Task<PreviewWeekStartResponse> PreviewWeekStartAsync(Google.Type.DayOfWeek starts, CancellationToken ct = default) =>
        SendAsync<PreviewWeekStartResponse>(HttpMethod.Get, $"v1/budget-week:preview?starts={(int)starts}", null, ct);

    public Task<WeekStart> ChangeWeekStartAsync(ChangeWeekStartRequest request, CancellationToken ct = default) =>
        SendAsync<WeekStart>(HttpMethod.Put, "v1/budget-week", request, ct);

    public Task<Budget> UpdateBudgetAsync(UpdateBudgetRequest request, CancellationToken ct = default) =>
        SendAsync<Budget>(HttpMethod.Put, $"v1/budgets/{Uri.EscapeDataString(request.Id)}", request, ct);

    /// <summary>Returns the id of the budget the account is in now; empty when it is in none.</summary>
    public async Task<string> SetBudgetAccountAsync(SetBudgetAccountRequest request, CancellationToken ct = default) =>
        (await SendAsync<SetBudgetAccountResponse>(HttpMethod.Put, $"v1/budgets/accounts/{Uri.EscapeDataString(request.AccountId)}", request, ct)).BudgetId;

    /// <summary>What <see cref="SetBudgetAccountAsync"/> would change.</summary>
    public Task<PreviewBudgetAccountResponse> PreviewBudgetAccountAsync(string accountId, bool inBudget, CancellationToken ct = default) =>
        SendAsync<PreviewBudgetAccountResponse>(HttpMethod.Get, $"v1/budgets/accounts/{Uri.EscapeDataString(accountId)}/preview?in_budget={(inBudget ? "true" : "false")}", null, ct);

    /// <summary>The accounts that money only passes through and that no budget counts.</summary>
    public async Task<IReadOnlyList<BudgetAccountSuggestion>> SuggestBudgetAccountsAsync(CancellationToken ct = default) =>
        (await SendAsync<SuggestBudgetAccountsResponse>(HttpMethod.Get, "v1/budgets/accounts:suggest", null, ct)).Suggestions;

    /// <summary>The accounts that won't cover what is due from them.</summary>
    public async Task<IReadOnlyList<AccountShortfall>> ListAccountShortfallsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListAccountShortfallsResponse>(HttpMethod.Get, "v1/budgets/accounts:shortfalls", null, ct)).Shortfalls;

    /// <summary>Whether spending is shared, what is usually for whom, and what is owed.</summary>
    public Task<SharedSpending> GetSharingAsync(CancellationToken ct = default) => SendAsync<SharedSpending>(HttpMethod.Get, "v1/sharing", null, ct);

    /// <summary>Payments that reached one person's card from another budget, and what they were for.</summary>
    public Task<ListCardPaymentsResponse> ListCardPaymentsAsync(bool countOnly = false, CancellationToken ct = default) =>
        SendAsync<ListCardPaymentsResponse>(HttpMethod.Get, countOnly ? "v1/cardPayments?count_only=true" : "v1/cardPayments", null, ct);

    /// <summary>One of them, with what it could be for.</summary>
    public Task<CardPayment> GetCardPaymentAsync(string id, bool older, CancellationToken ct = default) =>
        SendAsync<CardPayment>(HttpMethod.Get, $"v1/cardPayments/{Uri.EscapeDataString(id)}?older={(older ? "true" : "false")}", null, ct);

    public Task<SettlePurchasesResponse> SettlePurchasesAsync(SettlePurchasesRequest request, CancellationToken ct = default) =>
        SendAsync<SettlePurchasesResponse>(HttpMethod.Post, $"v1/cardPayments/{Uri.EscapeDataString(request.Id)}:settle", request, ct);

    public Task<UndoSettlingResponse> UndoSettlingAsync(string id, CancellationToken ct = default) =>
        SendAsync<UndoSettlingResponse>(HttpMethod.Post, $"v1/cardPayments/{Uri.EscapeDataString(id)}:undo", new UndoSettlingRequest { Id = id }, ct);

    /// <summary>What was marked as a transfer on two accounts and is taken for one payment.</summary>
    public async Task<IReadOnlyList<JoinedPayment>> ListJoinedPaymentsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListJoinedPaymentsResponse>(HttpMethod.Get, "v1/sharing/joinedPayments", null, ct)).Payments;

    /// <summary>What a choice would change, without making it.</summary>
    public Task<PreviewSharingResponse> PreviewSharingAsync(SharingChoice choice, CancellationToken ct = default) =>
        SendAsync<PreviewSharingResponse>(HttpMethod.Post, "v1/sharing:preview", new PreviewSharingRequest { Choice = choice }, ct);

    public Task<SharedSpending> SetSharingAsync(SetSharingRequest request, CancellationToken ct = default) =>
        SendAsync<SharedSpending>(HttpMethod.Put, "v1/sharing", request, ct);

    /// <summary>Says what an account or a category is usually for.</summary>
    public Task SetUsualForAsync(SetUsualForRequest request, CancellationToken ct = default) =>
        SendAsync<SetUsualForResponse>(HttpMethod.Post, "v1/sharing:usualFor", request, ct);

    /// <summary>A budget for the week or month a date is in; today's when it isn't set.</summary>
    public Task<BudgetPeriod> GetBudgetPeriodAsync(GetBudgetPeriodRequest request, CancellationToken ct = default) =>
        SendAsync<BudgetPeriod>(HttpMethod.Get, $"v1/budgets/{Uri.EscapeDataString(request.BudgetId)}/period{Query([("view", Number((int)request.View)), .. Day("date", request.Date)])}", null, ct);

    /// <summary>The transactions behind a budget's figures, all or those that count as one thing.</summary>
    public async Task<IReadOnlyList<BudgetLine>> ListBudgetLinesAsync(ListBudgetLinesRequest request, CancellationToken ct = default) =>
        (await SendAsync<ListBudgetLinesResponse>(HttpMethod.Get,
            $"v1/budgets/{Uri.EscapeDataString(request.BudgetId)}/lines{Query([("view", Number((int)request.View)), .. Day("date", request.Date), ("kind", Number((int)request.Kind))])}", null, ct)).Lines;

    public async Task<IReadOnlyList<Envelope>> ListEnvelopesAsync(string budgetId, bool includeArchived = false, CancellationToken ct = default) =>
        (await SendAsync<ListEnvelopesResponse>(HttpMethod.Get, $"v1/budgets/{Uri.EscapeDataString(budgetId)}/envelopes{Query(("include_archived", includeArchived ? "true" : ""))}", null, ct)).Envelopes;

    /// <summary>
    /// The envelopes of each budget, in the order given, asking about a few at a time so that one page never takes every connection there
    /// is. A budget goes with its person, so one that has gone since the budgets were read has none.
    /// </summary>
    public async Task<IReadOnlyList<(Budget Budget, Envelope Envelope)>> ListEnvelopesOfEachAsync(IReadOnlyList<Budget> budgets, bool includeArchived = false, CancellationToken ct = default)
    {
        var all = new List<(Budget, Envelope)>();
        foreach (var few in budgets.Chunk(4))
        {
            var found = await Task.WhenAll(few.Select(b => ForecastForms.OrNoneAsync(ListEnvelopesAsync(b.Id, includeArchived, ct))));
            all.AddRange(few.Zip(found).SelectMany(b => (b.Second ?? []).Select(e => (b.First, e))));
        }

        return all;
    }

    /// <summary>How much can be spent until the next pay, and why.</summary>
    public Task<SafeToSpend> GetSafeToSpendAsync(string budgetId, CancellationToken ct = default) =>
        SendAsync<SafeToSpend>(HttpMethod.Get, $"v1/budgets/{Uri.EscapeDataString(budgetId)}/safeToSpend", null, ct);

    /// <summary>Envelopes to start from, from what the budget really spent.</summary>
    public Task<SuggestEnvelopesResponse> SuggestEnvelopesAsync(string budgetId, CancellationToken ct = default) =>
        SendAsync<SuggestEnvelopesResponse>(HttpMethod.Get, $"v1/budgets/{Uri.EscapeDataString(budgetId)}/envelopes:suggest", null, ct);

    public Task<Envelope> CreateEnvelopeAsync(CreateEnvelopeRequest request, CancellationToken ct = default) =>
        SendAsync<Envelope>(HttpMethod.Post, $"v1/budgets/{Uri.EscapeDataString(request.BudgetId)}/envelopes", request, ct);

    public Task<Envelope> UpdateEnvelopeAsync(UpdateEnvelopeRequest request, CancellationToken ct = default) =>
        SendAsync<Envelope>(HttpMethod.Put, $"v1/envelopes/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task<SetEnvelopeAmountResponse> SetEnvelopeAmountAsync(SetEnvelopeAmountRequest request, CancellationToken ct = default) =>
        SendAsync<SetEnvelopeAmountResponse>(HttpMethod.Post, $"v1/envelopes/{Uri.EscapeDataString(request.Id)}:setAmount", request, ct);

    public Task<Envelope> ArchiveEnvelopeAsync(ArchiveEnvelopeRequest request, CancellationToken ct = default) =>
        SendAsync<Envelope>(HttpMethod.Post, $"v1/envelopes/{Uri.EscapeDataString(request.Id)}:archive", request, ct);

    public Task<Envelope> RestoreEnvelopeAsync(RestoreEnvelopeRequest request, CancellationToken ct = default) =>
        SendAsync<Envelope>(HttpMethod.Post, $"v1/envelopes/{Uri.EscapeDataString(request.Id)}:restore", request, ct);

    /// <summary>An envelope with its figures, its last weeks and the transactions behind the period.</summary>
    public Task<GetEnvelopeResponse> GetEnvelopeAsync(GetEnvelopeRequest request, CancellationToken ct = default) =>
        SendAsync<GetEnvelopeResponse>(HttpMethod.Get, $"v1/envelopes/{Uri.EscapeDataString(request.Id)}{Query([("view", Number((int)request.View)), .. Day("date", request.Date)])}", null, ct);

    public Task<EnvelopeMove> MoveMoneyAsync(MoveMoneyRequest request, CancellationToken ct = default) =>
        SendAsync<EnvelopeMove>(HttpMethod.Post, $"v1/budgets/{Uri.EscapeDataString(request.BudgetId)}/moves", request, ct);

    /// <summary>The money moved in a period, newest first. A date that isn't set doesn't limit it.</summary>
    public async Task<IReadOnlyList<EnvelopeMove>> ListMovesAsync(ListMovesRequest request, CancellationToken ct = default) =>
        (await SendAsync<ListMovesResponse>(HttpMethod.Get, $"v1/budgets/{Uri.EscapeDataString(request.BudgetId)}/moves{Query([.. Day("from", request.From), .. Day("to", request.To)])}", null, ct)).Moves;

    public Task DeleteMoveAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteMoveResponse>(HttpMethod.Delete, $"v1/moves/{Uri.EscapeDataString(id)}", null, ct);

    public Task<ListChangesResponse> ListChangesAsync(ListChangesRequest request, CancellationToken ct = default) =>
        SendAsync<ListChangesResponse>(HttpMethod.Get, $"v1/changes{Query(("record_id", request.RecordId), ("page_token", request.PageToken))}", null, ct);

    /// <summary>An account's forecast terms; none are set when none have been entered.</summary>
    public Task<AccountTerms> GetAccountTermsAsync(string accountId, CancellationToken ct = default) =>
        SendAsync<AccountTerms>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(accountId)}/terms", null, ct);

    /// <summary>Replaces an account's terms, or removes them when the request has none.</summary>
    public Task<AccountTerms> SetAccountTermsAsync(SetAccountTermsRequest request, CancellationToken ct = default) =>
        SendAsync<AccountTerms>(HttpMethod.Put, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/terms", request, ct);

    public Task<PayDetail> GetPayDetailAsync(string itemId, CancellationToken ct = default) =>
        SendAsync<PayDetail>(HttpMethod.Get, $"v1/recurring/{Uri.EscapeDataString(itemId)}/pay", null, ct);

    public Task<PayDetail> SetPayDetailAsync(SetPayDetailRequest request, CancellationToken ct = default) =>
        SendAsync<PayDetail>(HttpMethod.Put, $"v1/recurring/{Uri.EscapeDataString(request.ItemId)}/pay", request, ct);

    public Task ClearPayDetailAsync(string itemId, uint version, CancellationToken ct = default) =>
        SendAsync<ClearPayDetailResponse>(HttpMethod.Delete, $"v1/recurring/{Uri.EscapeDataString(itemId)}/pay?version={version}", null, ct);

    public Task<RentalDetail> GetRentalDetailAsync(string accountId, CancellationToken ct = default) =>
        SendAsync<RentalDetail>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(accountId)}/rental", null, ct);

    public Task<RentalDetail> SetRentalDetailAsync(SetRentalDetailRequest request, CancellationToken ct = default) =>
        SendAsync<RentalDetail>(HttpMethod.Put, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/rental", request, ct);

    public Task ClearRentalDetailAsync(string accountId, uint version, CancellationToken ct = default) =>
        SendAsync<ClearRentalDetailResponse>(HttpMethod.Delete, $"v1/accounts/{Uri.EscapeDataString(accountId)}/rental?version={version}", null, ct);

    public Task<PersonTax> GetPersonTaxAsync(string personId, CancellationToken ct = default) =>
        SendAsync<PersonTax>(HttpMethod.Get, $"v1/people/{Uri.EscapeDataString(personId)}/tax", null, ct);

    public Task<PersonTax> SetPersonTaxAsync(SetPersonTaxRequest request, CancellationToken ct = default) =>
        SendAsync<PersonTax>(HttpMethod.Put, $"v1/people/{Uri.EscapeDataString(request.PersonId)}/tax", request, ct);

    /// <summary>The assumptions in force, and their defaults.</summary>
    public Task<GetAssumptionsResponse> GetAssumptionsAsync(CancellationToken ct = default) =>
        SendAsync<GetAssumptionsResponse>(HttpMethod.Get, "v1/forecast/assumptions", null, ct);

    public Task<Assumptions> SetAssumptionsAsync(Assumptions assumptions, CancellationToken ct = default) =>
        SendAsync<Assumptions>(HttpMethod.Put, "v1/forecast/assumptions", new SetAssumptionsRequest { Assumptions = assumptions }, ct);

    public Task<Assumptions> ResetAssumptionsAsync(uint version, CancellationToken ct = default) =>
        SendAsync<Assumptions>(HttpMethod.Post, "v1/forecast/assumptions:reset", new ResetAssumptionsRequest { Version = version }, ct);

    /// <summary>The tax and super figures by financial year, with their sources.</summary>
    public async Task<IReadOnlyList<TaxTable>> ListTaxTablesAsync(CancellationToken ct = default) =>
        (await SendAsync<ListTaxTablesResponse>(HttpMethod.Get, "v1/forecast/taxTables", null, ct)).Tables;

    public Task<RunForecastResponse> RunForecastAsync(RunForecastRequest request, CancellationToken ct = default) =>
        SendAsync<RunForecastResponse>(HttpMethod.Post, "v1/forecast:run", request, ct);

    public Task<ListForecastEventsResponse> ListForecastEventsAsync(ListForecastEventsRequest request, CancellationToken ct = default) =>
        SendAsync<ListForecastEventsResponse>(HttpMethod.Get, "v1/forecast/events" + Query(
        [
            ("years", $"{request.Years}"), .. request.ScenarioIds.Select(id => ("scenario_ids", id)), ("person_id", request.PersonId), ("account_id", request.AccountId),
            ("kind", request.Kind == default ? "" : $"{(int)request.Kind}"), ("figure", request.Figure == default ? "" : $"{(int)request.Figure}"),
            .. Day("from", request.From), .. Day("to", request.To), ("page_token", request.PageToken), ("tax_person_id", request.TaxPersonId),
        ]), null, ct);

    /// <summary>What moved through the accounts in a period.</summary>
    public Task<GetFlowResponse> GetFlowAsync(GetFlowRequest request, CancellationToken ct = default) =>
        SendAsync<GetFlowResponse>(HttpMethod.Get, "v1/flow" + Query([("period", Number((int)request.Period)), .. Day("date", request.Date), ("pay_item_id", request.PayItemId), ("include_planned", request.IncludePlanned ? "true" : ""), ("account_id", request.AccountId), ("day_of_month", request.DayOfMonth == 0 ? "" : Number(request.DayOfMonth))]), null, ct);

    /// <param name="envelopeId">For only the goals on an envelope, which needs no forecast.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="wholeHistory">Everything recorded instead of the last year.</param>
    public Task<ListGoalProgressResponse> ListGoalProgressAsync(string envelopeId = "", CancellationToken ct = default, bool wholeHistory = false) =>
        SendAsync<ListGoalProgressResponse>(HttpMethod.Get, $"v1/goals:progress{Query(("envelope_id", envelopeId), ("whole_history", wholeHistory ? "true" : ""))}", null, ct);

    public async Task<IReadOnlyList<Goal>> ListGoalsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListGoalsResponse>(HttpMethod.Get, "v1/goals", null, ct)).Goals;

    public Task<Account> CreateLoanAsync(CreateLoanRequest request, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Post, "v1/loans", request, ct);

    public Task<CheckLoanInterestResponse> CheckLoanInterestAsync(string accountId, CancellationToken ct = default) =>
        SendAsync<CheckLoanInterestResponse>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(accountId)}/interestCheck", null, ct);

    /// <summary>What an account's own interest shows it has paid.</summary>
    public Task<PaidRate> GetPaidRateAsync(string accountId, CancellationToken ct = default) => SendAsync<PaidRate>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(accountId)}/paidRate", null, ct);

    /// <summary>Those that no longer fit what was entered.</summary>
    public async Task<IReadOnlyList<PaidRate>> ListPaidRatesAsync(CancellationToken ct = default) => (await SendAsync<ListPaidRatesResponse>(HttpMethod.Get, "v1/paidRates", null, ct)).Rates;

    public Task<PaidRate> UsePaidRateAsync(UsePaidRateRequest request, CancellationToken ct = default) =>
        SendAsync<PaidRate>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/paidRate:use", request, ct);

    public Task<PaidRate> UndoPaidRateAsync(UndoPaidRateRequest request, CancellationToken ct = default) =>
        SendAsync<PaidRate>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/paidRate:undo", request, ct);

    public Task<PaidRate> DismissPaidRateAsync(DismissPaidRateRequest request, CancellationToken ct = default) =>
        SendAsync<PaidRate>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/paidRate:dismiss", request, ct);

    /// <summary>What the bank's rows on a loan say of its rate and offsets.</summary>
    public Task<NotedTerms> GetNotedTermsAsync(string accountId, CancellationToken ct = default) => GetNotedTermsAsync(accountId, "", [], ct);

    /// <summary>The same with only some lines of an offer accepted.</summary>
    public Task<NotedTerms> GetNotedTermsAsync(string accountId, string offer, IEnumerable<int> lines, CancellationToken ct = default) =>
        SendAsync<NotedTerms>(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(accountId)}/notedTerms{(offer.Length == 0 ? "" : $"?offer={Uri.EscapeDataString(offer)}{string.Concat(lines.Select(l => string.Create(CultureInfo.InvariantCulture, $"&lines={l}")))}")}", null, ct);

    /// <summary>The loans with something on offer.</summary>
    public async Task<IReadOnlyList<NotedTerms>> ListNotedTermsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListNotedTermsResponse>(HttpMethod.Get, "v1/notedTerms", null, ct)).Loans;

    public Task<NotedTerms> UseNotedTermsAsync(UseNotedTermsRequest request, CancellationToken ct = default) =>
        SendAsync<NotedTerms>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/notedTerms:use", request, ct);

    public Task<NotedTerms> UndoNotedTermsAsync(UndoNotedTermsRequest request, CancellationToken ct = default) =>
        SendAsync<NotedTerms>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/notedTerms:undo", request, ct);

    public Task<NotedTerms> DismissNotedTermsAsync(DismissNotedTermsRequest request, CancellationToken ct = default) =>
        SendAsync<NotedTerms>(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(request.AccountId)}/notedTerms:dismiss", request, ct);

    public Task<Goal> CreateGoalAsync(CreateGoalRequest request, CancellationToken ct = default) =>
        SendAsync<Goal>(HttpMethod.Post, "v1/goals", request, ct);

    public Task<Goal> UpdateGoalAsync(UpdateGoalRequest request, CancellationToken ct = default) =>
        SendAsync<Goal>(HttpMethod.Put, $"v1/goals/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task<Goal> MoveGoalAsync(MoveGoalRequest request, CancellationToken ct = default) =>
        SendAsync<Goal>(HttpMethod.Post, $"v1/goals/{Uri.EscapeDataString(request.Id)}:move", request, ct);

    public Task DeleteGoalAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteGoalResponse>(HttpMethod.Delete, $"v1/goals/{Uri.EscapeDataString(id)}", null, ct);

    public async Task<IReadOnlyList<Scenario>> ListScenariosAsync(CancellationToken ct = default) =>
        (await SendAsync<ListScenariosResponse>(HttpMethod.Get, "v1/scenarios", null, ct)).Scenarios;

    public Task<Scenario> GetScenarioAsync(string id, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Get, $"v1/scenarios/{Uri.EscapeDataString(id)}", null, ct);

    public Task<Scenario> CreateScenarioAsync(CreateScenarioRequest request, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Post, "v1/scenarios", request, ct);

    public Task<Scenario> UpdateScenarioAsync(UpdateScenarioRequest request, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Put, $"v1/scenarios/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task DeleteScenarioAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeleteScenarioResponse>(HttpMethod.Delete, $"v1/scenarios/{Uri.EscapeDataString(id)}", null, ct);

    public Task<Scenario> CopyScenarioAsync(CopyScenarioRequest request, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Post, $"v1/scenarios/{Uri.EscapeDataString(request.Id)}:copy", request, ct);

    /// <summary>Adds a change to a scenario, and gives the scenario back.</summary>
    public Task<Scenario> AddChangeAsync(AddChangeRequest request, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Post, $"v1/scenarios/{Uri.EscapeDataString(request.ScenarioId)}/changes", request, ct);

    public Task<Scenario> UpdateChangeAsync(UpdateChangeRequest request, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Put, $"v1/scenarios/{Uri.EscapeDataString(request.ScenarioId)}/changes/{Uri.EscapeDataString(request.Id)}", request, ct);

    public Task<Scenario> RemoveChangeAsync(string scenarioId, string id, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Delete, $"v1/scenarios/{Uri.EscapeDataString(scenarioId)}/changes/{Uri.EscapeDataString(id)}", null, ct);

    public Task<Scenario> MoveChangeAsync(MoveChangeRequest request, CancellationToken ct = default) =>
        SendAsync<Scenario>(HttpMethod.Post, $"v1/scenarios/{Uri.EscapeDataString(request.ScenarioId)}/changes/{Uri.EscapeDataString(request.Id)}:move", request, ct);

    /// <summary>The forecast with some changes made, which aren't saved.</summary>
    public Task<TryChangesResponse> TryChangesAsync(TryChangesRequest request, CancellationToken ct = default) =>
        SendAsync<TryChangesResponse>(HttpMethod.Post, "v1/scenarios:try", request, ct);

    /// <summary>Whether AI assistants can read, and who has agreed.</summary>
    public Task<AssistantAccess> GetAssistantAccessAsync(CancellationToken ct = default) =>
        SendAsync<AssistantAccess>(HttpMethod.Get, "v1/assistant", null, ct);

    public Task<AssistantAccess> AllowAssistantAsync(int days = 0, CancellationToken ct = default) =>
        SendAsync<AssistantAccess>(HttpMethod.Post, "v1/assistant:allow", new AllowAssistantRequest { Days = days }, ct);

    public Task<AssistantAccess> StopAssistantAsync(CancellationToken ct = default) =>
        SendAsync<AssistantAccess>(HttpMethod.Post, "v1/assistant:stop", new StopAssistantRequest(), ct);

    /// <summary>Who cleared Prospera or put something back, and what can still be put back.</summary>
    public Task<StartAgainStatus> GetStartAgainAsync(CancellationToken ct = default) =>
        SendAsync<StartAgainStatus>(HttpMethod.Get, "v1/start-again", null, ct);

    public Task<StartAgainStatus> StartAgainAsync(StartAgainRequest request, CancellationToken ct = default) =>
        SendAsync<StartAgainStatus>(HttpMethod.Post, "v1/start-again", request, ct);

    public Task<StartAgainStatus> PutBackAsync(PutBackRequest request, CancellationToken ct = default) =>
        SendAsync<StartAgainStatus>(HttpMethod.Post, $"v1/start-again/{Uri.EscapeDataString(request.Id)}:putBack", request, ct);

    /// <summary>What assistants asked for lately, newest first.</summary>
    public Task<ListAssistantCallsResponse> ListAssistantCallsAsync(string pageToken = "", CancellationToken ct = default) =>
        SendAsync<ListAssistantCallsResponse>(HttpMethod.Get, $"v1/assistant/calls{Query(("page_token", pageToken))}", null, ct);

    /// <summary>Writes an assistant's call down, and asks whether its answer may be given.</summary>
    public Task<RecordAssistantCallResponse> RecordAssistantCallAsync(RecordAssistantCallRequest request, CancellationToken ct = default) =>
        SendAsync<RecordAssistantCallResponse>(HttpMethod.Post, "v1/assistant/calls", request, ct);

    public Task<CompareScenariosResponse> CompareScenariosAsync(CompareScenariosRequest request, CancellationToken ct = default) =>
        SendAsync<CompareScenariosResponse>(HttpMethod.Post, "v1/scenarios:compare", request, ct);

    /// <summary>A query string of the parameters that have a value; empty when none has.</summary>
    private static string Query(params IEnumerable<(string Name, string Value)> parameters)
    {
        var given = parameters.Where(p => p.Value.Length > 0).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value)}").ToList();
        return given.Count == 0 ? "" : $"?{string.Join('&', given)}";
    }

    /// <summary>A date as the query parameters the REST route reads it from; none when there is no date.</summary>
    private static IEnumerable<(string Name, string Value)> Day(string name, Google.Type.Date? date) =>
        date is null ? [] : [($"{name}.year", Number(date.Year)), ($"{name}.month", Number(date.Month)), ($"{name}.day", Number(date.Day))];

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// How long an answer may take. Large bank files take longest: giving up on one would leave nobody knowing whether it was saved.
    /// </summary>
    internal static TimeSpan LimitOf(string url) => url.StartsWith("v1/imports", StringComparison.Ordinal) ? Longest : TimeSpan.FromSeconds(100);

    /// <summary>The most any answer may take.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, IMessage? body, CancellationToken ct, (string Name, string Value)? header = null) where T : IMessage, new()
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(JsonFormatter.Default.Format(body), Encoding.UTF8, "application/json");
        }

        if (header is var (name, value)) request.Headers.Add(name, value);
        if (OnlyRemembered) request.Headers.Add(HouseholdMemory.OnlyRemembered, "true");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(LimitOf(url));
        using var response = await http.SendAsync(request, limit.Token);
        var text = await response.Content.ReadAsStringAsync(limit.Token);
        if (response.Headers.TryGetValues(AssistantAgreements.SeenHeader, out var seen)) note?.Seen.UnionWith(seen);
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized: throw new ApiUnauthorizedException();
            case HttpStatusCode.Forbidden: throw new ApiForbiddenException();
            case HttpStatusCode.NotFound: throw new ApiNotFoundException();
            case HttpStatusCode.ServiceUnavailable when request.Headers.Contains(HouseholdMemory.OnlyRemembered): throw new ApiNotReadyException();
            case HttpStatusCode.BadRequest or HttpStatusCode.Conflict: throw ToException(text);
        }

        response.EnsureSuccessStatusCode();
        HasWritten |= method != HttpMethod.Get;
        return Parser.Parse<T>(text.Length == 0 ? "{}" : text);
    }

    /// <summary>Reads google.rpc.Status JSON, pulling BadRequest field violations out of its details.</summary>
    private static Exception ToException(string json)
    {
        var fields = new Dictionary<string, string>();
        var message = "The request was invalid.";
        var code = (int)Google.Rpc.Code.InvalidArgument;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } msg) message = msg;
            if (doc.RootElement.TryGetProperty("code", out var c) && c.TryGetInt32(out var number)) code = number;
            if (doc.RootElement.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (!detail.TryGetProperty("fieldViolations", out var violations)) continue;
                    foreach (var v in violations.EnumerateArray())
                    {
                        var field = v.TryGetProperty("field", out var f) ? f.GetString() ?? "" : "";
                        fields[field] = v.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return (Google.Rpc.Code)code switch
        {
            Google.Rpc.Code.FailedPrecondition => new ApiPreconditionException(message),
            Google.Rpc.Code.Aborted => new ApiStaleException(message),
            _ => new ApiValidationException(message, fields),
        };
    }
}
