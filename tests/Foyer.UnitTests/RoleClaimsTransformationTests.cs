using System.Security.Claims;
using Microsoft.Extensions.Options;
using Foyer.Host.Auth;

namespace Foyer.UnitTests;

public class RoleClaimsTransformationTests
{
    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    private static RoleClaimsTransformation Transform(FoyerAuthOptions? options = null) =>
        new(new StaticOptions(options ?? new FoyerAuthOptions()));

    [Fact]
    public async Task Maps_configured_claim_values_to_foyers_roles()
    {
        var principal = await Transform().TransformAsync(User(("roles", "parent")));

        Assert.Equal(["adult"], principal.FindAll(Roles.ClaimType).Select(c => c.Value));
    }

    [Fact]
    public async Task Unmapped_claims_grant_nothing()
    {
        var principal = await Transform().TransformAsync(User(("roles", "admin"), ("groups", "parent")));

        Assert.Empty(principal.FindAll(Roles.ClaimType));
    }

    [Fact]
    public async Task The_mapping_is_configuration_not_code()
    {
        var options = new FoyerAuthOptions
        {
            RoleClaimType = "groups",
            RoleMap = new() { [Roles.Adult] = ["0b9c-entra-group"], [Roles.Child] = ["kids"] },
        };

        var principal = await Transform(options).TransformAsync(User(("groups", "kids")));

        Assert.Equal(["child"], principal.FindAll(Roles.ClaimType).Select(c => c.Value));
    }

    [Fact]
    public async Task Is_idempotent()
    {
        var t = Transform();
        var principal = await t.TransformAsync(await t.TransformAsync(User(("roles", "parent"))));

        Assert.Single(principal.FindAll(Roles.ClaimType));
    }

    private sealed class StaticOptions(FoyerAuthOptions value) : IOptionsMonitor<FoyerAuthOptions>
    {
        public FoyerAuthOptions CurrentValue => value;
        public FoyerAuthOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<FoyerAuthOptions, string?> listener) => null;
    }
}
