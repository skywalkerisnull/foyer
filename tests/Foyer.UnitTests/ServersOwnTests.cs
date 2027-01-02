using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foyer.UnitTests;

/// <summary>What only whoever runs the server may say, and who that is (ADR-0019).</summary>
public sealed class ServersOwnTests
{
    private static IConfiguration Given(params (string, string)[] said) => new ConfigurationBuilder().AddInMemoryCollection(said.Select(s => KeyValuePair.Create<string, string?>(s.Item1, s.Item2))).Build();

    private static ModuleSet With(string id, string key) => new([new Beta { Info = new Beta().Info with { Id = id, Tabs = [new($"/{id}/one", "One", "list")], Permissions = null, Settings = [new(id + ".own", key, "Its own", "X", SettingKind.Text, "")] } }], Given());

    [Theory]
    [InlineData("Home:FirstIn")]
    [InlineData("Home:TimeZone")]
    [InlineData("Foyer:RunBy")]
    [InlineData("Weather:BaseUrl")]
    [InlineData("Camera:Password")]
    [InlineData("camera:gateway")]
    [InlineData("Ecowitt:BaseUrl")]
    [InlineData("Auth:Authority")]
    [InlineData("ConnectionStrings:foyer")]
    [InlineData("Lumen:LiteLlm:BaseUrl")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT")]
    [InlineData("Features:beta.own")]
    [InlineData("Coles:Enabled")]
    [InlineData("Files:Store")]
    [InlineData("Files:SecretKey")]
    [InlineData("Coles:SearchPartner")]
    [InlineData("Alpha:Specials")]
    [InlineData("Something:Nobody:Listed")]
    [InlineData("Betas:Own")]
    [InlineData("Beta")]
    [InlineData("Beta:")]
    [InlineData(":Beta:Own")]
    public void A_part_declares_settings_under_its_own_name_alone(string key) =>
        Assert.Contains("isn't the household's to set", Assert.Throws<InvalidOperationException>(() => With("beta", key)).Message);

    [Theory]
    [InlineData("beta", "Beta:Own")]
    [InlineData("beta", "BETA:Lumen:Own")]
    [InlineData("mise", "Coles:Enabled")] // from before parts had to; what's in the server's files goes on being read
    public void And_those_are_all_allowed(string id, string key) => Assert.Contains(With(id, key).Settings, s => s.Setting.Key == key);

    [Theory]
    [InlineData("camera")]
    [InlineData("push")]
    [InlineData("auth")]
    [InlineData("logging")]
    [InlineData("coles")]
    public void No_part_has_the_name_of_something_in_the_servers_files(string id) =>
        Assert.Contains($"can't be called '{id}'", Assert.Throws<InvalidOperationException>(() => With(id, id + ":Own")).Message);

    /// <summary>Foyer's own settings are held to it too.</summary>
    [Fact]
    public void Nothing_Foyer_lets_the_household_set_is_the_servers()
    {
        Assert.All(HomeSettings.All, s => Assert.False(ServersOwn.Has(s.Key!), s.Key));
        Assert.True(ServersOwn.Has("home:firstin"));
        Assert.True(ServersOwn.Has("Auth:Scopes:0"));
        Assert.True(ServersOwn.Has("Logging:LogLevel:Default"));
        Assert.False(ServersOwn.Has("Home:TimeZone"));
    }

    /// <summary>What this build really has starts, and its one key from before is still where the server's files say it.</summary>
    [Fact]
    public void Every_part_there_is_keeps_to_it()
    {
        var all = new ModuleSet([new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Tablinum.TablinumModule()], Given());
        Assert.Contains(all.Settings, s => s.Setting.Key == "Coles:Enabled");
    }

    [Theory]
    [InlineData("", "Foyer:RunBy names nobody, so nobody has the Running Foyer page")]
    [InlineData("alex@home.example, robin@home.example", "Foyer:RunBy names 2 to run Foyer")]
    public void The_start_up_log_says_whether_anyone_does_and_never_who(string named, string said)
    {
        var log = new Lines();
        RunsFoyer.Say(log, Given((RunsFoyer.Key, named)));
        Assert.Equal([said], log.All);
    }

    private sealed class Lines : ILogger
    {
        public List<string> All { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Add(formatter(state, exception));
    }

    private static ClaimsPrincipal Someone(string? role, string name, string sub = "s", bool assistant = false)
    {
        List<Claim> claims = [new("preferred_username", name), new("sub", sub)];
        if (role is not null) claims.Add(new(Roles.ClaimType, role));
        if (assistant) claims.Add(new(Roles.AssistantClaim, "helper"));
        return new(new ClaimsIdentity(claims, "test"));
    }

    private static async Task<bool> RunsAsync(string? named, ClaimsPrincipal who)
    {
        var given = Given([("Auth:Authority", "https://sign-in.example"), ("Auth:ClientId", "foyer"), ("Auth:Audience", "foyer"), .. named is null ? Array.Empty<(string, string)>() : [("Foyer:RunBy", named)]]);
        var services = new ServiceCollection().AddLogging().AddSingleton(given).AddSingleton<OwnCall>().AddHttpContextAccessor();
        services.AddFoyerAuth(given, []);
        await using var built = services.BuildServiceProvider();
        return (await built.GetRequiredService<IAuthorizationService>().AuthorizeAsync(who, null, Policies.RunsFoyer)).Succeeded;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ")]
    public async Task With_nobody_named_nobody_runs_it(string? named)
    {
        Assert.False(await RunsAsync(named, Someone(Roles.Adult, "alex")));
        Assert.False(await RunsAsync(named, Someone(Roles.Adult, "")));
        Assert.Empty(ServersOwn.Named(Given(("Foyer:RunBy", named ?? "")), RunsFoyer.Key));
    }

    /// <summary>A name can be changed, or handed to somebody else. The id is theirs for good, and the name works as before.</summary>
    [Fact]
    public void Someone_may_be_named_by_their_lasting_id()
    {
        const string id = "6f0c1a52-0000-4000-8000-0000000000a1";
        ClaimsPrincipal With(string name, string oid, string role = Roles.Adult) => new(new ClaimsIdentity([new("preferred_username", name), new("sub", "s"), new("oid", oid), new(Roles.ClaimType, role)], "test"));
        var byId = Given(("Home:FirstIn", id.ToUpperInvariant()));
        Assert.True(ServersOwn.Names(byId, "Home:FirstIn", With("alex@home.example", id)));
        Assert.True(ServersOwn.Names(byId, "Home:FirstIn", With("renamed@home.example", id)));
        Assert.False(ServersOwn.Names(byId, "Home:FirstIn", With("alex@home.example", "6f0c1a52-0000-4000-8000-0000000000b1")));
        Assert.False(ServersOwn.Names(byId, "Home:FirstIn", With("alex@home.example", id, Roles.Child)));
        Assert.True(ServersOwn.Names(Given(("Home:FirstIn", "alex@home.example")), "Home:FirstIn", With("alex@home.example", id)));
    }

    [Fact]
    public async Task Only_those_named_run_it_and_only_themselves()
    {
        const string named = "Alex@home.example, 7f3a";
        Assert.True(await RunsAsync(named, Someone(Roles.Adult, "alex@home.example")));
        Assert.True(await RunsAsync(named, Someone(Roles.Adult, "robin", sub: "7f3a")));
        Assert.False(await RunsAsync(named, Someone(Roles.Adult, "robin")));
        Assert.False(await RunsAsync(named, Someone(Roles.Child, "alex@home.example")));
        Assert.False(await RunsAsync(named, Someone(null, "alex@home.example")));
        Assert.False(await RunsAsync(named, Someone(Roles.Adult, "alex@home.example", assistant: true)));
        Assert.False(await RunsAsync(named, new ClaimsPrincipal(new ClaimsIdentity())));
    }
}
