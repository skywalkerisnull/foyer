using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// A household of two who both sign in, on a database of its own, on Friday 25 December 2026. What an assistant must never be told
/// is planted in it with texts and amounts that are nowhere else (<see cref="Planted"/>).
/// </summary>
internal sealed class AssistantScene : IAsyncDisposable
{
    public static readonly DateOnly Today = new(2026, 12, 25);

    /// <summary>In descriptions, notes, match_text, the last four digits, the institution, pay before tax and what goes to super before tax.</summary>
    public static readonly IReadOnlyList<string> Planted = ["ZQDESCRIPTION", "ZQNOTE", "ZQMATCH", "7391", "ZQBANK", "13579100", "135,791", "43700", "437.00"];

    public required ProsperaFactory Host { get; init; }
    public required Household Home { get; init; }
    public required string AlexSubject { get; init; }
    public required string SamSubject { get; init; }
    public required HttpClient Sam { get; init; }
    public Account Everyday { get; private set; } = null!;
    public Account Loan { get; private set; } = null!;
    public RecurringItem Pay { get; private set; } = null!;
    public RecurringItem Power { get; private set; } = null!;
    public Envelope Groceries { get; private set; } = null!;
    public Scenario Rates { get; private set; } = null!;
    public Scenario Raise { get; private set; } = null!;

    /// <summary>Two people, no figures.</summary>
    public static async Task<AssistantScene> EmptyAsync(ProsperaFixture fixture)
    {
        var host = fixture.OnNewDatabase(Today);
        var (alex, sam) = (ProsperaFixture.NewSubject(), ProsperaFixture.NewSubject("sam"));
        var home = await Household.CreateAsync(fixture, host, alex);
        var samClient = await fixture.ApiClientAsync(host, ProsperaRoles.Member, sam);
        await samClient.CallAsync<Person>(HttpMethod.Post, "/v1/me:link", new LinkMeRequest { PersonId = home.Sam.Id });
        return new() { Host = host, Home = home, AlexSubject = alex, SamSubject = sam, Sam = samClient };
    }

    public static async Task<AssistantScene> CreateAsync(ProsperaFixture fixture)
    {
        var scene = await EmptyAsync(fixture);
        await scene.FillAsync();
        return scene;
    }

    public async ValueTask DisposeAsync()
    {
        Sam.Dispose();
        Home.Dispose();
        await Host.DisposeAsync();
    }

    public Task<AssistantAccess> AllowAsync(HttpClient who) => who.CallAsync<AssistantAccess>(HttpMethod.Post, "/v1/assistant:allow", new AllowAssistantRequest());

    public async Task BothAllowAsync()
    {
        await AllowAsync(Home.Client);
        await AllowAsync(Sam);
    }

    /// <summary>The header that only a tool of this process can send.</summary>
    public string Secret => SecretOf(Host.Services);

    public static string SecretOf(IServiceProvider services)
    {
        using var request = new HttpRequestMessage();
        services.GetRequiredService<AssistantLoopback>().Sign(request);
        return request.Headers.GetValues(AssistantLoopback.Header).Single();
    }

