using System.Net.Http.Json;
using Foyer.Chores;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>The installation's own rows, in tables of their own (ADR-0028, step 5): the same as in the old ones whoever writes them, until the version before is done with.</summary>
public sealed class SplitInTwoTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What's in one and not in the other, each way. Only a version may differ: each table counts its own.</summary>
    private const string Differences = """
        WITH was AS (
            SELECT 'part' AS kind, to_jsonb(p) - 'is_on' - 'adults_only' - 'let_in_only' AS what FROM home.parts p
            UNION ALL SELECT 'value', to_jsonb(v) - 'id' - 'person_id' - 'subject' - 'said_on' - 'version' FROM home.setting_values v WHERE level < 4
            UNION ALL SELECT 'change', to_jsonb(c) - 'person_id' - 'subject' FROM home.setting_changes c WHERE level < 4
            UNION ALL SELECT 'mark', jsonb_build_object('id', id, 'value', value) FROM home.settings WHERE id = 'home.gateway_for'),
        now AS (
            SELECT 'part' AS kind, to_jsonb(p) AS what FROM home.running_parts p
            UNION ALL SELECT 'value', to_jsonb(v) - 'version' FROM home.server_setting_values v
            UNION ALL SELECT 'change', to_jsonb(c) - 'copy_of' || jsonb_build_object('id', c.copy_of) FROM home.server_setting_changes c
            UNION ALL SELECT 'mark', to_jsonb(m) FROM home.server_marks m WHERE m.id = 'home.gateway_for')
        SELECT concat_ws(E'\n', (SELECT string_agg('Only in the old: ' || kind || ' ' || what, E'\n') FROM (SELECT * FROM was EXCEPT ALL SELECT * FROM now) a),
            (SELECT string_agg('Only in the new: ' || kind || ' ' || what, E'\n') FROM (SELECT * FROM now EXCEPT ALL SELECT * FROM was) b))
        """;

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new ChoresPart()], null);

    private static async Task<object?> AskAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct) is var said && said is DBNull ? null : said;
    }

    private static async Task SameAsync(string database) => Assert.Equal("", await AskAsync(database, Differences));

    private static SettingsReader Reader(Arrangement foyer, string part) => foyer.Of(part).Services.GetRequiredService<SettingsReader>();

    private static async Task UntilAsync(Func<bool> right)
    {
        for (var i = 0; i < 60 && !right(); i++) await Task.Delay(100, Ct);
        Assert.True(right());
    }

    /// <summary>Every setting there is, said at both of the levels this moves, and then half taken back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_say_the_same_for_every_setting_and_level(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var alex = await foyer.SignInAsync("alex");
        await SameAsync(foyer.Database);
        var by = (Guid)(await AskAsync(foyer.Database, "SELECT id FROM home.people WHERE subject = 'alex'"))!;
        var who = new Asker(Standing.Adult, Runs: true, IsAssistant: false, new HashSet<string>(), by);
        var (writer, reader) = (foyer.Front.Services.GetRequiredService<HouseholdSettings>(), Reader(foyer, "foyer"));
        var settings = foyer.Front.Services.GetRequiredService<ModuleSet>().Settings.Select(s => s.Setting).ToList();
        var said = new List<Setting>();
        foreach (var setting in settings)
        {
            var value = setting.Choices is { Count: > 0 } some ? some[^1].Value : reader.Work(setting, Whom.Platform).Value;
            foreach (var at in new[] { From.Platform, From.Household })
            {
                // One that can't be said there, or not as this, is left alone: the rules are others' to test.
                try { await writer.WriteAsync([SettingChange.Value(setting.Id, at, value)], who, Ct); }
                catch (SettingRefusedException) { continue; }
                if (at == From.Platform) said.Add(setting);
            }
        }

        Assert.True(said.Count > 10, $"Only {said.Count} could be said for all of Foyer.");
        await SameAsync(foyer.Database);
        Assert.Equal((long)said.Count, await AskAsync(foyer.Database, "SELECT count(*) FROM home.server_setting_values WHERE level = 3 AND coalesce(value, fixed_at) IS NOT NULL"));
        foreach (var setting in said.Where((_, i) => i % 2 == 0)) await writer.WriteAsync([SettingChange.Value(setting.Id, From.Platform, null)], who, Ct);
        await SameAsync(foyer.Database);

        // And each container reads from the new just what the old has.
        foreach (var part in new[] { "foyer", "alpha", "chores" })
        {
            await UntilAsync(() => said.All(s => Reader(foyer, part).Kept.Says(s.Id, From.Platform) == reader.Kept.Says(s.Id, From.Platform)));
            Assert.All(said.Where((_, i) => i % 2 == 0), s => Assert.Null(Reader(foyer, part).Kept.Says(s.Id, From.Platform)?.Value));
        }

        // A part that stops says so, and whoever is gone is nobody in both.
        await foyer.StopOneAsync(split ? "alpha" : "foyer");
        await SameAsync(foyer.Database);
        await AskAsync(foyer.Database, $"UPDATE home.setting_values SET changed_by = NULL WHERE changed_by = '{by}'; UPDATE home.setting_changes SET changed_by = NULL WHERE changed_by = '{by}'");
        await SameAsync(foyer.Database);
        Assert.Equal(0L, await AskAsync(foyer.Database, "SELECT count(*) FROM home.server_setting_values WHERE changed_by IS NOT NULL"));
    }

    /// <summary>The version before, as it writes them: it knows nothing of the new tables.</summary>
    [Fact]
    public async Task What_the_version_before_says_is_taken_up_while_both_run()
    {
        await using var foyer = await StartAsync(split: true);
        foreach (var value in new[] { "5", "7" })
        {
            await AskAsync(foyer.Database, $"""
                BEGIN;
                UPDATE home.settings_version SET version = version + 1 WHERE id = 1;
                INSERT INTO home.setting_values (setting, level, subject, value, locked, version, changed_at) SELECT 'alpha.seats', 3, '', '{value}', false, version, now() FROM home.settings_version
                    ON CONFLICT (setting, level, person_id, subject) DO UPDATE SET value = excluded.value, version = excluded.version, changed_at = excluded.changed_at;
                INSERT INTO home.setting_changes (setting, level, subject, value, locked, at) VALUES ('alpha.seats', 3, '', '{value}', false, now());
                COMMIT
                """);
            foreach (var part in new[] { "foyer", "alpha", "chores" }) await UntilAsync(() => Reader(foyer, part).Kept.Says("alpha.seats", From.Platform)?.Value == value);
            await SameAsync(foyer.Database);
        }

        // A home's own moves nothing of the installation's.
        var turn = await AskAsync(foyer.Database, "SELECT version FROM home.server_settings_version");
        using var parent = await foyer.ApiAsync("parent");
        (await parent.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "4" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(turn, await AskAsync(foyer.Database, "SELECT version FROM home.server_settings_version"));
        Assert.Equal(0L, await AskAsync(foyer.Database, "SELECT count(*) FROM home.server_setting_values WHERE level > 3"));
    }

    [Fact]
    public async Task What_was_there_is_brought_over()
    {
        var database = await services.NewDatabaseAsync();
        await using var db = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", "home")).Options);
        var all = db.Database.GetMigrations().ToList();
        var split = all.FindIndex(m => m.EndsWith("_SplitInTwo", StringComparison.Ordinal));
        await db.GetService<IMigrator>().MigrateAsync(all[split - 1], Ct);
        await AskAsync(database, """
            INSERT INTO home.parts (id, is_on, adults_only, features, files, seen_at) VALUES ('alpha', false, true, '{one,two}', 'abc', now()), ('beta', true, false, '{}', '', NULL);
            INSERT INTO home.settings_version (id, version, began) VALUES (1, 41, gen_random_uuid());
            INSERT INTO home.setting_values (setting, level, subject, value, locked, version, fixed_at, choices) VALUES ('a.one', 2, '', '1', true, 3, NULL, NULL), ('a.one', 3, '', NULL, false, 40, '2', '{2,3}'), ('a.one', 4, '', '3', false, 41, NULL, NULL);
            INSERT INTO home.setting_changes (setting, level, subject, value, locked, at) VALUES ('a.one', 3, '', '2', true, now()), ('a.one', 4, '', '3', false, now()), ('a.one', 3, '', '1', false, now());
            INSERT INTO home.settings (id, value) VALUES ('home.gateway_for', 'here'), ('a.one', '3')
            """);
        await db.GetService<IMigrator>().MigrateAsync(all[split], Ct);
        await SameAsync(database);
        Assert.Equal("2 2 2 1 41", await AskAsync(database, "SELECT concat_ws(' ', (SELECT count(*) FROM home.running_parts), (SELECT count(*) FROM home.server_setting_values), (SELECT count(*) FROM home.server_setting_changes), (SELECT count(*) FROM home.server_marks), (SELECT version FROM home.server_settings_version))"));
        // In the order they were made, which is how the one before is found.
        Assert.Equal("2,1", await AskAsync(database, "SELECT string_agg(value, ',' ORDER BY id) FROM home.server_setting_changes"));
        // Changed, taken away and emptied, they still say the same.
        foreach (var change in new[]
                 {
                     "UPDATE home.setting_values SET value = '9' WHERE level = 2", "DELETE FROM home.setting_values WHERE level = 2", "DELETE FROM home.settings", "UPDATE home.parts SET instance = gen_random_uuid()", "DELETE FROM home.parts WHERE id = 'beta'",
                     "TRUNCATE home.settings_version, home.setting_values, home.setting_changes",
                 })
        {
            await AskAsync(database, change);
            await SameAsync(database);
        }

        // Back to where it was, and on again, with the old ones untouched.
        var parts = await AskAsync(database, "SELECT string_agg(p::text, ';') FROM home.parts p");
        await db.GetService<IMigrator>().MigrateAsync(all[split - 1], Ct);
        await AskAsync(database, "UPDATE home.parts SET files = files");
        await db.GetService<IMigrator>().MigrateAsync(all[split], Ct);
        Assert.Equal(parts, await AskAsync(database, "SELECT string_agg(p::text, ';') FROM home.parts p"));
        await SameAsync(database);
    }
}
