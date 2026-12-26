using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Server.Auth;
using Prospera.Server.Mcp;

namespace Prospera.UnitTests;

public class AssistantTests
{
    private static ProsperaAuthOptions Options => new()
    {
        Authority = "https://issuer", ClientId = "web", Audience = "api", AssistantAudience = "assistant-api", AssistantScope = "api://assistant-api/assistant_read", AssistantClientId = "assistant",
    };

    private static ClaimsPrincipal Token(params (string Type, string Value)[] claims) => new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Theory]
    [InlineData(true, "assistant-api", "assistant_read", "assistant", "member")]
    [InlineData(true, "assistant-api", "other assistant_read", "assistant", "member")]
    [InlineData(false, "assistant-api", "assistant_read_too", "assistant", "member")]
    [InlineData(false, "assistant-api", "assistant_read", "web", "member")]
    [InlineData(false, "assistant-api", "assistant_read", null, "member")]
    [InlineData(false, "assistant-api", "assistant_read", "assistant", "assistant")]
    [InlineData(false, "assistant-api", "assistant_read", "assistant", null)]
    [InlineData(false, "api", "assistant_read", "assistant", "member")]
    [InlineData(false, "web", "assistant_read", "assistant", "member")]
    public void A_token_needs_the_scope_the_client_and_the_role_and_is_for_nothing_else(bool accepted, string audience, string scope, string? client, string? role)
    {
        var claims = new List<(string, string)> { ("aud", "assistant-api"), ("aud", audience), ("scp", scope) };
        if (client is not null) claims.Add(("azp", client));
        if (role is not null) claims.Add((Options.RoleClaimType, role));

        Assert.Equal(accepted, AssistantAuth.Refusal(Token([.. claims]), Options) is null);
    }

    [Theory]
    [InlineData(null, null, null, "http://prospera:8080/", null)] // off, so nothing else matters
    [InlineData("assistant-api", "assistant_read", "assistant", "http://127.0.0.1:8080/", null)]
    [InlineData("assistant-api", "assistant_read", "assistant", "http://prospera:8080/", "Api:BaseUrl")]
    [InlineData("assistant-api", null, "assistant", "http://127.0.0.1:8080/", "Auth:AssistantScope")]
    [InlineData("assistant-api", "assistant_read", " ", "http://127.0.0.1:8080/", "Auth:AssistantClientId")]
    [InlineData("api", "assistant_read", "assistant", "http://127.0.0.1:8080/", "must not be those")]
    [InlineData("web", "assistant_read", "assistant", "http://127.0.0.1:8080/", "must not be those")]
    [InlineData("assistant-api", "assistant_read", "web", "http://127.0.0.1:8080/", "must not be those")]
    public void It_does_not_start_with_settings_that_would_let_more_in(string? audience, string? scope, string? client, string api, string? refusal)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Authority"] = "https://issuer", ["Auth:MockSignIn"] = "true", ["Auth:InventedData"] = "true", ["Auth:ClientId"] = "web", ["Auth:Audience"] = "api", ["Api:BaseUrl"] = api,
            ["Auth:AssistantAudience"] = audience, ["Auth:AssistantScope"] = scope, ["Auth:AssistantClientId"] = client,
        }).Build();

        var failure = Record.Exception(() => new ServiceCollection().AddProsperaAuth(settings));

        if (refusal is null) Assert.Null(failure);
        else Assert.Contains(refusal, Assert.IsType<InvalidOperationException>(failure).Message, StringComparison.Ordinal);
    }

    /// <summary>The mock provider gives anyone anyone's token, so what it opens must be invented.</summary>
    [Theory]
    [InlineData("true", null, "Auth:InventedData")]
    [InlineData("true", "false", "Auth:InventedData")]
    [InlineData("true", "true", null)]
    [InlineData("false", null, null)]
    [InlineData("false", "true", "Auth:InventedData")]
    public void With_the_mock_sign_in_someone_has_to_say_that_the_data_is_invented(string mock, string? invented, string? refusal)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Authority"] = "https://issuer", ["Auth:MockSignIn"] = mock, ["Auth:RequiredScope"] = mock == "true" ? null : "access_as_user", ["Auth:ClientId"] = "web", ["Auth:Audience"] = "api",
            ["Api:BaseUrl"] = "http://127.0.0.1:8080/", ["Auth:AssistantAudience"] = "assistant-api", ["Auth:AssistantScope"] = "assistant_read", ["Auth:AssistantClientId"] = "assistant", ["Auth:InventedData"] = invented,
        }).Build();

        var failure = Record.Exception(() => new ServiceCollection().AddProsperaAuth(settings));

        if (refusal is null) Assert.Null(failure);
        else Assert.Contains(refusal, Assert.IsType<InvalidOperationException>(failure).Message, StringComparison.Ordinal);
    }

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
}
