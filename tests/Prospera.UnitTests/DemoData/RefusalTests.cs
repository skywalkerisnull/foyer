using System.Net;
using System.Text;
using Prospera.DemoData;

namespace Prospera.UnitTests.DemoData;

/// <summary>Every reason not to write, each on its own, against a stand-in for the sign-in and the server that records what it is sent.</summary>
public class RefusalTests
{
    private const string Authority = "https://sign-in.example/prospera";
    private const string Server = "https://prospera.example";

    private readonly Site site = new();

    private static Options Load(params string[] more) =>
        Options.Parse(["load", "--as", "alex", "--today", "2026-12-25", "--server", Server, "--authority", Authority, .. more], TimeProvider.System);

    private async Task<string> RefusedAsync(Options options)
    {
        using var http = new HttpClient(site, disposeHandler: false) { BaseAddress = options.Server };
        var refusal = await Assert.ThrowsAsync<RefusedException>(() => DemoProgram.RunAsync(options, http, http, TextWriter.Null, TestContext.Current.CancellationToken));
        Assert.Equal(0, site.Writes);
        return refusal.Message;
    }

    [Fact]
    public async Task All_checks_pass_on_a_mock_sign_in_with_an_empty_server()
    {
        using var http = new HttpClient(site, disposeHandler: false) { BaseAddress = new Uri(Server) };
        var output = new StringWriter();

        var ready = await Preflight.CheckAsync(Load("--yes"), http, http, output, TestContext.Current.CancellationToken);

        Assert.Equal("Alex", ready.Me.DisplayName);
        Assert.Contains("Prospera at https://prospera.example, as Alex.", output.ToString());
        Assert.Equal(0, site.Writes);
    }

