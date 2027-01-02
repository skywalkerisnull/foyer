using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>What a part puts round its pages is drawn on other threads while the page goes on. A request is for one thread, so each has its own.</summary>
public sealed class AroundTests
{
    private const string Key = "here";

    private sealed class Rounded : IModule, IHasAround
    {
        public ModuleInfo Info { get; } = new("rounded", "Rounded", "", "list", "#fff", [new("/rounded/one", "One", "list")], []);
        public Type? Above => typeof(Reads);
        public Type? Beside => typeof(Reads);
        public void AddServices(IServiceCollection services, IConfiguration configuration) { }
        public void Map(IEndpointRouteBuilder routes) { }
    }

    /// <summary>Everything a part's own might read, and a call to its API.</summary>
    private sealed class Reads : ComponentBase
    {
        private string said = "";

        [Inject] private IHttpContextAccessor Accessor { get; set; } = null!;
        [Inject] private HttpClient Api { get; set; } = null!;
        [Inject] private Seen Seen { get; set; } = null!;

        protected override async Task OnInitializedAsync()
        {
            var context = Accessor.HttpContext!;
            Seen.Add(context);
            said = Of(context);
            for (var i = 0; i < 20; i++) context.Items[new object()] = i;
            said += "|" + await Api.GetStringAsync("/v1/things");
            said += "|" + ReferenceEquals(Accessor.HttpContext, context) + "|" + Activity.Current?.TraceId;
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, said);
    }

    private sealed class Seen
    {
        private readonly List<HttpContext> all = [];
        public void Add(HttpContext context) { lock (all) all.Add(context); }
        public IReadOnlyList<HttpContext> All { get { lock (all) return [.. all]; } }
    }

    private static string Of(HttpContext c) => $"{CurrentHome.Id}|{c.User.FindFirst("sub")?.Value}|{c.Request.Path}|{c.Request.Query["week"]}|{c.Request.Cookies["theme"]}|{c.Items[Key]}|{c.Request.Headers.UserAgent}";

    /// <summary>Answers with whose token it was sent.</summary>
    private sealed class Echo : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.Headers.Authorization?.Parameter ?? "") });
    }

    /// <summary>The session, read as the cookie's own handler would: by whoever asks.</summary>
    private sealed class Session : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
        {
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new() { Name = "access_token", Value = "token-of-" + context.Request.Cookies["session"] }]);
            return Task.FromResult(AuthenticateResult.Success(new(context.User, properties, CookieAuthenticationDefaults.AuthenticationScheme)));
        }

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
    }

    /// <summary>None here is about being late, and on a busy machine one of thousands can take the usual second. So they're waited for longer, and one that's missing has failed.</summary>
    private static ServiceProvider Services() => new ServiceCollection().AddLogging().AddHttpContextAccessor().AddSingleton<Seen>().AddSingleton<IAuthenticationService, Session>()
        .AddSingleton(new ModuleSet([new Rounded()], new ConfigurationBuilder().Build())).AddSingleton<ISettings>(new Chosen().With(PartSettings.AnswerWait, "5000")).AddSingleton<Around>()
        .AddScoped(s => new HttpClient(new AccessTokenHandler(s.GetRequiredService<IHttpContextAccessor>()) { InnerHandler = new Echo() }) { BaseAddress = new("http://front") })
        .BuildServiceProvider();

    private static DefaultHttpContext Page(IServiceProvider services, int n)
    {
        var page = new DefaultHttpContext { RequestServices = services, User = new(new ClaimsIdentity([new("sub", "alex")], "test")) };
        (page.Request.Method, page.Request.Path, page.Request.QueryString) = ("GET", "/rounded/one", new($"?week={n}"));
        (page.Request.Headers.Cookie, page.Request.Headers.UserAgent) = ("theme=dark; session=alex", "tests");
        page.Items[Key] = "item" + n;
        return page;
    }

    [Fact]
    public async Task Each_has_a_request_of_its_own_that_says_what_the_pages_does()
    {
        using var services = Services();
        using var home = CurrentHome.Be(Guid.NewGuid());
        var (accessor, page) = (services.GetRequiredService<IHttpContextAccessor>(), Page(services, 7));
        accessor.HttpContext = page;
        using var activity = new Activity("page").Start();
        var (_, above, beside) = await services.GetRequiredService<Around>().OfAsync("rounded", page, TestContext.Current.CancellationToken);
        var said = Of(page) + "|token-of-alex|True|" + activity.TraceId;
        Assert.Equal((said, said), (WebUtility.HtmlDecode(above?.Value), WebUtility.HtmlDecode(beside?.Value)));
        // The page still has its own, with nothing of theirs on it.
        Assert.Same(page, accessor.HttpContext);
        Assert.Equal([Key], page.Items.Keys);
        var theirs = services.GetRequiredService<Seen>().All;
        Assert.Equal(3, theirs.Append(page).Distinct().Count());
    }

    /// <summary>A page that's shown again with a form has read it, and there's no reading it twice. What a file holds is a stream, which is for one.</summary>
    [Fact]
    public async Task A_form_is_handed_on_as_it_was_read_without_its_files()
    {
        using var services = Services();
        using var home = CurrentHome.Be(Guid.NewGuid());
        var (page, ct) = (Page(services, 7), TestContext.Current.CancellationToken);
        using var sent = new MultipartFormDataContent { { new StringContent("2"), "child" }, { new StringContent("a file's words"), "file", "a.txt" } };
        (page.Request.Method, page.Request.ContentType) = ("POST", sent.Headers.ContentType!.ToString());
        page.Request.Body = await sent.ReadAsStreamAsync(ct);
        var form = await page.Request.ReadFormAsync(ct);
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = page;
        await services.GetRequiredService<Around>().OfAsync("rounded", page, ct);
        var theirs = services.GetRequiredService<Seen>().All;
        Assert.Equal(2, theirs.Count);
        foreach (var its in theirs)
        {
            Assert.Equal("2", (await its.Request.ReadFormAsync(ct))["child"]);
            Assert.Empty(its.Request.Form.Files);
        }

        using var file = new StreamReader(form.Files.Single().OpenReadStream());
        Assert.Equal("a file's words", await file.ReadToEndAsync(ct));
    }

    /// <summary>Many pages, each reading its own request while both are drawn: none may fail, the page's own thread least of all.</summary>
    [Fact]
    public async Task Nothing_fails_while_the_page_reads_too()
    {
        using var services = Services();
        var around = services.GetRequiredService<Around>();
        var ct = TestContext.Current.CancellationToken;
        await Parallel.ForAsync(0, 4000, ct, async (n, ct) =>
        {
            using var home = CurrentHome.Be(Guid.NewGuid());
            var page = Page(services, n);
            services.GetRequiredService<IHttpContextAccessor>().HttpContext = page;
            var drawing = around.OfAsync("rounded", page, ct);
            var said = Of(page);
            for (var i = 0; i < 20; i++) page.Items[new object()] = i;
            var (_, above, beside) = await drawing;
            Assert.Equal((said + "|token-of-alex|True|", said + "|token-of-alex|True|"), (WebUtility.HtmlDecode(above?.Value), WebUtility.HtmlDecode(beside?.Value)));
        });
    }
}
