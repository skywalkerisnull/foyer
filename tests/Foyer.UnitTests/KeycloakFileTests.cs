using System.Text.Json.Nodes;
using Foyer.Host.Auth;

namespace Foyer.UnitTests;

/// <summary>deploy/keycloak/foyer-realm.json gives what Foyer asks of a provider (docs/getting-started.md, step 4).</summary>
public class KeycloakFileTests
{
    [Fact]
    public void It_sends_the_roles_and_audience_foyer_looks_for_and_holds_no_secret()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Foyer.slnx"))) folder = Path.GetDirectoryName(folder)!;
        var text = File.ReadAllText(Path.Combine(folder, "deploy/keycloak/foyer-realm.json"));
        var realm = JsonNode.Parse(text)!;
        var foyer = new FoyerAuthOptions();
        Assert.All(realm["roles"]!["realm"]!.AsArray(), r => Assert.Contains((string)r!["name"]!, foyer.RoleMap.Values.SelectMany(v => v)));
        var client = Assert.Single(realm["clients"]!.AsArray())!;
        var maps = client["protocolMappers"]!.AsArray().Select(m => m!["config"]!).ToList();
        Assert.Contains(maps, m => (string?)m["claim.name"] == foyer.RoleClaimType && (string?)m["id.token.claim"] == "true" && (string?)m["access.token.claim"] == "true");
        Assert.Contains(maps, m => (string?)m["included.custom.audience"] == foyer.Audience && (string?)m["access.token.claim"] == "true");
        Assert.Equal("S256", (string?)client["attributes"]!["pkce.code.challenge.method"]);
        Assert.Equal((false, false, false), ((bool)client["publicClient"]!, (bool)client["implicitFlowEnabled"]!, (bool)client["directAccessGrantsEnabled"]!));
        Assert.DoesNotContain("\"secret\"", text, StringComparison.Ordinal);
        Assert.Null(realm["users"]);
    }
}