    [Fact]
    public async Task In_Foyer_a_stranger_finds_no_Prospera_and_Foyer_says_whether_the_token_is_taken()
    {
        site.StrangerAnswer = (HttpStatusCode.NotFound, "");
        site.Foyer = (HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized);
        using var http = new HttpClient(site, disposeHandler: false) { BaseAddress = new Uri(Server) };
        Assert.Equal("Alex", (await Preflight.CheckAsync(Load("--yes"), http, http, TextWriter.Null, TestContext.Current.CancellationToken)).Me.DisplayName);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized)] // a real sign-in: the token isn't taken
    [InlineData(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Unauthorized)] // it answers anybody, so it proves nothing
    [InlineData(HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.OK)] // something in front lets any token through
    [InlineData(HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    public async Task No_Prospera_for_a_stranger_proves_nothing_by_itself(HttpStatusCode stranger, HttpStatusCode nobody, HttpStatusCode nonsense)
    {
        site.StrangerAnswer = (HttpStatusCode.NotFound, "");
        site.Foyer = (stranger, nobody, nonsense);
        Assert.Contains("didn't accept", await RefusedAsync(Load("--yes")));
    }

    [Fact]
    public async Task A_server_elsewhere_needs_yes() => Assert.Contains("--yes", await RefusedAsync(Load()));

    [Theory]
    [InlineData("--server", "http://prospera.example")]
    [InlineData("--authority", "http://sign-in.example/prospera")]
    [InlineData("--server", "http://prospera")]
    public async Task Plain_http_is_only_for_this_machine(string option, string address)
    {
        Assert.Contains("https", await RefusedAsync(Load(option, address, "--yes")));
        Assert.Empty(site.Asked);
    }

    [Fact]
    public async Task Catching_up_needs_the_mock_sign_in_too_and_goes_by_the_servers_date()
    {
        site.TokenForAnyone = false;
        Assert.Contains("isn't the mock one", await RefusedAsync(Options.Parse(["catch-up", "--as", "alex", "--server", Server, "--authority", Authority, "--yes"], TimeProvider.System)));
        Assert.Contains("catch-up takes no --today", Assert.Throws<RefusedException>(() => Options.Parse(["catch-up", "--as", "alex", "--today", "2027-01-01"], TimeProvider.System)).Message);
    }

    [Fact]
    public async Task A_provider_that_refuses_an_unknown_client_is_real()
    {
        site.TokenForAnyone = false;
        Assert.Contains("isn't the mock one", await RefusedAsync(Load("--yes")));
        Assert.DoesNotContain(site.Asked, a => a.Contains("/prospera/v1/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_client_and_secret_are_made_up_each_time()
    {
        site.TokenForAnyone = false;
        await RefusedAsync(Load("--yes"));
        await RefusedAsync(Load("--yes"));

        Assert.Equal(2, site.TokenRequests.Distinct().Count());
        Assert.All(site.TokenRequests, r => Assert.DoesNotContain("client_id=alex", r));
    }

    [Theory]
    [InlineData("https://sign-in.example/other")]
    [InlineData("https://login.example/prospera")]
    public async Task The_issuer_must_be_the_address_given(string issuer)
    {
        site.Issuer = issuer;
        Assert.Contains("another issuer", await RefusedAsync(Load("--yes")));
        Assert.Empty(site.TokenRequests);
    }

    [Fact]
    public async Task The_token_address_must_be_the_sign_ins_own()
    {
        site.TokenEndpoint = "https://elsewhere.example/token";
        Assert.Contains("token address", await RefusedAsync(Load("--yes")));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.Redirect, "")]
    public async Task A_server_that_rejects_the_mock_token_may_hold_real_data(HttpStatusCode status, string body)
    {
        site.StrangerAnswer = (status, body);
        Assert.Contains("may hold real data", await RefusedAsync(Load("--yes")));
    }

    [Fact]
    public async Task A_page_that_answers_anything_is_not_prospera()
    {
        site.StrangerAnswer = (HttpStatusCode.OK, "<html>Welcome</html>");
        Assert.Contains("isn't Prospera's API", await RefusedAsync(Load("--yes")));
    }

    [Fact]
    public async Task The_sign_in_must_have_a_person()
    {
        site.Me = "{}";
        Assert.Contains("isn't linked to a person", await RefusedAsync(Load("--yes")));
    }

    [Fact]
    public async Task Any_account_at_all_stops_it()
    {
        site.Accounts = """{"accounts":[{"id":"a","name":"Closed long ago"}]}""";
        Assert.Contains("already has accounts", await RefusedAsync(Load("--yes")));
        Assert.Contains(site.Asked, a => a.EndsWith("/prospera/v1/accounts?include_closed=true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Three_people_are_too_many()
    {
        site.People = """{"people":[{"id":"1"},{"id":"2"},{"id":"3"}]}""";
        Assert.Contains("3 people", await RefusedAsync(Load("--yes")));
    }

    [Fact]
    public async Task The_history_cannot_end_after_the_servers_today() =>
        Assert.Contains("--today", await RefusedAsync(Load("--yes", "--today", "2026-12-26")));

    [Fact]
    public async Task Another_file_in_the_way_is_never_replaced()
    {
        var folder = Directory.CreateTempSubdirectory("prospera-demo-");
        var file = Path.Combine(folder.FullName, "joint-everyday-latest.csv");
        await File.WriteAllTextAsync(file, "mine", TestContext.Current.CancellationToken);

        Assert.Contains("already there", await RefusedAsync(Load("--yes", "--out", folder.FullName)));
        Assert.Equal("mine", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        folder.Delete(true);
    }

    [Theory]
    [InlineData]
    [InlineData("empty")]
    [InlineData("load")]
    [InlineData("load", "--as")]
    [InlineData("load", "--as", "alex", "--force")]
    [InlineData("load", "--as", "alex", "--today", "25/12/2026")]
    [InlineData("load", "--as", "alex", "--seed", "-1")]
    [InlineData("load", "--as", "alex", "--server", "prospera.example")]
    public void Options_that_make_no_sense_are_refused(params string[] args) =>
        Assert.Throws<RefusedException>(() => Options.Parse(args, TimeProvider.System));

    /// <summary>A mock provider and an empty Prospera, until a test makes one of its answers wrong.</summary>
    private sealed class Site : HttpMessageHandler
    {
        public bool TokenForAnyone { get; set; } = true;
        public string Issuer { get; set; } = Authority;
        public string TokenEndpoint { get; set; } = Authority + "/token";
        public (HttpStatusCode Status, string Body) StrangerAnswer { get; set; } = (HttpStatusCode.OK, """{"suggestedDisplayName":"x"}""");
        /// <summary>What Foyer's own list of people answers with, to the stranger's token, to none, and to one that's nonsense.</summary>
        public (HttpStatusCode Stranger, HttpStatusCode Nobody, HttpStatusCode Nonsense) Foyer { get; set; } = (HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound);
        public string Me { get; set; } = """{"person":{"id":"1","displayName":"Alex"}}""";
        public string Accounts { get; set; } = "{}";
        public string People { get; set; } = """{"people":[{"id":"1","displayName":"Alex"}]}""";
        public List<string> Asked { get; } = [];
        public List<string> TokenRequests { get; } = [];
        public int Writes { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.AbsoluteUri;
            Asked.Add(address);
            if (address.Contains("/prospera/v1/", StringComparison.Ordinal) && request.Method != HttpMethod.Get) Writes++;
            if (address.EndsWith("/token", StringComparison.Ordinal))
            {
                var form = await request.Content!.ReadAsStringAsync(cancellationToken);
                TokenRequests.Add(form);
                var isAlex = form.Contains("client_id=alex", StringComparison.Ordinal);
                return TokenForAnyone ? Answer(HttpStatusCode.OK, $$"""{"access_token":"{{(isAlex ? "alex" : "stranger")}}"}""") : Answer(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""");
            }

            var stranger = request.Headers.Authorization?.Parameter == "stranger";
            return request.RequestUri.AbsolutePath switch
            {
                "/prospera/.well-known/openid-configuration" => Answer(HttpStatusCode.OK, $$"""{"issuer":"{{Issuer}}","token_endpoint":"{{TokenEndpoint}}"}"""),
                "/v1/people" => Answer(stranger ? Foyer.Stranger : request.Headers.Authorization is null ? Foyer.Nobody : Foyer.Nonsense, "{}"),
                "/prospera/v1/me" => stranger ? Answer(StrangerAnswer.Status, StrangerAnswer.Body) : Answer(HttpStatusCode.OK, Me),
                "/prospera/v1/accounts" => Answer(HttpStatusCode.OK, Accounts),
                "/prospera/v1/people" => Answer(HttpStatusCode.OK, People),
                "/prospera/v1/net-worth" => Answer(HttpStatusCode.OK, """{"date":{"year":2026,"month":12,"day":25}}"""),
                "/prospera/v1/categories" => Answer(HttpStatusCode.OK, "{}"),
                _ => Answer(HttpStatusCode.NotFound, ""),
            };
        }

        private static HttpResponseMessage Answer(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
