using Foyer;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>What the garden says when two people are made one, or someone is removed (ADR-0014).</summary>
public class GardenPeopleTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Who_did_a_job_becomes_the_other_and_doing_it_twice_is_the_same()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        foreach (var who in new[] { "parent", "child" })
        {
            using var api = await foyer.ApiAsync(who);
            (await api.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        }

        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        var people = (await scope.ServiceProvider.GetRequiredService<IPeople>().AllAsync(Ct)).Everyone;
        var (from, to) = (people[1].Id, people[0].Id);
        var db = scope.ServiceProvider.GetRequiredService<PotagerDbContext>();
        db.Add(new JobTickEntity { Kind = 1, About = Guid.CreateVersion7(), DoneOn = new(2026, 12, 1), DoneBy = from });
        var bed = new BedEntity { Id = Guid.CreateVersion7(), Name = "Box", NameKey = "box", Kind = 1, AddedOn = new(2026, 12, 1), UpdatedAt = DateTimeOffset.UtcNow };
        db.Add(new FillEntity { Id = Guid.CreateVersion7(), Bed = bed, FilledAt = DateTimeOffset.UtcNow, FactorBefore = 1, FactorAfter = 1, FilledBy = from });
        db.Add(new ChoreEntity { Id = Guid.CreateVersion7(), Kind = 1, Name = "Mow", StartedOn = new(2026, 12, 1), UpdatedAt = DateTimeOffset.UtcNow, PersonId = from });
        await db.SaveChangesAsync(Ct);

        var about = scope.ServiceProvider.GetServices<IAboutPeople>().Single(a => a.Module == PotagerModule.Id);
        Assert.False(await about.HoldsAsync(from, Ct));
        Assert.True(await about.PointsAtAsync(from, Ct));
        await about.MoveAsync(from, to, Ct);
        await about.MoveAsync(from, to, Ct);
        Assert.False(await about.PointsAtAsync(from, Ct));
        Assert.Equal([to], await db.Set<FillEntity>().AsNoTracking().Select(f => f.FilledBy!.Value).ToListAsync(Ct));
        Assert.Equal([to], await db.Set<JobTickEntity>().AsNoTracking().Select(t => t.DoneBy!.Value).ToListAsync(Ct));
        Assert.Equal([to], await db.Set<ChoreEntity>().AsNoTracking().Select(c => c.PersonId!.Value).ToListAsync(Ct));
    }
}
