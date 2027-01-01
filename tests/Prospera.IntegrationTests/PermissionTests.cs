using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Auth;
using Prospera.Server.Web;

namespace Prospera.IntegrationTests;

/// <summary><c>prospera.change</c> (ADR-0007): every method that changes a record needs it, and so do its page and form. Looking doesn't.</summary>
[Collection(ArrangementCollection.Name)]
public class PermissionTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>These change nothing, or only what is the person's own: who they are, and what they say about assistants.</summary>
    private const string Free = """
        CheckLoanInterest CountRuleMatches GetAccount GetAccountTerms GetAssistantAccess GetAssumptions GetBudgetPeriod GetCardPayment GetEnvelope GetFlow GetHolding GetHoldingHistory GetImport GetImportPlan GetImportPreview
        GetMe GetMoneyInOut GetNetWorth GetNetWorthHistory GetNotedTerms GetPaidRate GetPayDetail GetPaymentAnswer GetPersonTax GetReconciliation GetRentalDetail GetSafeToSpend GetScenario GetShareReport GetSharing GetStartAgain GetTransaction GetUnlinkedPayments GetWeekStart PreviewWeekStart
        ListAccountShortfalls ListAccounts ListAssistantCalls ListBudgetLines ListBudgets ListCardPayments ListCategories ListChanges ListEntries ListEnvelopes ListForecastEvents ListGoalProgress
        ListGoals ListHoldings ListImports ListJoinedPayments ListLearntTransfers ListStraightThrough ListMissingSides ListMoves ListNotedTerms ListOccurrences ListOtherHalves ListPaidRates ListPeople ListPrices ListReconcileAccounts ListRecurringItems
        ListRecurringSuggestions ListRules ListScenarios ListSecurities ListShareReports ListTaxTables ListTransactions ListTransferSuggestions ListTransfers ListValues ListAlikeTransactions ListLinkedLots PreviewBudgetAccount SuggestBudgetAccounts
        SuggestEnvelopes
        RunForecast PreviewSharing CheckPrices CompareScenarios TryChanges Search
        ListFeedProviders ListBankFeeds GetBankFeedAccount ListPendingPayments
        ListCalendarCategories SetCalendarCategories
        LinkMe AllowAssistant StopAssistant RecordAssistantCall
        """;

    private const string Changes = """
        CreateBankFeed SetBankFeedKey PauseBankFeed FetchBankFeed DeleteBankFeed MatchBankFeedAccount AnswerBankFeedSigns RestartBankFeedAccount BringBackLeftOut SeparateBankFeedPayment
        ConfirmShareReport DiscardShareReport ChangeWeekStart SetMovementWords SetShareReportAccount StartShareReport UndoShareReport
        PrepareImports PutBack SetBankCategories StartAgain UndoImports AddChange AddToReconciliation ApplyRules ArchiveCategory ArchiveEnvelope CategoriseTransactions ClearOccurrence ClearPayDetail ClearRentalDetail CloseAccount ConfirmImport CopyScenario
        CreateAccount CreateCategory CreateEntry CreateEnvelope CreateGoal CreateLoan CreatePerson CreateRecurringItem CreateRule CreateScenario CreateTransaction DeleteAccount DeleteCategory
        DeleteEntry DeleteGoal DeleteMove DeletePerson DeletePrice DeleteRecurringItem DeleteRule DeleteScenario DeleteSecurity DeleteSplit DeleteTransaction DeleteValue DiscardImport
        DiscardReconciliation DismissNotedTerms DismissPaidRate DismissRecurringSuggestion EndRecurringItem FinishReconciliation LinkTransfer LinkUnambiguousTransfers LinkLearntTransfers UndoLinkedLot UndoNotedTerms UndoPaidRate UseNotedTerms UsePaidRate MarkTransferToAccount MatchOccurrence MoveChange MoveGoal
        MoveMoney MoveRule RecordPrice RecordPrices RecordSplit RecordValue RemoveChange RenamePerson ReopenAccount ResetAssumptions RestoreCategory RestoreEnvelope SetAccountTerms SetAssumptions
        SetBudgetAccount SetCsvMapping SetEnvelopeAmount SetFor SetImportAccount SetPayDetail SetPaymentAnswer SetPersonTax SetRentalDetail SetSharing SetStraightThrough SetUsualFor SettlePurchases SkipOccurrence SplitTransaction
        StartImport StartReconciliation TickTransactions UndoImport UndoReconciliation UndoSettling UnlinkPerson UnlinkTransfer UnsplitTransaction UpdateAccount UpdateBudget UpdateCategory
        UpdateChange UpdateEntry UpdateEnvelope UpdateGoal UpdateReconciliation UpdateRecurringItem UpdateRule UpdateScenario UpdateSecurity UpdateTransaction
        """;

    private static readonly string[] FreeForms =
    [
        "/prospera/accounts/group", "/prospera/choose/link", "/prospera/flow/period", "/prospera/flow/ways", "/prospera/forecast/people", "/prospera/forecast/range", "/prospera/profile/assistant/allow", "/prospera/profile/assistant/stop", "/prospera/recurring/calendar/choose", "/prospera/search/show",
        "/prospera/transfers/tick-all",
    ];

    private static HashSet<string> Listed(string names) => [.. names.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    [Fact]
    public void Every_method_of_the_contract_is_said_to_change_records_or_not_and_needs_the_permission_if_it_does()
    {
        var (free, changes) = (Listed(Free), Listed(Changes));
        Assert.Empty(free.Intersect(changes));
        var methods = typeof(Person).Assembly.GetTypes()
            .Select(t => t.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)).OfType<Google.Protobuf.Reflection.ServiceDescriptor>()
            .SelectMany(s => s.Methods).Select(m => m.Name).ToList();
        Assert.True(methods.Count > 100);
        Assert.Equal(methods.Order(), free.Concat(changes).Order());

        var needing = typeof(ProsperaModule).Assembly.GetTypes().Where(t => t.Name.EndsWith("GrpcService", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<AuthorizeAttribute>().Any(a => a.Policy == ProsperaPolicies.Change)).Select(m => m.Name);
        Assert.Equal(changes.Order(), needing.Order());
    }

    [Fact]
    public async Task Every_form_needs_it_but_those_that_only_ask_or_are_the_persons_own()
    {
        await using var foyer = await StartAsync(split: false);
        var forms = foyer.Front.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<FormPageMetadata>() is not null && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") == true).ToList();

        Assert.True(forms.Count > 100);
        Assert.Contains("/prospera/bank-feeds/accounts/{id:guid}/take-balance", forms.Select(e => e.RoutePattern.RawText));
        Assert.Equal(FreeForms, forms.Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().All(a => a.Policy != ProsperaPolicies.Change)).Select(e => e.RoutePattern.RawText).Distinct().Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_adult_without_it_can_look_and_is_offered_and_allowed_no_change(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        var alex = await parent.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" });
        var sam = await parent.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" });
        using var home = new Household { Client = parent, Alex = alex, Sam = sam };
        await home.SpendAsync(await home.AddAsync(), Household.Day(2026, 12, 1), -12_00);
        var loan = await NotedTermsTests.AddLoanAsync(home);
        await NotedTermsTests.ImportAsync(home, loan);

        using var page = await foyer.SignInAsync("sam");
        using var chosen = await page.SendAsync(Pages.FormRequest(await page.ReadPageAsync("/prospera/choose"), "/prospera/choose/link", ("person_id", sam.Id)), Ct);
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        Assert.Contains("/prospera/people/add", await page.ReadPageAsync("/prospera/people"), StringComparison.Ordinal);
        var before = Forms(await page.ReadPageAsync("/prospera/people/add"));
        Assert.Contains("/prospera/people/add", before);
        var token = System.Text.RegularExpressions.Regex.Match(await page.ReadPageAsync("/prospera/people/add"), "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value;
        // From whoever has the token, and whoever is in the browser.
        (await parent.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        var everyone = (await parent.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().Select(p => p.GetProperty("id").GetString()).ToList();
        Assert.Equal(2, everyone.Count);
        foreach (var id in everyone)
        {
            (await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { [ProsperaPolicies.Change] = false } }, Ct)).EnsureSuccessStatusCode();
        }

        await Arrangement.SettleAsync();

        foreach (var address in (string[])["/prospera/overview", "/prospera/week", "/prospera/accounts", "/prospera/transactions", "/prospera/recurring", "/prospera/goals", "/prospera/people", "/prospera/categories"])
        {
            var html = await page.ReadPageAsync(address);
            Assert.DoesNotContain(Forms(html), f => f.StartsWith("/prospera/", StringComparison.Ordinal) && !FreeForms.Contains(f));
            Assert.DoesNotContain("/add\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("/prospera/import", html, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("has no category", await page.GetStringAsync("/", Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await parent.GetAsync("/prospera/v1/accounts", Ct)).StatusCode);

        // Refused whatever was on the page they still have open.
        using var opened = await page.GetAsync("/prospera/people/add", Ct);
        Assert.False(opened.IsSuccessStatusCode);
        using var posted = await page.PostAsync("/prospera/people/add", new FormUrlEncodedContent([new("display_name", "Robin"), new("__RequestVerificationToken", token)]), Ct);
        Assert.False(posted.IsSuccessStatusCode);
        // Correcting an account by its bank's balance is refused in the same way, before anybody looks for the account.
        using var taken = await page.PostAsync($"/prospera/bank-feeds/accounts/{Guid.NewGuid()}/take-balance",
            new FormUrlEncodedContent([new("version", "1"), new("bank_cents", "1"), new("here_cents", "2"), new("__RequestVerificationToken", token)]), Ct);
        Assert.Equal(posted.StatusCode, taken.StatusCode);
        using var called = await parent.PostAsJsonAsync("/prospera/v1/people", new { displayName = "Robin" }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, called.StatusCode);
        Assert.DoesNotContain("Robin", await parent.GetStringAsync("/prospera/v1/people", Ct), StringComparison.Ordinal);
        // What the bank says of a loan's rate can be read, but is offered only to who may use it.
        var noted = await home.GetAsync<NotedTerms>($"/prospera/v1/accounts/{loan.Id}/notedTerms");
        Assert.Equal(NotedTermsState.Offered, noted.State);
        Assert.DoesNotContain("bank-notes", await page.ReadPageAsync($"/prospera/accounts/{loan.Id}"), StringComparison.Ordinal);
        foreach (var act in (string[])["use", "undo", "dismiss"])
        {
            using var refused = await parent.PostAsJsonAsync($"/prospera/v1/accounts/{loan.Id}/notedTerms:{act}", new { offer = noted.Offer }, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        // Asking isn't changing.
        using var searched = await parent.PostAsJsonAsync("/prospera/v1/search", new { text = "Sam" }, Ct);
        Assert.Equal(HttpStatusCode.OK, searched.StatusCode);
    }

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], s => s.OpenProsperaToAdults());

    /// <summary>Where the page's forms post to.</summary>
    private static List<string> Forms(string html) =>
        [.. System.Text.RegularExpressions.Regex.Matches(html, "<form[^>]*method=\"post\"[^>]*>").Select(f => System.Text.RegularExpressions.Regex.Match(f.Value, "action=\"([^\"?]*)").Groups[1].Value)];
}
