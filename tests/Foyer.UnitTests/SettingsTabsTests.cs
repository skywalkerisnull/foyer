using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Components;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Chores;
using Google.Protobuf;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Contract = Foyer.Contracts.Home.V1.Setting;
using Kind = Foyer.Contracts.Home.V1.SettingKind;

namespace Foyer.UnitTests;

/// <summary>Settings' pages: which each thing is on, that it's on only one, and that every link to one finds it.</summary>
public sealed partial class SettingsTabsTests
{
    private static ModuleSet Modules() => new([new Alpha(), new Beta(), new ChoresPart()], new ConfigurationBuilder().Build());

    private sealed class NoToken : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => null;
    }

    private sealed class Here : IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.Utc;
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    private sealed class Moves : NavigationManager
    {
        public string? To { get; private set; }
        public Moves() => Initialize("http://foyer/", "http://foyer/settings");
        public void Goes(string path) => Uri = "http://foyer" + path;
        protected override void NavigateToCore(string uri, NavigationOptions options) => To = uri;
    }

    /// <summary>The API, as it answers in one household.</summary>
    private sealed class Api : HttpMessageHandler
    {
        public Dictionary<string, IMessage> Says { get; } = new()
        {
            ["/v1/people/me/settings"] = new ListYourSettingsResponse(), ["/v1/time-zone"] = new GetTimeZoneResponse(), ["/v1/settings"] = new ListSettingsResponse(), ["/v1/parts"] = new ListPartsResponse(),
            ["/v1/weather/place"] = new GetWeatherPlaceResponse(), ["/v1/running/settings"] = new ListRunningSettingsResponse(),
        };
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Asked.Add(path);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Says.TryGetValue(path, out var said) ? JsonFormatter.Default.Format(said) : "{}", Encoding.UTF8, "application/json") });
        }
    }

    private readonly Api api = new();
    private readonly Moves moves = new();

    private static Contract One(string part, string name, string group = "", string? chosen = null)
    {
        var one = new Contract { Id = $"{part}.{name}", Part = part, Title = name, Group = group, Kind = Kind.Number, Value = chosen ?? "4", UsualValue = "4", Most = 9, YoursToChange = true, ForEachPerson = true };
        if (chosen is not null) one.Chosen = chosen;
        return one;
    }

    private static YourSetting Own(string part, string name) => new() { Id = $"{part}.{name}", Part = part, Title = name, Kind = Kind.Number, Value = "4", Household = "4", Most = 9 };

    /// <summary>One app with few settings, one with many, and one that's off.</summary>
    private void Household()
    {
        api.Says["/v1/parts"] = new ListPartsResponse { Parts = { new Part { Id = "alpha", Name = "Alpha", On = true, Answering = true, Open = true }, new Part { Id = "beta", Name = "Beta", On = true, AdultsOnly = true, Answering = true, Open = true }, new Part { Id = "chores", Name = "Chores" } } };
        api.Says["/v1/settings"] = new ListSettingsResponse
        {
            Settings = { One("home", "week"), One("alpha", "seats", chosen: "7"), One("chores", "most", chosen: "8"), Enumerable.Range(1, 20).Select(n => One("beta", "s" + n, n < 6 ? "Beds" : "Water", n == 9 ? "7" : null)) },
        };
        api.Says["/v1/people/me/settings"] = new ListYourSettingsResponse { Settings = { Own("home", "week"), Own("alpha", "seats") } };
        api.Says["/v1/running/settings"] = new ListRunningSettingsResponse { Settings = { new RunningSetting { Id = "home.secretive", Part = "home", Title = "Seats for servers", Kind = Kind.Number, Value = "4", BuiltIn = "4" } } };
    }

    private async Task<string> PageAsync(string path, bool adult = true, bool runs = false, string? query = null, string? at = null, string? saved = null, string? show = null)
    {
        var context = new DefaultHttpContext { User = new(new ClaimsIdentity([new(Roles.ClaimType, adult ? Roles.Adult : Roles.Child), new("preferred_username", "alex")], "test")) };
        context.Request.Path = path;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(runs ? [new("Foyer:RunBy", "alex")] : []).Build();
        await using var services = new ServiceCollection().AddLogging().AddAuthorizationCore(o => o.AddPolicy(Policies.Adult, p => p.RequireClaim(Roles.ClaimType, Roles.Adult))).AddSingleton<IConfiguration>(configuration).AddSingleton<AntiforgeryStateProvider, NoToken>().AddSingleton<IZones, Here>().AddSingleton<NavigationManager>(moves)
            .AddSingleton(Modules()).AddSingleton(new HomeClient(new HttpClient(api) { BaseAddress = new("http://foyer/") })).AddCascadingValue<HttpContext>(_ => context)
            .AddSupplyValueFromQueryProvider().BuildServiceProvider();
        var asks = new[] { ("q", query), ("at", at), ("saved", saved), ("show", show) }.Where(a => a.Item2 is not null).Select(a => $"{a.Item1}={Uri.EscapeDataString(a.Item2!)}");
        moves.Goes(path + "?" + string.Join('&', asks));
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        var with = path.StartsWith("/settings/apps/", StringComparison.Ordinal) ? new Dictionary<string, object?> { ["App"] = path["/settings/apps/".Length..] } : [];
        return WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () => (path == "/running" ? await renderer.RenderComponentAsync<Host.Components.Pages.Running>() : await renderer.RenderComponentAsync<Host.Components.Pages.Settings>(ParameterView.FromDictionary(with))).ToHtmlString()));
    }

    private static string[] Tabs(string page) => [.. TabLink().Matches(page).Select(m => m.Groups[1].Value)];
    private static string[] Forms(string page) => [.. Form().Matches(page).Select(m => m.Groups[1].Value)];

    [Fact]
    public async Task Each_page_has_its_own_and_nothing_can_be_changed_on_two()
    {
        Household();
        var yours = await PageAsync("/settings");
        var shared = await PageAsync("/settings/shared");
        var apps = await PageAsync("/settings/apps");
        var alpha = await PageAsync("/settings/apps/alpha");
        var beta = await PageAsync("/settings/apps/beta");
        Assert.Equal(["yours-home.week", "yours-alpha.seats"], Forms(yours));
        Assert.Equal(["home.week"], Forms(shared));
        Assert.Equal(["part-alpha", "part-beta", "part-chores"], Forms(apps));
        Assert.Equal(["alpha.seats"], Forms(alpha));
        Assert.Equal(20, Forms(beta).Length);
        string[] every = [.. new[] { yours, shared, apps, alpha, beta }.SelectMany(Forms)];
        Assert.Equal(every.Distinct(), every);
        foreach (var (page, address) in new[] { (yours, "/settings"), (shared, "/settings/shared"), (apps, "/settings/apps") })
        {
            Assert.Equal(["/settings", "/settings/shared", "/settings/apps"], Tabs(page));
            Assert.Contains($"<a href=\"{address}\" aria-current=\"page\">", page);
            Assert.Contains("name=\"q\"", page);
            Assert.Contains("Changed (3)", page);
        }

        Assert.Contains("<a href=\"/settings/apps\" aria-current=\"true\">", alpha);
        Assert.Contains("1 setting, 1 changed", apps);
        Assert.Contains("20 settings, 1 changed", apps);
    }

    [Fact]
    public async Task Someones_own_and_the_homes_lead_to_each_other()
    {
        Household();
        Assert.Contains("href=\"/settings/at/home.week\"", await PageAsync("/settings"));
        Assert.Contains("href=\"/settings?at=yours-home.week#yours-home.week\"", await PageAsync("/settings/shared"));
        Assert.Contains("href=\"/settings?at=yours-of-alpha#yours-of-alpha\">Yours: 1<", await PageAsync("/settings/apps/alpha"));
        Assert.Matches("id=\"yours-of-alpha\" tabindex=\"-1\" data-land", await PageAsync("/settings", at: "yours-of-alpha"));
    }

    [Fact]
    public async Task A_long_apps_groups_are_closed_but_the_one_come_for()
    {
        Household();
        Assert.Equal([("", "Beds", "5"), ("", "Water", "15, 1 changed")], Groups(await PageAsync("/settings/apps/beta")));
        var there = await PageAsync("/settings/apps/beta", at: "beta.s2");
        Assert.Equal([(" open", "Beds", "5"), ("", "Water", "15, 1 changed")], Groups(there));
        Assert.Matches("id=\"beta.s2\" tabindex=\"-1\" data-land", there);
        Assert.DoesNotContain("any more", there);
        Assert.Equal([("", "Beds", "5"), (" open", "Water", "15, 1 changed")], Groups(await PageAsync("/settings/apps/beta", saved: "beta.s9")));
        Assert.Empty(Groups(await PageAsync("/settings/apps/alpha")));
    }

    private static IEnumerable<(string, string, string)> Groups(string page) => Section().Matches(page).Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));

    [Fact]
    public async Task Someones_own_are_closed_by_app_when_theres_many()
    {
        Household();
        Assert.Empty(Groups(await PageAsync("/settings")));
        var own = Own("beta", "s3");
        own.Chosen = "5";
        api.Says["/v1/people/me/settings"] = new ListYourSettingsResponse { Settings = { new YourSetting(Own("home", "week")) { Group = "Clock and dates" }, Own("alpha", "seats"), own, Enumerable.Range(4, 17).Select(n => Own("beta", "s" + n)) } };
        Assert.Equal([("", "Clock and dates", "1"), ("", "Alpha, for you", "1"), ("", "Beta, for you", "18, 1 changed")], Groups(await PageAsync("/settings")));
        foreach (var (at, saved) in new[] { ("yours-of-beta", (string?)null), ("yours-beta.s9", null), (null!, "yours-beta.s9") })
            Assert.Equal([("", "Clock and dates", "1"), ("", "Alpha, for you", "1"), (" open", "Beta, for you", "18, 1 changed")], Groups(await PageAsync("/settings", at: at, saved: saved)));
    }

    [Fact]
    public async Task Running_Foyers_groups_are_closed_but_what_is_being_tried_and_the_one_come_for()
    {
        Household();
        Assert.Empty(Groups(await PageAsync("/running", runs: true)));
        static RunningSetting Run(string part, int n, string group) => new() { Id = $"{part}.r{n}", Part = part, Title = "r" + n, Group = group, Kind = Kind.Number, Value = "4", BuiltIn = "4" };
        var tried = Run("beta", 30, "Water");
        tried.Trial = new() { Before = "3", Until = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(DateTime.UnixEpoch) };
        api.Says["/v1/running/settings"] = new ListRunningSettingsResponse { Settings = { Enumerable.Range(1, 20).Select(n => Run("home", n, n < 6 ? "Beds" : "Sign-in")), tried } };
        var page = await PageAsync("/running", runs: true);
        Assert.Equal([("", "Beds", "5"), ("", "Sign-in", "15"), (" open", "Water", "1, 1 changed")], Groups(page));
        Assert.Contains("href=\"/running?at=beta.r30#beta.r30\"", page);
        foreach (var (at, saved) in new[] { ("home.r2", (string?)null), (null!, "home.r2") })
            Assert.Equal([(" open", "Beds", "5"), ("", "Sign-in", "15"), (" open", "Water", "1, 1 changed")], Groups(await PageAsync("/running", runs: true, at: at, saved: saved)));
        Assert.Empty(Groups(await PageAsync("/running", runs: true, query: "r1")));
    }

    [Fact]
    public async Task An_app_thats_off_says_so_and_keeps_its_settings_to_itself()
    {
        Household();
        var page = await PageAsync("/settings/apps/chores", at: "chores.most");
        Assert.Contains("Chores is off.", page);
        Assert.Empty(Forms(page));
        Assert.DoesNotContain("any more", page);
        Assert.DoesNotContain("chores.most", await PageAsync("/settings", query: "most"));
        await PageAsync("/settings/apps/nothing");
        Assert.Equal("/settings/apps", moves.To);
    }

    [Fact]
    public async Task What_is_found_is_said_with_where_it_lives_and_isnt_changed_there()
    {
        Household();
        var page = await PageAsync("/settings/apps/beta", runs: true, query: "seats");
        Assert.Empty(Forms(page));
        foreach (var to in new[] { "/settings/apps/alpha?at=alpha.seats#alpha.seats", "/settings?at=yours-alpha.seats#yours-alpha.seats", "/running?at=home.secretive#home.secretive" }) Assert.Contains($"href=\"{to}\"", page);
        Assert.DoesNotContain("subtabs\" aria-label=\"Settings\"><a href=\"/settings\" aria-current", page);
        Assert.Contains("href=\"/settings/apps/beta?at=beta.s9#beta.s9\"", await PageAsync("/settings", show: "changed"));
        Assert.Contains("Nothing here has “zebra”", await PageAsync("/settings", query: "zebra"));
    }

    [Fact]
    public async Task Only_who_runs_Foyer_is_told_theres_a_page_for_it()
    {
        Household();
        Assert.Contains("/running", Tabs(await PageAsync("/settings", runs: true)));
        foreach (var page in new[] { await PageAsync("/settings"), await PageAsync("/settings", query: "seats") })
        {
            Assert.DoesNotContain("/running", page);
            Assert.DoesNotContain("servers", page);
        }

        Assert.DoesNotContain("/v1/running/settings", (api.Asked[^12..]));
    }

    [Fact]
    public async Task A_child_has_their_own_and_no_tabs()
    {
        Household();
        var page = await PageAsync("/settings", adult: false);
        Assert.Empty(Tabs(page));
        Assert.Equal(["yours-home.week", "yours-alpha.seats"], Forms(page));
        Assert.DoesNotContain("/settings/at/", page);
        Assert.DoesNotContain("/v1/settings", api.Asked);
        foreach (var other in new[] { "/settings/shared", "/settings/apps", "/settings/apps/alpha" })
        {
            Assert.Empty(Forms(await PageAsync(other, adult: false)));
            Assert.Equal("/settings", moves.To);
        }
    }

    [Fact]
    public async Task What_isnt_there_is_said_to_be_gone()
    {
        Household();
        Assert.Contains("That setting isn’t here any more.", await PageAsync("/settings", at: "old.one"));
        Assert.Contains("That setting isn’t here any more.", await PageAsync("/settings/apps/alpha", at: "alpha.closed"));
        Assert.DoesNotContain("any more", await PageAsync("/settings"));
    }

    [Fact]
    public async Task A_setting_whose_feature_is_off_leads_to_the_line_that_says_so()
    {
        Household();
        var its = Modules().Settings.First(s => s.Setting.Feature is not null && s.Part == "chores");
        ((ListPartsResponse)api.Says["/v1/parts"]).Parts[2].On = true;
        ((ListSettingsResponse)api.Says["/v1/settings"]).Hidden.Add(new HiddenSettings { Part = "chores", Feature = its.Setting.Feature, Title = "Stars", Settings = { its.Setting.Title } });
        var page = await PageAsync("/settings/apps/chores", at: its.Setting.Id);
        Assert.Matches("<div tabindex=\"-1\" data-land><p class=\"n\">One more setting isn't here because", page);
        Assert.DoesNotContain("any more", page);
    }

    [Theory]
    [InlineData("alpha", "/settings/apps/alpha", true)]
    [InlineData("home", "/settings/shared", true)]
    [InlineData("alpha", "/settings", false)]
    public void Every_setting_has_one_place(string part, string page, bool adult)
    {
        var modules = Modules();
        foreach (var (_, setting) in modules.Settings.Where(s => s.Part == part && SettingRules.Holds(s.Setting, From.Household) && Host.Notifications.NotificationSettings.KindOf(s.Setting.Id) is null))
        {
            Assert.Equal((page, adult ? setting.Id : "yours-" + setting.Id), SettingsPlace.Of(setting.Id, modules, adult, runs: false));
            if (adult) Assert.Equal((page, setting.Id + "-1"), SettingsPlace.Of(setting.Id + "-1", modules, adult, runs: false));
        }
    }

    [Fact]
    public void Old_rows_are_found_and_whats_only_for_who_runs_Foyer_isnt_named()
    {
        var modules = Modules();
        foreach (var (id, page) in new[] { ("part-alpha", "/settings/apps"), ("models", "/settings/shared"), ("models-alpha", "/settings/shared"), ("weather", "/settings/shared"), ("yours-home.week_starts", "/settings"), ("home.week_starts", "/settings/shared") })
        {
            Assert.Equal((page, id), SettingsPlace.Of(id, modules, adult: true, runs: false));
        }

        foreach (var id in new[] { "part-gone", "gone", "", "yours-gone.x" }) Assert.Null(SettingsPlace.Of(id, modules, adult: true, runs: true));
        foreach (var id in new[] { "part-alpha", "models" }) Assert.Null(SettingsPlace.Of(id, modules, adult: false, runs: false));
        var theirs = modules.Settings.First(s => !SettingRules.Holds(s.Setting, From.Household) && !SettingRules.Holds(s.Setting, From.Person) && Host.Notifications.NotificationSettings.KindOf(s.Setting.Id) is null).Setting.Id;
        Assert.Null(SettingsPlace.Of(theirs, modules, adult: true, runs: false));
        Assert.Equal(("/running", theirs), SettingsPlace.Of(theirs, modules, adult: true, runs: true));
        // An app's page says that it hasn't one. Where they're sent doesn't.
        Assert.Equal(("/settings/apps/alpha", "alpha.nothing"), SettingsPlace.Of("alpha.nothing", modules, adult: true, runs: false));
        Assert.Equal(("/settings", "yours-alpha.nothing"), SettingsPlace.Of("alpha.nothing", modules, adult: false, runs: false));
    }

    /// <summary>Nothing in Foyer or its parts goes by a row of the one long page there used to be.</summary>
    [Fact]
    public void No_link_goes_by_the_old_page()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(files);
        Assert.Empty(files.Where(f => File.ReadAllText(f).Contains("\"/settings#", StringComparison.Ordinal)).Select(f => Path.GetRelativePath(root, f)));
    }

    [Theory]
    [InlineData("Short.", "Short.", "")]
    [InlineData("How many days ahead to look for what's due, counted from today and not from when it was last looked at here. Fewer is quicker.", "How many days ahead to look for what's due, counted from today and not from when it was last looked at here.", "Fewer is quicker.")]
    [InlineData("One long sentence with no end that goes on past what two lines of a phone will hold, e.g. this one, and then a little more of it still.", "One long sentence with no end that goes on past what two lines of a phone will hold, e.g. this one, and then a little more of it still.", "")]
    public void Long_help_is_its_first_sentence_and_the_rest_when_asked(string said, string first, string more) => Assert.Equal((first, more), About.Split(said));


    [GeneratedRegex("<a href=\"([^\"]+)\"(?: aria-current=\"[a-z]+\")?>(?:Yours|Shared|Apps|Running Foyer)</a>")] private static partial Regex TabLink();
    [GeneratedRegex("<form class=\"li part[^\"]*\" id=\"([^\"]+)\"")] private static partial Regex Form();
    [GeneratedRegex("<details class=\"group\"(?: id=\"[^\"]*\")?(?: tabindex=\"-1\" data-land)?( open)?><summary><span class=\"grow\">([^<]*)(?:<small>[^<]*</small>)?</span>(?:<small>([^<]*)</small>)?")] private static partial Regex Section();
}
