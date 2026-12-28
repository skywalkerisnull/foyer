using Foyer;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tablinum.Data;

namespace Tablinum.IntegrationTests;

/// <summary>What the house says when two people are made one, or someone is removed (ADR-0014).</summary>
public class HousePeopleTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Jobs_and_work_become_the_others_and_doing_it_twice_is_the_same()
    {
        await using var foyer = await House.StartAsync(services, false);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        foreach (var api in new[] { adult, child }) (await api.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        await using var scope = foyer.Of("tablinum").Services.CreateAsyncScope();
        var people = (await scope.ServiceProvider.GetRequiredService<IPeople>().AllAsync(Ct)).Everyone;
        var (from, to) = (people[1].Id, people[0].Id);
        await adult.JobAsync(await adult.ThingAsync());
        var db = scope.ServiceProvider.GetRequiredService<TablinumDbContext>();
        await db.Jobs.ExecuteUpdateAsync(j => j.SetProperty(x => x.PersonId, from), Ct);

        var about = scope.ServiceProvider.GetServices<IAboutPeople>().Single(a => a.Module == TablinumModule.Id);
        Assert.False(await about.HoldsAsync(from, Ct));
        Assert.True(await about.PointsAtAsync(from, Ct));
        await about.MoveAsync(from, to, Ct);
        await about.MoveAsync(from, to, Ct);
        Assert.False(await about.PointsAtAsync(from, Ct));
        Assert.Equal([to], await db.Jobs.AsNoTracking().Select(j => j.PersonId!.Value).ToListAsync(Ct));
    }
}
