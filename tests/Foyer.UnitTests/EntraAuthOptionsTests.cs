using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Foyer.Host.Auth;
using ModelContextProtocol.AspNetCore.Authentication;

namespace Foyer.UnitTests;

/// <summary>What signing in with Entra ID needs (docs/entra-id.md), all of it configuration, none of it changing the defaults.</summary>
public class EntraAuthOptionsTests
{
    private static ServiceProvider Services(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Authority"] = "https://login.example.com/tenant/v2.0" })
            .AddInMemoryCollection(settings)
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFoyerAuth(configuration, []);
        return services.BuildServiceProvider();
    }

    private static OpenIdConnectOptions Oidc(ServiceProvider sp) =>
        sp.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);

    [Fact]
    public void Sign_in_asks_for_openid_and_profile_only_by_default()
    {
        using var sp = Services([]);

        Assert.Equal(["openid", "profile"], Oidc(sp).Scope);
        Assert.Null(Oidc(sp).ClientSecret);
    }

    [Fact]
    public void Configured_scopes_are_asked_for_at_sign_in_and_an_assistant_is_told_of_its_own()
    {
        using var sp = Services(new() { ["Auth:Scopes:0"] = "api://5f1c-foyer/access_as_user", ["Auth:Scopes:1"] = " ", ["Auth:AssistantScope"] = "api://5f1c-foyer/assistant" });

        Assert.Equal(["openid", "profile", "api://5f1c-foyer/access_as_user"], Oidc(sp).Scope);
        var mcp = sp.GetRequiredService<IOptionsMonitor<McpAuthenticationOptions>>().Get(McpAuthenticationDefaults.AuthenticationScheme);
        Assert.Equal(["openid", "profile", "api://5f1c-foyer/assistant"], mcp.ResourceMetadata!.ScopesSupported);
    }

    [Fact]
    public void A_certificate_replaces_the_client_secret()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mise-{Guid.NewGuid():N}.pfx");
        using var cert = Certificate();
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, "pw"));
        try
        {
            using var sp = Services(new()
            {
                ["Auth:ClientSecret"] = "not-used",
                ["Auth:ClientCertificatePath"] = path,
                ["Auth:ClientCertificatePassword"] = "pw",
            });

            Assert.Null(Oidc(sp).ClientSecret);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Found only at the first sign-in, a certificate that can't be read was an error on every page and nothing said so at the start.</summary>
    [Theory]
    [InlineData("missing", "there's no such file")]
    [InlineData("in a missing folder", "there's no such file")]
    [InlineData("a folder", "that's a folder, which Docker makes when the file it was told of isn't there")]
    [InlineData("empty", "it isn't a .pfx")]
    [InlineData("not a certificate", "it isn't a .pfx")]
    [InlineData("wrong password", "Auth:ClientCertificatePassword isn't its password")]
    [InlineData("no password", "Auth:ClientCertificatePassword isn't its password")]
    [InlineData("no private key", "it has no private key in it")]
    public void A_certificate_that_cant_be_used_stops_the_start_and_says_why(string how, string why)
    {
        var path = Path.Combine(Path.GetTempPath(), $"foyer-{Guid.NewGuid():N}.pfx");
        if (how == "in a missing folder") path = Path.Combine(path, "foyer.pfx");
        using var cert = Certificate();
        using var publicOnly = X509CertificateLoader.LoadCertificate(cert.Export(X509ContentType.Cert));
        if (how == "a folder") Directory.CreateDirectory(path);
        else if (!how.Contains("missing", StringComparison.Ordinal)) File.WriteAllBytes(path, how switch
        {
            "empty" => [],
            "not a certificate" => "what was in the file"u8.ToArray(),
            _ => (how == "no private key" ? publicOnly : cert).Export(X509ContentType.Pfx, "pw"),
        });
        try
        {
            var refused = Assert.Throws<InvalidOperationException>(() => Services(new() { ["Auth:ClientCertificatePath"] = path, ["Auth:ClientCertificatePassword"] = how switch { "wrong password" => "hunter2", "no password" => null, _ => "pw" } }));

            Assert.Equal($"Foyer can't sign in with the certificate that Auth:ClientCertificatePath names, {path}: {why}.", refused.Message);
            Assert.DoesNotContain("hunter2", refused.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("what was in", refused.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (how == "a folder") Directory.Delete(path);
            else if (how != "in a missing folder") File.Delete(path);
        }
    }

    [Theory, InlineData(""), InlineData(" ")]
    public void Without_a_certificate_nothing_is_read(string path)
    {
        using var sp = Services(new() { ["Auth:ClientCertificatePath"] = path, ["Auth:ClientSecret"] = "s" });
        Assert.Equal("s", Oidc(sp).ClientSecret);
    }

    [Fact]
    public async Task A_client_assertion_is_a_short_lived_ps256_jwt_naming_the_client_and_the_token_endpoint()
    {
        using var cert = Certificate();
        var now = DateTimeOffset.UtcNow;
        const string endpoint = "https://login.example.com/tenant/oauth2/v2.0/token";

        var assertion = ClientAssertion.Create(cert, "5f1c-foyer", endpoint, now);

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            ValidIssuer = "5f1c-foyer",
            ValidAudience = endpoint,
            IssuerSigningKey = new X509SecurityKey(cert),
        });
        Assert.True(result.IsValid, result.Exception?.Message);
        var jwt = (JsonWebToken)result.SecurityToken;
        Assert.Equal("PS256", jwt.Alg);
        Assert.Equal("5f1c-foyer", jwt.Subject);
        Assert.False(string.IsNullOrEmpty(jwt.Id));
        Assert.Equal(Base64UrlEncoder.Encode(cert.GetCertHash(HashAlgorithmName.SHA256)), jwt.GetHeaderValue<string>("x5t#S256"));
        Assert.InRange(jwt.ValidTo, now.UtcDateTime.AddMinutes(4), now.UtcDateTime.AddMinutes(6));
    }

    [Fact]
    public void A_certificate_without_its_private_key_is_refused()
    {
        using var cert = Certificate();
        using var publicOnly = X509CertificateLoader.LoadCertificate(cert.Export(X509ContentType.Cert));

        Assert.Throws<InvalidOperationException>(() => ClientAssertion.Create(publicOnly, "c", "https://e/token", DateTimeOffset.UtcNow));
    }

    private static X509Certificate2 Certificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=mise-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
