using System.Net.Http.Json;
using Foyer;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>Who was told and who is waiting, by person and no longer by sign-in (step 6b of keeping homes apart).</summary>
public sealed class SignInRowsTests(Services services)
{
    private const string Waits = "/potager/v1/spray-waits", Outlook = "/potager/v1/spray-outlook";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SqlAsync(Arrangement foyer, string sql)
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>The version before wrote a sign-in alone, and may again if someone goes back to it.</summary>
    [Fact]
    public async Task What_the_version_before_wrote_is_theirs_as_foyer_starts_and_is_had_once()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        (await api.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        var (people, rows, db) = (scope.ServiceProvider.GetRequiredService<IPeople>(), scope.ServiceProvider.GetRequiredService<SignInRows>(), scope.ServiceProvider.GetRequiredService<PotagerDbContext>());
        var me = (await people.AllAsync(Ct)).Everyone.Single().Id;
        // They've had two sign-ins, and were told by both.
        await SqlAsync(foyer, """
            CREATE TEMP TABLE was AS SELECT subject FROM home.people;
            UPDATE home.people SET subject = 'second';
            INSERT INTO potager.frost_nights (night, subject, called_off, again) SELECT DATE '2026-07-01' + n, s, false, false FROM generate_series(1, 2) n, (SELECT subject FROM was UNION ALL VALUES ('second'), ('nobody')) w (s);
            INSERT INTO potager.sow_notices (plant_id, subject, from_on, last_weeks) SELECT (SELECT min(id::text)::uuid FROM potager.plants), s, DATE '2026-09-01', false FROM (SELECT subject FROM was UNION ALL VALUES ('second'), ('nobody')) w (s);
            INSERT INTO potager.spray_waits (id, subject, until) SELECT gen_random_uuid(), s, now() + interval '5 days' FROM (SELECT subject FROM was UNION ALL VALUES ('second'), ('nobody')) w (s);
            """);

        for (var i = 0; i < 2; i++) await rows.FillAsync(people, Ct);
        Assert.Equal([(new(2026, 7, 2), me), (new(2026, 7, 3), me)], (await db.FrostNights.AsNoTracking().Where(n => n.PersonId != null).OrderBy(n => n.Night).ToListAsync(Ct)).Select(n => (n.Night, n.PersonId!.Value)));
        Assert.Equal(me, (await db.SowNotices.AsNoTracking().SingleAsync(n => n.PersonId != null, Ct)).PersonId);
        Assert.Equal([me, me], (await db.SprayWaits.AsNoTracking().Where(w => w.PersonId != null).ToListAsync(Ct)).Select(w => w.PersonId!.Value));
        // One that's nobody's is left as it is.
        Assert.Equal((2, 1, 1), (await db.FrostNights.CountAsync(n => n.PersonId == null, Ct), await db.SowNotices.CountAsync(n => n.PersonId == null, Ct), await db.SprayWaits.CountAsync(w => w.PersonId == null, Ct)));
    }

    [Fact]
    public async Task What_someone_waits_for_is_theirs_whatever_their_sign_in_is_now()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        using var other = await foyer.ApiAsync("child");
        // Asked before Foyer knew whose the sign-in is: theirs once it does.
        var early = (string)(await api.AddAsync(Waits, new { }))["id"]!;
        (await api.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(early, (string)Assert.Single((await api.ReadAsync(Outlook)).All("waits"))!["id"]!);
        var wait = (string)(await api.AddAsync(Waits, new { }))["id"]!;
        // Written by a sign-in they had before, which is somebody else's by now.
        await SqlAsync(foyer, "UPDATE potager.spray_waits SET subject = 'before'");
        Assert.Equal(wait, (string)Assert.Single((await api.ReadAsync(Outlook)).All("waits"))!["id"]!);
        Assert.Equal(wait, (string)(await api.AddAsync(Waits, new { }))["id"]!);
        Assert.Single((await api.ReadAsync(Outlook)).All("waits"));
        Assert.Empty((await other.ReadAsync(Outlook)).All("waits"));
        (await api.DeleteAsync($"{Waits}/{wait}", Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await api.ReadAsync(Outlook)).All("waits"));
    }

    [Fact]
    public async Task A_sign_in_that_was_anothers_doesnt_take_what_was_theirs()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        foreach (var who in new[] { "parent", "child" })
        {
            using var api = await foyer.ApiAsync(who);
            (await api.GetAsync("/v1/people/me/access", Ct)).EnsureSuccessStatusCode();
        }

        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        var (rows, db) = (scope.ServiceProvider.GetRequiredService<SignInRows>(), scope.ServiceProvider.GetRequiredService<PotagerDbContext>());
        var people = (await scope.ServiceProvider.GetRequiredService<IPeople>().AllAsync(Ct)).Everyone;
        var (first, second) = (people[0].Id, people[1].Id);
        db.Add(new FrostNightEntity { Night = new(2026, 7, 1), PersonId = first, Subject = "shared" });
        db.Add(new SprayWaitEntity { Id = Guid.CreateVersion7(), PersonId = first, Subject = "shared", Until = DateTimeOffset.UtcNow.AddDays(1) });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        await rows.BeforeWritingAsync("shared", second, Ct);
        db.Add(new FrostNightEntity { Night = new(2026, 7, 1), PersonId = second, Subject = "shared" });
        db.Add(new SprayWaitEntity { Id = Guid.CreateVersion7(), PersonId = second, Subject = "shared", Until = DateTimeOffset.UtcNow.AddDays(1) });
        await db.SaveChangesAsync(Ct);
        Assert.Equal(new[] { first, second }.Order(), (await db.FrostNights.AsNoTracking().Select(n => n.PersonId!.Value).ToListAsync(Ct)).Order());
        Assert.Equal(new[] { first, second }.Order(), (await db.SprayWaits.AsNoTracking().Select(w => w.PersonId!.Value).ToListAsync(Ct)).Order());
    }
}
