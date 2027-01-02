using System.Net;
using Foyer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.People;

namespace Prospera.IntegrationTests;

/// <summary>Who Prospera's people are in Foyer (ADR-0014, step 6): only their own sign-in says so.</summary>
public sealed class FoyerPeopleTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Whoever_opens_Prospera_is_known_from_then_on_and_what_they_do_next_goes_by_the_version_they_got()
    {
        var (alex, subject) = await LinkedAsync();
        using var _ = alex;
        var me = (await alex.CallAsync<GetMeResponse>(HttpMethod.Get, "/prospera/v1/me")).Person;
        var home = Assert.IsType<Guid>(await HomePersonAsync(me.Id));
        Assert.Equal(home, (await WhoseAsync(subject)));
        Assert.Equal(me, (await alex.CallAsync<GetMeResponse>(HttpMethod.Get, "/prospera/v1/me")).Person);

        // Unlinked, it's nobody's.
        await alex.CallAsync<Person>(HttpMethod.Post, $"/prospera/v1/people/{me.Id}:unlink", new UnlinkPersonRequest { Id = me.Id, Version = me.Version });
        Assert.Null(await HomePersonAsync(me.Id));
    }

    [Fact]
    public async Task As_it_starts_Foyer_fills_in_whom_it_knows_and_clears_what_the_version_before_left()
    {
        var (alex, subject) = await LinkedAsync();
        using var _ = alex;
        var me = (await alex.CallAsync<GetMeResponse>(HttpMethod.Get, "/prospera/v1/me")).Person;
        var home = Assert.IsType<Guid>(await HomePersonAsync(me.Id));
        var (known, unknown) = (Guid.Parse(me.Id), Guid.NewGuid());
        // As the version before leaves them: one it knows nothing of, and one it unlinked.
        await fixture.WithDatabaseAsync(async db =>
        {
            await db.People.Where(p => p.Id == known).ExecuteUpdateAsync(s => s.SetProperty(p => p.HomePersonId, (Guid?)null), Ct);
            db.People.Add(new() { Id = unknown, DisplayName = "Gone", HomePersonId = home });
            return await db.SaveChangesAsync(Ct);
        });

        await ProsperaPeople.FillAsync(fixture.Factory.Services, Ct);

        Assert.Equal((home, null), (await HomePersonAsync(me.Id), await HomePersonAsync(unknown.ToString())));
        Assert.Equal(home, await WhoseAsync(subject));
    }

    [Fact]
    public async Task Someone_with_money_here_stays_and_two_of_them_are_never_made_one()
    {
        var (one, oneSubject) = await LinkedAsync();
        var (two, twoSubject) = await LinkedAsync();
        using var _ = one;
        using var __ = two;
        var (oneId, twoId) = ((await one.CallAsync<GetMeResponse>(HttpMethod.Get, "/prospera/v1/me")).Person.Id, (await two.CallAsync<GetMeResponse>(HttpMethod.Get, "/prospera/v1/me")).Person.Id);
        var (from, to, nobody) = (await WhoseAsync(oneSubject), await WhoseAsync(twoSubject), Guid.NewGuid());
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var about = scope.ServiceProvider.GetServices<IAboutPeople>().Single(a => a.Module == "prospera");

        Assert.True(await about.HoldsAsync(from, Ct));
        Assert.True(await about.PointsAtAsync(from, Ct));
        Assert.False(await about.HoldsAsync(nobody, Ct));
        Assert.False(await about.MayMoveAsync(from, to, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => about.MoveAsync(from, to, Ct));
        Assert.Equal((from, to), (await HomePersonAsync(oneId), await HomePersonAsync(twoId)));

        // With nothing of the second's here, the first's is theirs, and doing it twice is the same as once.
        await fixture.WithDatabaseAsync(db => db.People.Where(p => p.HomePersonId == to).ExecuteUpdateAsync(s => s.SetProperty(p => p.HomePersonId, (Guid?)null), Ct));
        Assert.True(await about.MayMoveAsync(from, to, Ct));
        await about.MoveAsync(from, to, Ct);
        await about.MoveAsync(from, to, Ct);
        Assert.Equal(to, await HomePersonAsync(oneId));
        Assert.False(await about.PointsAtAsync(from, Ct));

        // Whoever takes them out of Foyer without asking is refused by the database.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM home.people WHERE id = {to}", Ct)));
    }

    private async Task<(HttpClient Client, string Subject)> LinkedAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        var client = await fixture.ApiClientAsync(ProsperaRoles.Member, subject);
        // As if they'd opened Foyer first, which is where it gets to know them.
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var foyer = scope.ServiceProvider.GetRequiredService<Foyer.Host.Data.HomeDbContext>();
        foyer.People.Add(new() { Id = Guid.NewGuid(), Name = subject, NameKey = subject, Role = 1, Subject = subject, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        await foyer.SaveChangesAsync(Ct);
        await client.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = subject });
        return (client, subject);
    }

    private Task<Guid?> HomePersonAsync(string id) => fixture.WithDatabaseAsync(db => db.People.AsNoTracking().Where(p => p.Id == Guid.Parse(id)).Select(p => p.HomePersonId).SingleAsync(Ct));

    private async Task<Guid> WhoseAsync(string subject)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IPeople>().WhoseAsync([subject], Ct))[subject];
    }
}
