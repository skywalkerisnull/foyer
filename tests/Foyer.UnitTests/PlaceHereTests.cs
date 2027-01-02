using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Foyer.UnitTests;

public class PlaceHereTests
{
    private static readonly DateOnly Today = new(2027, 3, 4);

    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) => new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    private static PlaceHere Here(FoyerAuthOptions? options = null, params (string Key, string Value)[] files) =>
        new(new StaticOptions(options ?? new FoyerAuthOptions()), new ConfigurationBuilder().AddInMemoryCollection(files.Select(f => KeyValuePair.Create(f.Key, (string?)f.Value))).Build(), null!, null!, TimeProvider.System);

    private static string[] RolesOf(ClaimsPrincipal user) => [.. user.FindAll(Roles.ClaimType).Select(c => c.Value)];

    /// <summary>A token of Foyer's own that said it would be one somebody got something into. With another provider it's the files that say which claim counts.</summary>
    [Fact]
    public void Foyers_own_accounts_leave_it_to_the_home_whatever_their_token_says()
    {
        var options = new FoyerAuthOptions { RoleClaimType = "roles", RoleMap = new() { [Roles.Adult] = ["grown"] } };
        foreach (var user in new[] { User(("sub", "a")), User(("sub", "a"), ("roles", "grown")), User(("sub", "a"), (Roles.ClaimType, Roles.Adult)) })
            Assert.Equal(TokenSays.LeftToTheHome, Here(options, ("Auth:Own", "true")).Said(user));
        Assert.Equal(TokenSays.Adult, Here(options, ("Auth:Own", "true"), ("Auth:Authority", "https://login.example")).Said(User(("sub", "a"), ("roles", "grown"))));
        Assert.Empty(RolesOf(Here(options, ("Auth:Own", "true")).Unasked(User(("sub", "a"), (Roles.ClaimType, Roles.Adult)))));
    }

    /// <summary>The lower of the two, for each pair. What's in <see cref="TokenSays"/> and the kinds of membership is all here.</summary>
    [Theory]
    [InlineData(MembershipEntity.Adult, "Adult", Roles.Adult)]
    [InlineData(MembershipEntity.Adult, "Child", Roles.Child)]
    [InlineData(MembershipEntity.Adult, "LeftToTheHome", Roles.Adult)]
    [InlineData(MembershipEntity.Child, "Adult", Roles.Child)]
    [InlineData(MembershipEntity.Child, "Child", Roles.Child)]
    [InlineData(MembershipEntity.Child, "LeftToTheHome", Roles.Child)]
    [InlineData(MembershipEntity.Guest, "Adult", null)]
    [InlineData(MembershipEntity.Guest, "Child", null)]
    [InlineData(MembershipEntity.Guest, "LeftToTheHome", null)]
    [InlineData(MembershipEntity.Adult, "Nobody", null)]
    [InlineData(MembershipEntity.Child, "Nobody", null)]
    public void The_lower_of_the_membership_and_the_sign_in_holds(short kind, string said, string? role)
    {
        var says = Enum.Parse<TokenSays>(said);
        Assert.Equal(role, PlaceHere.RoleOf(says, true, new(kind, null), Today));
        // The last day is still theirs, and the next isn't.
        Assert.Equal(role, PlaceHere.RoleOf(says, true, new(kind, Today), Today));
        Assert.Null(PlaceHere.RoleOf(says, true, new(kind, Today.AddDays(-1)), Today));
        // Somebody here with no membership isn't in.
        Assert.Null(PlaceHere.RoleOf(says, true, null, Today));
    }

    [Theory]
    [InlineData("Adult", Roles.Adult)]
    [InlineData("Child", Roles.Child)]
    [InlineData("Nobody", null)]
    [InlineData("LeftToTheHome", null)]
    public void Who_isnt_anybody_here_yet_is_what_the_provider_says_and_an_account_of_foyers_own_is_nobody(string said, string? role) =>
        Assert.Equal(role, PlaceHere.RoleOf(Enum.Parse<TokenSays>(said), false, null, Today));

    [Fact]
    public void The_provider_says_it_in_its_own_words_by_configuration()
    {
        Assert.Equal(TokenSays.Adult, Here().Said(User(("roles", "parent"))));
        Assert.Equal(TokenSays.Adult, Here().Said(User(("roles", "child"), ("roles", "parent"))));
        Assert.Equal(TokenSays.Child, Here().Said(User(("roles", "child"))));
        Assert.Equal(TokenSays.Nobody, Here().Said(User(("roles", "admin"), ("groups", "parent"))));
        var options = new FoyerAuthOptions { RoleClaimType = "groups", RoleMap = new() { [Roles.Adult] = ["0b9c-entra-group"], [Roles.Child] = ["kids"] } };
        Assert.Equal(TokenSays.Child, Here(options).Said(User(("groups", "kids"))));
    }

    /// <summary>A session from the version before has the role in its cookie, and a provider may send a claim by any name.</summary>
    [Fact]
    public async Task A_role_that_came_from_outside_counts_for_nothing()
    {
        Assert.Empty(RolesOf(await Here().InHomeAsync(User(("sub", "s1"), (Roles.ClaimType, Roles.Adult)), TestContext.Current.CancellationToken)));
        Assert.Equal([Roles.Child], RolesOf(Here().Unasked(User(("sub", "s1"), ("roles", "child"), (Roles.ClaimType, Roles.Adult)))));
    }

    [Fact]
    public void What_it_was_given_is_left_as_it_was()
    {
        var user = User(("sub", "s1"), ("roles", "parent"));
        Assert.Equal([Roles.Adult], RolesOf(Here().Unasked(user)));
        Assert.Empty(RolesOf(user));
    }

    private sealed class StaticOptions(FoyerAuthOptions value) : IOptionsMonitor<FoyerAuthOptions>
    {
        public FoyerAuthOptions CurrentValue => value;
        public FoyerAuthOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<FoyerAuthOptions, string?> listener) => null;
    }
}
