using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Tests;

/// <summary><see cref="IPeople"/> as a part asks it, in the front's container and in its own.</summary>
public sealed class PeopleForPartsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_part_is_told_who_there_is_who_is_asking_and_when_it_changes(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        await foyer.SignInAsync("sam");
        using var api = await foyer.ApiAsync("parent");
        var added = await (await api.PostAsJsonAsync("/v1/people", new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD", colour = 4, birthYear = 2024, neverSignsIn = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        async Task<(HomePeople People, HomePerson? Me)> AskAsync(string subject)
        {
            await using var scope = foyer.Of("alpha").Services.CreateAsyncScope();
            var people = scope.ServiceProvider.GetRequiredService<IPeople>();
            return (await people.AllAsync(Ct), await people.MeAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], "test")), Ct));
        }

        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var find = data.CreateCommand("SELECT subject FROM home.people WHERE name = 'sam'");
        var sams = (string)(await find.ExecuteScalarAsync(Ct))!;

        var (before, me) = await AskAsync(sams);
        var robin = Assert.Single(before.Everyone, p => p.Name == "Robin");
        Assert.Equal((added.GetProperty("id").GetString(), 4, PersonKind.Child, 2024, false), (robin.Id.ToString(), robin.Colour, robin.Kind, robin.BirthYear, robin.SignsIn));
        Assert.Equal(("sam", PersonKind.Adult, true), (me!.Name, me.Kind, me.SignsIn));
        // Adults first, as on the People page.
        Assert.Equal("Robin", before.Everyone[^1].Name);
        Assert.Null((await AskAsync("nobody")).Me);
        Assert.Equal(before.Version, (await AskAsync(sams)).People.Version);

        (await api.PutAsJsonAsync("/v1/people/" + robin.Id, new { name = "Robyn", role = "HOUSEHOLD_ROLE_CHILD" }, Ct)).EnsureSuccessStatusCode();
        var after = (await AskAsync(sams)).People;
        Assert.NotEqual(before.Version, after.Version);
        Assert.Equal("Robyn", after.Find(robin.Id)!.Name);
        Assert.Null(after.Find(null));

        // For a part that wrote down subjects: whose they are, now or at first, and nothing of one that's nobody's.
        await using var scope = foyer.Of("alpha").Services.CreateAsyncScope();
        var all = scope.ServiceProvider.GetRequiredService<IPeople>();
        var sam = after.Everyone.Single(p => p.Name == "sam").Id;
        Assert.Equal([new(sams, sam)], await all.WhoseAsync([sams, sams, "nobody"], Ct));
        await using var moved = data.CreateCommand("UPDATE home.people SET subject = 'another' WHERE name = 'sam'");
        await moved.ExecuteNonQueryAsync(Ct);
        Assert.Equal([new("another", sam), new(sams, sam)], (await all.WhoseAsync(["another", sams], Ct)).OrderByDescending(s => s.Key == "another"));
        Assert.Empty(await all.WhoseAsync([], Ct));
    }
}
