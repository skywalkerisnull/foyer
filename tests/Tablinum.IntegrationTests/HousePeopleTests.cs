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
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("tablinum").Services.CreateAsyncScope();
        var people = (await scope.ServiceProvider.GetRequiredService<IPeople>().AllAsync(Ct)).Everyone;
        var (from, to) = (people[1].Id, people[0].Id);
        await adult.JobAsync(await adult.ThingAsync());
        var db = scope.ServiceProvider.GetRequiredService<TablinumDbContext>();
        await db.Jobs.ExecuteUpdateAsync(j => j.SetProperty(x => x.PersonId, from), Ct);
        // Both take turns with the bins, and the first put them out.
        db.AddRange(new BinTurnEntity { Place = 0, PersonId = from, Since = new(2026, 11, 30) }, new BinTurnEntity { Place = 1, PersonId = to, Since = new(2026, 11, 30) }, new BinsOutEntity { Day = new(2026, 12, 7), OutBy = from, InBy = from });
        await db.SaveChangesAsync(Ct);

        var about = scope.ServiceProvider.GetServices<IAboutPeople>().Single(a => a.Module == TablinumModule.Id);
        Assert.False(await about.HoldsAsync(from, Ct));
        Assert.True(await about.PointsAtAsync(from, Ct));
        await about.MoveAsync(from, to, Ct);
        await about.MoveAsync(from, to, Ct);
        Assert.False(await about.PointsAtAsync(from, Ct));
        Assert.Equal([to], await db.Jobs.AsNoTracking().Select(j => j.PersonId!.Value).ToListAsync(Ct));
        Assert.Equal([(1, to)], (await db.BinTurns.AsNoTracking().ToListAsync(Ct)).Select(t => (t.Place, t.PersonId)));
        var bins = await db.Set<BinsOutEntity>().AsNoTracking().SingleAsync(Ct);
        Assert.Equal((to, to), (bins.OutBy, bins.InBy));
        // The foreign keys are in the migrations, and not in the model: each has its line, twice while the old key without the home is there.
        var keys = await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT c.relname || '.' || a.attname AS "Value" FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = ANY (k.conkey) AND a.attname <> 'household_id'
            WHERE k.contype = 'f' AND k.confrelid = 'home.people'::regclass AND c.relnamespace = 'tablinum'::regnamespace
            """).ToListAsync(Ct);
        Assert.Equal(keys.Order(StringComparer.Ordinal), HousePeople.Naming(db).Select(c => c.ToString()).Order(StringComparer.Ordinal));
    }
}
