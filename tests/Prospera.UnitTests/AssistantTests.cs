using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Prospera.Contracts.V1;
using Prospera.Server.Mcp;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public class AssistantTests
{
    [Fact]
    public void A_name_goes_out_on_one_line_without_hidden_characters_and_is_cut()
    {
        Assert.Equal("Rent and power", Said.Name("Rent\u200b and\u202e\n power\0"));
        Assert.Equal(new string('a', 100), Said.Name(new string('a', 101)));
        // A character of two halves is never cut in two.
        Assert.Equal(new string('a', 99), Said.Name(new string('a', 99) + "\U0001F697"));
        Assert.Equal(new string('a', 98) + "\U0001F697", Said.Name(new string('a', 98) + "\U0001F697z"));
    }

    [Theory]
    [InlineData(0, "$0.00")]
    [InlineData(123_450, "$1,234.50")]
    [InlineData(-4_505, "-$45.05")]
    public void Money_is_plain_text_and_cents(long cents, string text) => Assert.Equal(new Money(text, cents), Said.Money(cents));

    [Fact]
    public void Percentages_and_kinds_are_words()
    {
        Assert.Equal(("6.25%", "33.33%", "-0.5%"), (Said.Percent(625), Said.Percent(3_333), Said.Percent(-50)));
        Assert.Equal("loan not cleared", Said.Words(Prospera.Contracts.V1.ForecastWarningKind.LoanNotCleared));
    }

    /// <summary>Foyer asks before it runs the tool (its ADR-0006), in these words.</summary>
    [Theory]
    [InlineData(0, "No payment already here matches.")]
    [InlineData(1, "1 payment already here matches. Adding the rule changes none.")]
    [InlineData(12, "12 payments already here match. Adding the rule changes none.")]
    public async Task Before_a_rule_is_added_its_person_is_told_how_many_payments_it_matches(int matches, string expected)
    {
        var asks = typeof(CategoryTools).GetMethod(nameof(CategoryTools.AddRuleAsync))!.GetCustomAttribute<Foyer.AsksFirstAttribute>();
        Assert.Equal(nameof(CategoryTools.SaysAddRuleAsync), asks?.Says);
        using var api = new Api(matches);

        var says = await api.Tools.SaysAddRuleAsync(Arguments("corner \u201cshop\u201d\n", Api.Category), TestContext.Current.CancellationToken);

        Assert.StartsWith($"Add a rule: new payments with \u201ccorner 'shop'\u201d in their description go to \u201cGroceries\u201d in \u201cFood\u201d. {expected}", says, StringComparison.Ordinal);
        Assert.Equal(["GET /prospera/v1/categories", "POST /prospera/v1/rules:count"], api.Asked);
    }

    [Fact]
    public async Task Nothing_is_asked_about_a_category_that_is_not_there()
    {
        using var api = new Api(1);
        await Assert.ThrowsAsync<Foyer.ApiNotFoundException>(() => api.Tools.SaysAddRuleAsync(Arguments("shop", Guid.NewGuid().ToString()), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<Foyer.ApiNotFoundException>(() => api.Tools.SaysAddRuleAsync(Arguments("shop", "../rules"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_change_record_says_which_assistant_did_it_and_for_whom()
    {
        var change = new Change { RecordType = "rule", Action = "created", Fields = { new ChangedField { Field = "text", NewValue = "SHOP" }, new ChangedField { Field = "assistant", NewValue = "Helper" } } };
        var said = ChangeText.Describe(change, new Dictionary<string, string>());
        Assert.Equal("added a rule, through the AI assistant Helper", said.Text);
        Assert.Equal("SHOP", Assert.Single(said.Lines).New);

        var renamed = new Change { RecordType = "category", Action = "changed", Fields = { new ChangedField { Field = "name", OldValue = "Pets", NewValue = "Dog" }, new ChangedField { Field = "assistant", NewValue = "Helper" } } };
        Assert.Equal("changed the name of a category from Pets to Dog, through the AI assistant Helper", ChangeText.Describe(renamed, new Dictionary<string, string>()).Text);

        // What someone agreed to is said as it was then.
        var allowed = new Change { RecordType = "assistant", Action = "allowed", Fields = { new ChangedField { Field = "until_date", NewValue = "2027-03-30" } } };
        Assert.DoesNotContain("categories", ChangeText.Describe(allowed, new Dictionary<string, string>()).Text, StringComparison.Ordinal);
        allowed.Fields.Add(new ChangedField { Field = "may_change", NewValue = "Categories and rules" });
        Assert.StartsWith("allowed AI assistants to read the household's figures, to add and rename categories, and to add rules until ", ChangeText.Describe(allowed, new Dictionary<string, string>()).Text, StringComparison.Ordinal);
    }

    private static Dictionary<string, JsonElement> Arguments(string text, string category) =>
        new() { ["text"] = JsonSerializer.SerializeToElement(text), ["category"] = JsonSerializer.SerializeToElement(category) };

    /// <summary>The API as far as a rule needs it.</summary>
    private sealed class Api : HttpMessageHandler
    {
        public const string Category = "0b9a1f6e-2f0f-4a52-9c39-6f3c1d1b7a01";
        private readonly HttpClient client;
        private readonly int matches;

        public Api(int matches)
        {
            this.matches = matches;
            client = new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://localhost/prospera/") };
            Tools = new(new ProsperaApiClient(client), new AssistantNote());
        }

        public CategoryTools Tools { get; }
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            var answer = request.RequestUri.AbsolutePath.EndsWith(":count", StringComparison.Ordinal)
                ? $$"""{"count":{{matches}}}""" : $$"""{"categories":[{"id":"{{Category}}","name":"Groceries","group":"Food","kind":"CATEGORY_KIND_SPENDING"}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) client.Dispose();
            base.Dispose(disposing);
        }
    }
}
