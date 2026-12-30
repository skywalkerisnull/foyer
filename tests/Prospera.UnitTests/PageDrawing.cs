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
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.UnitTests;

/// <summary>Draws a page whole, from an API that is only what it answers. With PROSPERA_LOOK naming a folder, each is left there to look at.</summary>
internal static class PageDrawing
{
    /// <summary>Whoever is looking.</summary>
    public static readonly string Person = Guid.NewGuid().ToString();

    /// <param name="path">The page's address, with its query.</param>
    /// <param name="look">What its file is called.</param>
    /// <param name="known">One message for each address of the API, without <c>v1/</c>.</param>
    /// <param name="parameters">What the address gives the page.</param>
    public static async Task<string> DrawAsync<T>(string path, string look, Dictionary<string, IMessage> known, Dictionary<string, object>? parameters = null, bool mayChange = true, string cookie = "", Chosen? settings = null, TimeProvider? clock = null) where T : IComponent
    {
        using var api = new Answers(known);
        using var http = new HttpClient(api) { BaseAddress = new("http://localhost/") };
        var (address, query) = path.Split('?') is [var before, var after] ? (before, "?" + after) : (path, "");
        var context = new DefaultHttpContext { Request = { Path = address, QueryString = new(query), Method = "GET" } };
        if (cookie.Length > 0) context.Request.Headers.Cookie = cookie;
        await using var services = new ServiceCollection().AddSingleton<ISettings>(settings ?? new Chosen()).AddSingleton<HomeChoices>().AddSingleton(new PageState { MayChange = mayChange, Me = new() { Person = new() { Id = Person, DisplayName = "Alex" } } }).AddSingleton(new ProsperaApiClient(http, new Chosen()))
            .AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = context }).AddSingleton<AntiforgeryStateProvider, Token>().AddSingleton<IZones, Zones>().AddSingleton(clock ?? TimeProvider.System).AddSingleton<HouseholdClock>().AddSingleton<PersonClock>()
            .AddSingleton<NavigationManager>(new Address(path)).AddSupplyValueFromQueryProvider()
            .BuildServiceProvider();
        context.RequestServices = services;
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        RenderFragment page = b =>
        {
            b.OpenComponent<CascadingValue<HttpContext>>(0);
            b.AddComponentParameter(1, "Value", context);
            b.AddComponentParameter(2, "ChildContent", (RenderFragment)(inner =>
            {
                inner.OpenComponent<T>(0);
                inner.AddMultipleAttributes(1, parameters ?? []);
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

    private sealed class Drawn : ComponentBase
    {
        [Parameter] public RenderFragment? Page { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) => builder.AddContent(0, Page);
    }

    /// <summary>Where the page is, for what it reads from its address.</summary>
    private sealed class Address : NavigationManager
    {
        public Address(string path) => Initialize("http://localhost/", "http://localhost" + path);
    }

    private sealed class Token : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => new("token", "__RequestVerificationToken");
    }

    internal sealed class Zones : IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);

        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    /// <summary>One message for each address.</summary>
    internal sealed class Answers(Dictionary<string, IMessage> known) : HttpMessageHandler
    {
        /// <summary>What was sent that isn't only asking.</summary>
        public List<string> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Get) Sent.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            var path = request.RequestUri!.AbsolutePath;
            var name = path[(path.IndexOf("v1/", StringComparison.Ordinal) + 3)..];
            return known.TryGetValue(name, out var message) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonFormatter.Default.Format(message), Encoding.UTF8, "application/json") }
                : throw new InvalidOperationException($"Nothing is known of {name}.");
        }
    }
}
