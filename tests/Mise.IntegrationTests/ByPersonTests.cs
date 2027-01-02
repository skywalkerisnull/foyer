using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Data;
using Mise.Server.Household;
using Npgsql;

namespace Mise.IntegrationTests;

/// <summary>
/// Who is who, by Foyer's ids (step 6b of keeping homes apart, ADR-0014's step 5): a home's records from before are linked by sign-in and never by name, nothing is lost or changes hands, what can't be matched
/// is asked about, and somebody whose sign-in changes keeps what's theirs.
/// </summary>
[Collection(MiseCollection.Third)]
public class ByPersonTests(MiseFixture fixture)
{
    private const string Before = "20270102055540_MiseKeptApartIndexed";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri} {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static string Id(JsonNode node) => node["id"]!.GetValue<string>();

    private static async Task<List<string>> ColumnAsync(NpgsqlDataSource data, string sql)
    {
        var all = new List<string>();
        await using var command = data.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) all.Add(reader.IsDBNull(0) ? "" : reader.GetString(0));
        return all;
    }

    private static async Task RunAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Every row of the tables 6b adds to, without what it adds: what mustn't change.</summary>
    private static async Task<List<string>> RowsAsync(NpgsqlDataSource data)
    {
        var all = new List<string>();
        foreach (var table in new[] { "people", "absences", "meal_entries", "meal_entry_eaters", "meal_votes" })
            all.AddRange(await ColumnAsync(data, $"SELECT '{table} ' || (to_jsonb(t) - ARRAY['person_id', 'created_by_person_id'] || CASE WHEN '{table}' IN ('meal_votes', 'meal_entry_eaters') THEN jsonb_build_object('person_id', to_jsonb(t) -> 'person_id') ELSE '{{}}'::jsonb END)::text FROM mise.{table} t ORDER BY 1"));
        return all;
    }

    [Fact]
    public async Task What_a_home_had_is_linked_by_sign_in_asked_about_otherwise_and_stays_with_its_person()
    {
        await using (var server = NpgsqlDataSource.Create(fixture.Database))
        await using (var make = server.CreateCommand("CREATE DATABASE by_person")) await make.ExecuteNonQueryAsync(Ct);
        var connection = new NpgsqlConnectionStringBuilder(fixture.Database) { Database = "by_person" }.ConnectionString;
        await using var home = new MiseFactory(connection, fixture.Issuer);

        async Task<HttpClient> ClientAsync(string role, string subject)
        {
            using var signedIn = await fixture.ApiClientAsync(role, subject);
            var client = home.CreateClient();
            client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
            // Foyer comes to know them, as signing in to a page would.
            await ReadAsync(await client.GetAsync("/v1/people/me/access", Ct));
            return client;
        }

        using var parent = await ClientAsync("parent", "pat-by-person");
        using var child = await ClientAsync("child", "kim-by-person");
        var pat = Id(await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/people:claim", new { }, Ct)));
        var kim = Id(await ReadAsync(await child.PostAsJsonAsync("/mise/v1/people:claim", new { }, Ct)));
        var nan = Id(await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/people", new { name = "Nan", role = "HOUSEHOLD_ROLE_CHILD", portion = 0.5, allergies = new[] { "peanut" }, dislikes = new[] { "olives" } }, Ct)));
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3).ToString("yyyy-MM-dd");
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/absences", new { personId = nan, date = day, slot = "MEAL_SLOT_LUNCH" }, Ct));
        var option = Id(await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = day, slot = "MEAL_SLOT_DINNER", note = "Soup", kind = "MEAL_KIND_NOTE", status = "MEAL_ENTRY_STATUS_CANDIDATE" }, Ct)));
        await ReadAsync(await child.PostAsJsonAsync($"/mise/v1/meal-entries/{option}:vote", new { }, Ct));

        await using var data = NpgsqlDataSource.Create(connection);
        async Task<string> HomeIdAsync(string mise) => (await ColumnAsync(data, $"SELECT person_id::text FROM mise.people WHERE id = '{mise}'")).Single();
        var (patHome, kimHome) = (await HomeIdAsync(pat), await HomeIdAsync(kim));
        // Somebody new is linked as they're made.
        Assert.NotEqual("", patHome);
        Assert.NotEqual("", kimHome);

        // As the version before left it, with a day out said by a sign-in that's nobody's now.
        async Task AsOwnerAsync(Func<MiseDbContext, Task> work) => await ModuleDatabase.AsOwnerAsync<MiseDbContext>(home.Services, "mise", work, Ct);
        await AsOwnerAsync(db => db.GetService<IMigrator>().MigrateAsync(Before, Ct));
        await RunAsync(data, $"INSERT INTO mise.absences (person_id, date, slot, note, created_by, created_at) VALUES ('{nan}', '{day}', 3, '', 'gone-sign-in', now())");
        var before = await RowsAsync(data);
        await AsOwnerAsync(db => db.Database.MigrateAsync(Ct));
        async Task FillAsync()
        {
            await using var scope = home.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PeopleByPerson>().FillAsync(Ct);
        }

        await FillAsync();
        await FillAsync();
        Assert.Equal(before, await RowsAsync(data));
        Assert.Equal((patHome, kimHome, ""), (await HomeIdAsync(pat), await HomeIdAsync(kim), await HomeIdAsync(nan)));
        Assert.Equal([patHome], await ColumnAsync(data, "SELECT DISTINCT created_by_person_id::text FROM mise.meal_entries"));
        Assert.Equal(["", patHome], (await ColumnAsync(data, "SELECT created_by_person_id::text FROM mise.absences ORDER BY slot DESC")).Order(StringComparer.Ordinal).ToList());

        // Who couldn't be matched is asked about by name, and linked only when somebody says.
        async Task<T> AboutAsync<T>(Func<IAboutPeople, Task<T>> ask)
        {
            await using var scope = home.Services.CreateAsyncScope();
            return await ask(scope.ServiceProvider.GetServices<IAboutPeople>().Single(a => a.Module == "mise"));
        }

        Assert.Equal([new PartPerson(nan, "Nan")], await AboutAsync(a => a.UnlinkedAsync(Ct)));
        var nanHome = Guid.CreateVersion7();
        await RunAsync(data, $"INSERT INTO home.people SELECT (jsonb_populate_record(p, jsonb_build_object('id', '{nanHome}', 'name', 'Nanna', 'name_key', 'nanna', 'subject', NULL))).* FROM home.people p WHERE p.id = '{patHome}'");
        Assert.False(await AboutAsync(a => a.HoldsAsync(nanHome, Ct)));
        Assert.True(await AboutAsync(a => a.LinkAsync(nan, nanHome, Ct)));
        Assert.False(await AboutAsync(a => a.LinkAsync(nan, Guid.Parse(patHome), Ct)));
        Assert.True(await AboutAsync(a => a.HoldsAsync(nanHome, Ct)));

        // A child's sign-in gets another subject: Foyer knows them, and their vote is still theirs.
        await RunAsync(data, $"UPDATE mise.meal_votes SET voter_subject = 'the-old-subject'; UPDATE mise.people SET subject = 'the-old-subject' WHERE id = '{kim}'; INSERT INTO mise.meal_votes SELECT (jsonb_populate_record(v, '{{\"voter_subject\": \"one-before-that\"}}')).* FROM mise.meal_votes v");
        Assert.Equal(kim, Id(await ReadAsync(await child.PostAsJsonAsync("/mise/v1/people:claim", new { }, Ct))));
        var week = await ReadAsync(await child.GetAsync($"/mise/v1/weeks/{day}", Ct));
        var voted = week["entries"]!.AsArray().Single(e => Id(e!) == option)!;
        Assert.True(voted["votedByMe"]!.GetValue<bool>());
        Assert.Single(voted["voterNames"]!.AsArray());

        // Two of Foyer's people made one: Mise's two are one, with every allergy, dislike and day out.
        await AboutAsync(async a => { await a.MoveAsync(nanHome, Guid.Parse(kimHome), Ct); return true; });
        await AboutAsync(async a => { await a.MoveAsync(nanHome, Guid.Parse(kimHome), Ct); return true; });
        Assert.Equal(["{peanut} {olives}"], await ColumnAsync(data, $"SELECT allergies::text || ' ' || dislikes::text FROM mise.people WHERE id = '{kim}'"));
        Assert.Empty(await ColumnAsync(data, $"SELECT id::text FROM mise.people WHERE id = '{nan}'"));
        Assert.Equal([kim, kim], await ColumnAsync(data, "SELECT person_id::text FROM mise.absences"));
    }
}
