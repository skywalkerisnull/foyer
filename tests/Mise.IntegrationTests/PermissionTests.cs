using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Mise.Server.Auth;

namespace Mise.IntegrationTests;

/// <summary>Mise's permissions (ADR-0007), each given to a child by itself: it lets them do its own things and no others.</summary>
[Collection(MiseCollection.Name)]
public class PermissionTests(MiseFixture mise)
{
    private static readonly (string Permission, string Address, object Body)[] Asked =
    [
        ("mise.plan", "/mise/v1/saved-meals", new { }),
        ("mise.recipes", "/mise/v1/recipes", new { }),
        ("mise.shopping", "/mise/v1/product-links", new { }),
        ("mise.freezer", "/mise/v1/freezer-batches", new { }),
        ("mise.kitchen", "/mise/v1/people", new { }),
    ];

    [Fact]
    public async Task Each_lets_a_child_do_its_own_things_and_no_others()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parent = await mise.ApiClientAsync("parent");
        foreach (var given in Asked)
        {
            using var child = await mise.ApiClientAsync("child", "permission-" + given.Permission);
            var id = (await child.GetFromJsonAsync<JsonElement>("/v1/people/me/access", ct)).GetProperty("personId").GetString();
            (await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { [given.Permission] = true } }, ct)).EnsureSuccessStatusCode();
            foreach (var (permission, address, body) in Asked)
            {
                // Nothing filled in: someone allowed is told what's missing, which changes nothing.
                var answer = await child.PostAsJsonAsync(address, body, ct);
                Assert.True((permission == given.Permission ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden) == answer.StatusCode, $"With {given.Permission}, {address} answered {(int)answer.StatusCode}");
            }
        }
    }

    /// <summary>A policy nobody has heard of fails only when it's asked for, so every one named is checked here.</summary>
    [Fact]
    public void Every_policy_the_api_names_is_one_there_is_and_each_permission_is_used()
    {
        var used = typeof(MisePolicies).Assembly.GetTypes().Where(t => t.Name.EndsWith("GrpcService", StringComparison.Ordinal) || t.Name.Contains("SavedMeal", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttributes<AuthorizeAttribute>()).Select(a => a.Policy).ToHashSet();
        Assert.Equal(MisePolicies.All.Select(p => p.Id).Order(), used.Where(p => p != MisePolicies.Member).OfType<string>().Order());
    }
}
