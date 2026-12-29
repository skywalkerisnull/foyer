using System.Net;
using System.Text;
using Foyer;
using Google.Protobuf;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Pages;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.UnitTests;

/// <summary>Where a person says whether a payment will happen again. The pages are drawn whole, from an API that is only what it answers. With PROSPERA_LOOK naming a folder, each is left there to look at.</summary>
public sealed class AnswerPagesTests
{
    private static readonly string Everyday = Guid.NewGuid().ToString(), Savings = Guid.NewGuid().ToString(), Alex = Guid.NewGuid().ToString(), Fuel = Guid.NewGuid().ToString();
    private static readonly Transaction Service = new()
    {
        Id = Guid.NewGuid().ToString(), AccountId = Everyday, Date = Day(2026, 12, 1), AmountCents = -900_00, Description = "Any Motors", CategoryId = Fuel, Version = 5, Imported = true,
    };

    private static Google.Type.Date Day(int year, int month, int day) => new() { Year = year, Month = month, Day = day };

    private static async Task<string> DrawAsync<T>(string path, string look, RunForecastResponse? run = null, Transaction? row = null, PaymentAnswer? answer = null, bool mayChange = true, bool isClosed = false, string cookie = "") where T : IComponent
    {
        var closed = isClosed ? Day(2026, 12, 20) : null;
        using var api = new Answers(new()
        {
            ["accounts"] = new ListAccountsResponse { Accounts = { new Account { Id = Everyday, Name = "Everyday", Kind = AccountKind.Transaction, ClosedOn = closed }, new Account { Id = Savings, Name = "Rainy day", Kind = AccountKind.Savings } } },
            ["people"] = new ListPeopleResponse { People = { new Person { Id = Alex, DisplayName = "Alex" } } },
            ["categories"] = new ListCategoriesResponse { Categories = { new Category { Id = Fuel, Name = "Car", Kind = CategoryKind.Spending } } },
            ["budgets"] = new ListBudgetsResponse(),
            ["changes"] = new ListChangesResponse(),
            ["forecast:run"] = run ?? new(),
            ["forecast/taxTables"] = new ListTaxTablesResponse(),
            [$"transactions/{row?.Id}"] = row ?? new(),
            [$"transactions/{row?.Id}/answer"] = answer ?? new() { Kind = PaymentAnswerKind.None },
        });
        using var http = new HttpClient(api) { BaseAddress = new("http://localhost/") };
        var context = new DefaultHttpContext { Request = { Path = path, Method = "GET" } };
        if (cookie.Length > 0) context.Request.Headers.Cookie = cookie;
        await using var services = new ServiceCollection().AddSingleton<ISettings>(new Chosen()).AddSingleton<HomeChoices>().AddSingleton(new PageState { MayChange = mayChange, Me = new() { Person = new() { Id = Alex, DisplayName = "Alex" } } }).AddSingleton(new ProsperaApiClient(http, new Chosen()))
            .AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = context }).AddSingleton<AntiforgeryStateProvider, Token>().AddSingleton<IZones, Zones>().AddSingleton(TimeProvider.System).AddSingleton<HouseholdClock>().AddSingleton<PersonClock>()
            .BuildServiceProvider();
        context.RequestServices = services;
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var parameters = row is null ? new Dictionary<string, object?>() : new() { ["Id"] = Guid.Parse(row.Id) };
        RenderFragment page = b =>
        {
            b.OpenComponent<CascadingValue<HttpContext>>(0);
            b.AddComponentParameter(1, "Value", context);
            b.AddComponentParameter(2, "ChildContent", (RenderFragment)(inner =>
            {
                inner.OpenComponent<T>(0);
                inner.AddMultipleAttributes(1, parameters!);
                inner.CloseComponent();
            }));
            b.CloseComponent();
        };
        var (html, icons) = await renderer.Dispatcher.InvokeAsync(async () => ((await renderer.RenderComponentAsync<Drawn>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Page"] = page }))).ToHtmlString(),
            (await renderer.RenderComponentAsync<IconSprite>()).ToHtmlString()));
        if (Environment.GetEnvironmentVariable("PROSPERA_LOOK") is { Length: > 0 } folder)
        {
            var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
            var css = new[] { "src/Foyer.Host/assets/css/foyer.css" }.Concat(new[] { "tokens", "app", "home", "accounts", "activity", "budget", "plan", "setup" }.Select(n => $"src/Modules/Prospera/assets/css/{n}.css"));
            await File.WriteAllTextAsync(Path.Combine(folder, look + ".html"), $"""
                <!DOCTYPE html><html lang="en-AU"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">{string.Concat(css.Select(c => $"<link rel=\"stylesheet\" href=\"file://{root}/{c}\">"))}</head>
                <body>{icons}<main class="prospera">{html}</main></body></html>
                """, TestContext.Current.CancellationToken);
        }

        return WebUtility.HtmlDecode(html);
    }

    [Fact]
    public async Task Each_that_was_left_out_can_be_said_to_happen_again()
    {
        var (car, moved) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        var run = new RunForecastResponse
        {
            Gaps =
            {
                new ForecastGap
                {
                    Kind = ForecastGapKind.OneOffSpendingLeftOut, Name = "Joint", AccountId = Everyday, Message = "2 payments, $24,900.00 in all, aren't repeated in the forecast. If one will come again, add it as a bill.",
                    OneOffs = { new ForecastOneOff { Date = Day(2026, 11, 3), Cents = 24_000_00, TransactionId = car }, new ForecastOneOff { Date = Day(2026, 12, 1), Cents = 900_00, Category = "Car", Unusual = true, TransactionId = Service.Id } },
                },
                new ForecastGap
                {
                    Kind = ForecastGapKind.OneOffTransferLeftOut, Name = "Rainy day", AccountId = Savings, Message = "$8,000.00 moved from Everyday to Rainy day, and nothing like it ever did before. The forecast doesn't repeat it.",
                    OneOffs = { new ForecastOneOff { Date = Day(2026, 11, 28), Cents = 8_000_00, TransactionId = moved } },
                },
            },
            Answered =
            {
                new ForecastAnswered { TransactionId = Guid.NewGuid().ToString(), Date = Day(2026, 10, 20), Cents = 1_300_00, Category = "Holidays", Kind = PaymentAnswerKind.OneOff, Version = 11 },
                new ForecastAnswered { TransactionId = moved, Date = Day(2026, 11, 9), Cents = 2_600_00, FromAccountId = Savings, ToAccountId = Everyday, Kind = PaymentAnswerKind.Again, Version = 12, WeeklyCents = 50_00, OtherAnswered = true },
            },
        };

        var html = await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details", run);

        foreach (var id in new[] { car, Service.Id, moved }) Assert.Contains($"action=\"/prospera/forecast/details/{id}/again\"", html);
        Assert.Contains("aria-label=\"Will happen again: $900.00 on 1 December 2026\"", html);
        Assert.DoesNotContain("aria-label=\"One-off", html);
        Assert.Matches("(?s)What was said.*?\\$1,300\\.00 on 20 October 2026, Holidays.*?One-off, so it isn't repeated.*?>Undo<.*?Rainy day to Everyday.*?Will happen again: \\$50 a week.*?value=\"12\".*?>Undo<", html);

        Assert.Contains("Taken back. The other side's answer now holds.", html);
        Assert.Contains("\"Taken back\"", html);

        // Someone who only looks has the words and no button.
        html = await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details-looking", run, mayChange: false);
        Assert.Contains("What was said", html);
        Assert.DoesNotContain("<form", html);
    }

    /// <summary>A payment that is split over two categories is left out in both, and the answer is about all of it.</summary>
    [Fact]
    public async Task A_split_payment_has_one_button()
    {
        var split = Guid.NewGuid().ToString();
        ForecastOneOff Part(string category, long cents) => new() { Date = Day(2026, 12, 1), Cents = cents, Category = category, Unusual = true, TransactionId = split };
        var run = new RunForecastResponse
        {
            Gaps =
            {
                new ForecastGap { Kind = ForecastGapKind.OneOffSpendingLeftOut, Name = "Joint", OneOffs = { Part("Car", 900_00), Part("Holidays", 900_00) } },
                new ForecastGap { Kind = ForecastGapKind.OneOffSpendingLeftOut, Name = "Alex", OneOffs = { Part("Car", 900_00) } },
            },
        };

        var html = await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details-split", run);

        Assert.Equal(2, html.Split($"action=\"/prospera/forecast/details/{split}/again\"").Length);
        Assert.Equal(3, html.Split("Part of a payment that is above.").Length);
    }

    [Fact]
    public async Task A_transactions_panel_has_both_words_and_then_the_answer()
    {
        var path = $"/prospera/transactions/{Service.Id}";
        var html = await DrawAsync<TransactionDetails>(path, "transaction", row: Service);
        Assert.Matches($"(?s)In the forecast.*?action=\"{path}/answer/one-off\".*?>One-off<.*?action=\"{path}/answer/again\".*?>Will happen again<", html);

        html = await DrawAsync<TransactionDetails>(path, "transaction-answered", row: Service, answer: new() { Kind = PaymentAnswerKind.Again, Version = 77 });
        Assert.Matches($"(?s)In the forecast.*?<span>Will happen again</span>.*?action=\"{path}/answer/undo\".*?name=\"version\" value=\"77\".*?>Undo<", html);
        Assert.DoesNotContain(">One-off<", html);

        // A coffee needs no answer, and one on a closed account can have none.
        Assert.DoesNotContain("In the forecast", await DrawAsync<TransactionDetails>(path, "transaction-small", row: new(Service) { AmountCents = -4_50 }));
        Assert.DoesNotContain("In the forecast", await DrawAsync<TransactionDetails>(path, "transaction-closed", row: Service, isClosed: true));
        // One that was given is said there, without a way to change it. A transfer from there to an open account can be answered.
        html = await DrawAsync<TransactionDetails>(path, "transaction-closed-answered", row: Service, answer: new() { Kind = PaymentAnswerKind.OneOff, Version = 7 }, isClosed: true);
        Assert.Contains("<span>One-off</span>", html);
        Assert.DoesNotContain(">Undo<", html);
        Assert.Contains(">Will happen again<", await DrawAsync<TransactionDetails>(path, "transfer-closed", row: new(Service) { CategoryId = "", TransferAccountId = Savings, TransferTransactionId = Guid.NewGuid().ToString() }, isClosed: true));
    }

    /// <summary>The band, its words and its columns are there for whoever wants them, and the line always is. What is said of too few records is only said of that.</summary>
    [Fact]
    public async Task Money_at_hand_has_its_likely_range()
    {
        var html = await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand", Ahead(likely: true));

        Assert.Contains("In 12 months, likely $40,000 to $64,000: about eight times in ten, going by your own past.", html);
        Assert.Equal(2, html.Split("class=\"likely\"").Length - 1);
        Assert.Contains("Dec 2027: Money at hand $52,000; Likely $40,000 to $64,000", html);
        Assert.Contains("Likely, low", html);
        Assert.Matches("(?s)action=\"/prospera/forecast/range\".*?value=\"0\" aria-pressed=\"true\".*?Show the likely range", html);

        html = await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-off", Ahead(likely: true), cookie: "prospera.likely-range=0");
        Assert.Contains("Dec 2027: Money at hand $52,000<", html);
        Assert.DoesNotContain("likely $", html);
        Assert.DoesNotContain("Likely,", html);
        Assert.DoesNotContain("class=\"likely\"", html);
        Assert.Matches("(?s)value=\"1\" aria-pressed=\"false\"[^>]*>Show the likely range", html);

        const string Later = "The likely range comes after a year and a half of records.";
        Assert.DoesNotContain(Later, html);
        html = await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-short", Ahead(likely: false, isShort: true));
        Assert.Contains(Later, html);
        Assert.DoesNotContain("Show the likely range", html);
        Assert.DoesNotContain(Later, await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-none", Ahead(likely: false)));
        Assert.DoesNotContain("Money at hand", await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-person", Ahead(likely: false, isPerson: true)));

        static RunForecastResponse Ahead(bool likely, bool isShort = false, bool isPerson = false)
        {
            var run = new RunForecastResponse
            {
                Start = Day(2026, 12, 29), End = Day(2027, 12, 31), LowestCashCents = 52_000_00, LowestCashOn = Day(2027, 12, 31), LikelyAfterMoreRecords = isShort, Assumptions = new() { Years = 1 },
                Accounts = { new ForecastAccount { Id = Everyday, Name = "Everyday", Kind = AccountKind.Transaction }, new ForecastAccount { Id = Savings, Name = "Rainy day", Kind = AccountKind.Savings } },
            };
            for (var month = -1; month <= 12; month++)
            {
                var on = month < 0 ? new DateOnly(2026, 12, 29) : new DateOnly(2027, 1, 1).AddMonths(month).AddDays(-1);
                var (cents, half) = (60_000_00 - (Math.Max(month, 0) * 666_67) + (month == 12 ? 4 : 0), Math.Max(month, 0) * 1_000_00);
                run.Points.Add(new ForecastPoint { Date = Day(on.Year, on.Month, on.Day), BalancesCents = { 10_000_00, cents - 10_000_00 }, NetWorthCents = cents, AssetsCents = cents, MoneyInCents = 9_000_00, MoneyOutCents = 9_666_67 });
                var one = new ForecastAtHand { Date = Day(on.Year, on.Month, on.Day), Cents = cents };
                if (likely) (one.LowCents, one.HighCents) = (cents - half, cents + half);
                if (!isPerson) run.AtHand.Add(one);
            }

            return run;
        }
    }

    private sealed class Drawn : ComponentBase
    {
        [Parameter] public RenderFragment? Page { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) => builder.AddContent(0, Page);
    }

    private sealed class Token : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => new("token", "__RequestVerificationToken");
    }

    private sealed class Zones : IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);

        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    /// <summary>One message for each address.</summary>
    private sealed class Answers(Dictionary<string, IMessage> known) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var name = path[(path.IndexOf("v1/", StringComparison.Ordinal) + 3)..];
            return Task.FromResult(known.TryGetValue(name, out var message) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonFormatter.Default.Format(message), Encoding.UTF8, "application/json") }
                : throw new InvalidOperationException($"Nothing is known of {name}."));
        }
    }
}
