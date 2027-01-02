using Foyer.Host.Accounts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Foyer.UnitTests;

/// <summary>When Foyer's own accounts are there, and what whoever runs it has to say first (ADR-0029).</summary>
public sealed class AccountSetupTests
{
    private static IConfiguration With(params (string Key, string? Value)[] said) => new ConfigurationBuilder().AddInMemoryCollection(said.Select(s => KeyValuePair.Create(s.Key, s.Value))).Build();

    [Fact]
    public void Only_the_front_has_them_and_only_when_its_said()
    {
        Assert.False(AccountsSetup.AreHere(With(), true));
        Assert.False(AccountsSetup.AreHere(With(("Auth:Own", "false"), ("Auth:PublicUrl", "https://foyer.home.example")), true));
        Assert.False(AccountsSetup.AreHere(With(("Auth:Own", "true")), false));
        Assert.True(AccountsSetup.AreHere(With(("Auth:Own", "true")), true));
    }

    [Theory]
    [InlineData("https://foyer.home.example", true)]
    [InlineData("https://foyer.home.example/", true)]
    [InlineData("https://foyer.home.example:8443", true)]
    [InlineData("http://localhost:5000", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("foyer.home.example", false)]
    [InlineData("http://foyer.home.example", false)]
    [InlineData("https://192.0.2.10", false)]
    [InlineData("https://[2001:db8::1]", false)]
    [InlineData("https://foyer.home.example/foyer", false)]
    [InlineData("https://foyer.home.example/?home=1", false)]
    [InlineData("https://someone@foyer.home.example", false)]
    [InlineData("ftp://foyer.home.example", false)]
    public void A_passkey_needs_a_name_over_https(string? said, bool good)
    {
        var configuration = With((AccountsSetup.PublicUrlKey, said));
        if (good) Assert.Equal(new Uri(said!), AccountsSetup.PublicAddress(configuration));
        else Assert.Contains(AccountsSetup.PublicUrlKey, Assert.Throws<InvalidOperationException>(() => AccountsSetup.PublicAddress(configuration)).Message, StringComparison.Ordinal);
    }

    /// <summary>A browser says a name with other letters in it the way the name servers do, and a passkey is for that.</summary>
    [Fact]
    public async Task A_name_with_other_letters_is_written_as_a_browser_writes_it()
    {
        var configuration = With((AccountsSetup.PublicUrlKey, "https://küche.example:8443"), ("ConnectionStrings:foyer", "Host=db"));
        Assert.Equal("https://xn--kche-0ra.example:8443/", AccountsSetup.PublicAddress(configuration).AbsoluteUri);
        await using var services = new ServiceCollection().AddAccounts(configuration).BuildServiceProvider();
        var passkeys = services.GetRequiredService<IOptions<IdentityPasskeyOptions>>().Value;
        Assert.Equal("xn--kche-0ra.example", passkeys.ServerDomain);
        async Task<bool> Good(string origin) => await passkeys.ValidateOrigin!(new() { HttpContext = new DefaultHttpContext(), Origin = origin, CrossOrigin = false, TopOrigin = null });
        Assert.True(await Good("https://xn--kche-0ra.example:8443"));
        Assert.False(await Good("https://xn--kche-0ra.example"));
        Assert.False(await Good("https://kuche.example:8443"));
    }

    [Fact]
    public void There_is_one_connection_whatever_the_settings_say()
    {
        var shared = new NpgsqlConnectionStringBuilder(AccountsSetup.OneConnection(With(("ConnectionStrings:foyer", "Host=db;Username=foyer;Database=foyer;Maximum Pool Size=40;Minimum Pool Size=5"))));
        Assert.Equal((1, 0, "foyer"), (shared.MaxPoolSize, shared.MinPoolSize, shared.Username));
        var own = new NpgsqlConnectionStringBuilder(AccountsSetup.OneConnection(With(("ConnectionStrings:foyer", "Host=db;Username=foyer"), ("ConnectionStrings:accounts", "Host=db;Username=foyer_accounts"))));
        Assert.Equal((1, "foyer_accounts"), (own.MaxPoolSize, own.Username));
    }

    [Fact]
    public void A_code_is_read_however_its_typed()
    {
        var code = TypedCode.New();
        Assert.Matches("^([0-9a-hjkmnp-tv-z]{4}-){3}[0-9a-hjkmnp-tv-z]{4}$", code);
        Assert.Equal(code, TypedCode.Read(code));
        Assert.Equal(code, TypedCode.Read(" " + code.Replace('-', ' ').ToUpperInvariant()));
        Assert.Equal("0011-aaaa-aaaa-aaaa", TypedCode.Read("oOiL aaaaaaaaaaaa"));
        foreach (var wrong in (string?[])[null, "", code[..^1], code + "a", "uuuu-aaaa-aaaa-aaaa", new string('-', 5000)]) Assert.Null(TypedCode.Read(wrong));
        Assert.Equal(200, Enumerable.Range(0, 200).Select(_ => TypedCode.New()).Distinct().Count());
    }

    [Theory]
    [InlineData(0, "help")]
    [InlineData(0)]
    [InlineData(2, "first-cod")]
    [InlineData(2, "first-code", "now")]
    public async Task A_word_it_doesnt_know_starts_nothing(int ends, params string[] typed)
    {
        await using var said = new StringWriter();
        Assert.Equal(ends, await FoyerCommand.RunAsync(typed, said, TestContext.Current.CancellationToken));
        Assert.Contains("foyer first-code", said.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_accounts_off_there_is_no_first_code()
    {
        await using var said = new StringWriter();
        Assert.Equal(2, await FoyerCommand.RunAsync(["first-code"], said, TestContext.Current.CancellationToken));
        Assert.Contains("aren't turned on", said.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A wait is never said to be shorter than it is.</summary>
    [Theory]
    [InlineData(1, "one minute")]
    [InlineData(60, "one minute")]
    [InlineData(61, "two minutes")]
    [InlineData(300, "five minutes")]
    [InlineData(3599, "an hour")]
    [InlineData(3600, "an hour")]
    [InlineData(3601, "two hours")]
    [InlineData(86_400, "24 hours")]
    public void A_wait_is_said_in_words(int seconds, string said) => Assert.Equal(said, Foyer.Host.Components.SigningIn.WaitFirst.Lasts(TimeSpan.FromSeconds(seconds)));
}