    /// <summary>A plain client with an assistant's token, and with the header when there is one.</summary>
    public async Task<HttpClient> AssistantAsync(ProsperaFixture fixture, string? secret = null)
    {
        var client = Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await fixture.AssistantTokenAsync(AlexSubject));
        if (secret is not null) client.DefaultRequestHeaders.Add(AssistantLoopback.Header, secret);
        return client;
    }

    /// <summary>A real MCP client, connected as this person's assistant.</summary>
    public async Task<McpClient> ConnectAsync(ProsperaFixture fixture, string? subject = null)
    {
        var client = Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await fixture.AssistantTokenAsync(subject ?? AlexSubject));
        return await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, client, ownsHttpClient: true),
            cancellationToken: TestContext.Current.CancellationToken);
    }

    /// <summary>Every tool with arguments it answers to.</summary>
    public IReadOnlyList<(string Tool, Dictionary<string, object?> Arguments)> Calls =>
    [
        ("get_overview", []),
        ("get_budget", new() { ["view"] = "month" }),
        ("list_bills", new() { ["from"] = "2026-12-01", ["to"] = "2027-02-28" }),
        ("list_goals", []),
        ("list_accounts", []),
        ("get_net_worth", []),
        ("get_spending", new() { ["from"] = "2026-12-01", ["to"] = "2026-12-31" }),
        ("get_forecast", new() { ["years"] = 5 }),
        ("list_what_ifs", []),
        ("compare_what_ifs", new() { ["ids"] = new[] { Rates.Id }, ["years"] = 5 }),
        ("try_what_if", new() { ["years"] = 5, ["changes"] = new object[] { new { kind = "set_repayment", account_id = Loan.Id, from = "2027-02-01", amount_cents = 260_000 } } }),
    ];

    public static async Task<(bool Refused, string Text)> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);
        return (result.IsError == true, string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    private async Task FillAsync()
    {
        var spending = await Home.AddCategoryAsync();
        var income = await Home.AddCategoryAsync(CategoryKind.Income);
        var everyday = Home.NewAccount(opening: 1_000_000);
        (everyday.Name, everyday.Institution, everyday.LastFour) = ("Everyday", "ZQBANK", "7391");
        Everyday = await Home.AddAsync(everyday);
        var loan = Home.NewJointAccount(AccountKind.Mortgage, -40_000_000);
        (loan.Name, loan.Institution, loan.Source) = ("Home loan", "ZQBANK", BalanceSource.Transactions);
        Loan = await Home.AddAsync(loan);
        var super = Home.NewAccount(AccountKind.Super);
        (super.Name, super.Source) = ("Super", BalanceSource.Values);
        var fund = await Home.AddAsync(super);
        await Home.RecordAsync(fund, Day(2026, 6, 30), 9_000_000);
        await Home.PutAsync<AccountTerms>($"/v1/accounts/{Loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, TermEnds = Day(2050, 6, 30), RepaymentType = RepaymentType.PrincipalAndInterest,
                RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 5), PaidFromAccountId = Everyday.Id,
            },
        });
        Pay = await Home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Alex's pay", Kind = RecurringKind.Income, AccountId = Everyday.Id, PersonId = Home.Alex.Id, CategoryId = income.Id, AmountCents = 360_000, Frequency = Frequency.Fortnightly,
            FirstDue = Day(2026, 12, 4), MatchText = "ZQMATCH PAY",
        });
        await Home.PutAsync<PayDetail>($"/v1/recurring/{Pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 13_579_100, SacrificePerPayCents = 43_700, SuperAccountId = fund.Id });
        Power = await Home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Power\u202e bill", Kind = RecurringKind.Bill, AccountId = Everyday.Id, CategoryId = spending.Id, AmountCents = -12_000, Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, 10), MatchText = "ZQMATCH POWER",
        });
        await Home.SpendAsync(Everyday, Day(2026, 12, 20), -8_123, "ZQDESCRIPTION shop", spending.Id);
        await Home.SpendAsync(Everyday, Day(2026, 12, 21), -999, "ZQDESCRIPTION unsorted");
        var budget = (await Home.GetAsync<ListBudgetsResponse>("/v1/budgets")).Budgets.Single(b => b.PersonId == Home.Alex.Id);
        Groceries = await Home.PostAsync<Envelope>($"/v1/budgets/{budget.Id}/envelopes", new CreateEnvelopeRequest
        {
            BudgetId = budget.Id, Name = "Groceries", Kind = EnvelopeKind.Spending, WeeklyCents = 20_000, StartWeek = Day(2026, 12, 21), CategoryIds = { spending.Id },
        });
        await Home.PostAsync<EnvelopeMove>($"/v1/budgets/{budget.Id}/moves", new MoveMoneyRequest { BudgetId = budget.Id, ToEnvelopeId = Groceries.Id, AmountCents = 1_000, Date = Day(2026, 12, 25), Note = "ZQNOTE move" });
        await Home.PostAsync<Goal>("/v1/goals", new CreateGoalRequest { Name = "Holiday", AccountId = Everyday.Id, TargetCents = 1_500_000, TargetDate = Day(2027, 12, 31) });
        Rates = await AddAsync("Rates rise", new() { ShiftRates = new() { Scope = RateScope.VariableLoans, From = Day(2027, 2, 1), DeltaBp = 100 } });
        Raise = await AddAsync("A raise", new() { ChangePay = new() { PayId = Pay.Id, From = Day(2027, 2, 1), PercentBp = 10_100 } });

        async Task<Scenario> AddAsync(string name, ScenarioChange change)
        {
            var scenario = await Home.PostAsync<Scenario>("/v1/scenarios", new CreateScenarioRequest { Name = name, Note = "ZQNOTE scenario" });
            return await Home.PostAsync<Scenario>($"/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { Change = change });
        }
    }
}
