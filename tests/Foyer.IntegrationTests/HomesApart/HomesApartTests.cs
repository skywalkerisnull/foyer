using System.Text.RegularExpressions;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>
/// Whose everything is, a home's or the installation's (ADR-0028). Each test finds what there is and holds it against <see cref="Whose"/>: something new that nobody has given an answer fails here, and not the day one
/// home sees another's. What's gone comes off its list too, so the lists stay true.
/// </summary>
public sealed partial class HomesApartTests(Found found, Services services) : IClassFixture<Found>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Same(IEnumerable<string> there, IEnumerable<string> answered, string list)
    {
        var (have, said) = (there.ToHashSet(StringComparer.Ordinal), answered.ToList());
        var (unsaid, gone) = (have.Except(said).Order(StringComparer.Ordinal).ToList(), said.Except(have).Order(StringComparer.Ordinal).ToList());
        Assert.True(said.Distinct().Count() == said.Count, $"Twice in Whose.{list}: {string.Join(", ", said.GroupBy(s => s).Where(g => g.Count() > 1).Select(g => g.Key))}");
        Assert.True(unsaid.Count == 0, $"New, and nobody has said whose it is. Say so in Whose.{list}: {string.Join(", ", unsaid)}");
        Assert.True(gone.Count == 0, $"Not there any more, so take it off Whose.{list}: {string.Join(", ", gone)}");
    }

    [Fact]
    public void Every_table_is_a_homes_or_the_installations()
    {
        var listed = (string[])[.. Whose.Installations.Keys, .. Whose.Both.Keys, .. Whose.NotYetTables, .. Whose.OldKeyTables];
        var apart = found.Catalogue.Tables.Except(listed).ToList();
        var above = Whose.Installations.Keys.ToHashSet();
        // One on no list has to be kept apart already, as a new one made with the home in it is.
        var lacking = apart.Concat(Whose.OldKeyTables).SelectMany(t => found.Catalogue.Lacks(t, above)).ToList();
        Assert.True(lacking.Count == 0, $"Not kept apart, and not on a list (Whose.Installations with why, or Whose.NotYet):\n{string.Join('\n', lacking)}");
        var beside = apart.SelectMany(t => found.Catalogue.OldBeside(t, above)).ToList();
        Assert.True(beside.Count == 0, $"Kept apart, with an old key still beside the new: on to Whose.OldKeys:\n{string.Join('\n', beside)}");
        Same(found.Catalogue.Tables, [.. apart, .. listed], "Installations, Both, NotYet or OldKeys");
        var done = Whose.NotYetTables.Where(t => !found.Catalogue.Lacks(t, above).Any()).ToList();
        Assert.True(done.Count == 0, $"Has the home everywhere by now, so take it off Whose.NotYet: {string.Join(", ", done)}");
        var gone = Whose.OldKeyTables.Where(t => !found.Catalogue.OldBeside(t, above).Any()).ToList();
        Assert.True(gone.Count == 0, $"Its old keys are gone, so take it off Whose.OldKeys: {string.Join(", ", gone)}");
    }

    /// <summary>An id is taken for somebody's, and so for one home's. One that's written into the table is every home's.</summary>
    [Fact]
    public void Keys_that_are_the_same_in_every_home_are_known() =>
        Same(found.Catalogue.Fixed.Select(f => f.Table).Distinct().Where(t => !Whose.Installations.ContainsKey(t) && !Whose.Both.ContainsKey(t)), Whose.FixedKeys.Keys, nameof(Whose.FixedKeys));

    /// <summary>The rule itself, on tables that break it one way each: it decides who comes off the list.</summary>
    [Fact]
    public async Task A_table_is_kept_apart_only_with_the_home_in_all_that_could_let_two_meet()
    {
        await using var data = NpgsqlDataSource.Create(await services.NewDatabaseAsync());
        await using (var make = data.CreateCommand("""
            CREATE SCHEMA t; CREATE TABLE t.homes (id uuid PRIMARY KEY);
            CREATE TABLE t.good (id uuid PRIMARY KEY, household_id uuid NOT NULL REFERENCES t.homes, name text NOT NULL, UNIQUE (household_id, id), UNIQUE (household_id, name));
            CREATE TABLE t.child (id int GENERATED ALWAYS AS IDENTITY PRIMARY KEY, household_id uuid NOT NULL, good_id uuid, day date, FOREIGN KEY (household_id, good_id) REFERENCES t.good (household_id, id) ON DELETE SET NULL (good_id), UNIQUE (good_id, day));
            CREATE TABLE t.none (id uuid PRIMARY KEY); CREATE TABLE t.maybe (id uuid PRIMARY KEY, household_id uuid);
            CREATE TABLE t.named (household_id uuid NOT NULL, name text PRIMARY KEY);
            CREATE TABLE t.missing (household_id uuid NOT NULL, good_id uuid, UNIQUE NULLS NOT DISTINCT (good_id));
            CREATE TABLE t.points (household_id uuid NOT NULL, good_id uuid REFERENCES t.good);
            CREATE TABLE t.clears (household_id uuid NOT NULL, good_id uuid, FOREIGN KEY (household_id, good_id) REFERENCES t.good (household_id, id) ON DELETE SET NULL);
            CREATE TABLE t.crossed (household_id uuid NOT NULL, other uuid NOT NULL, FOREIGN KEY (other, household_id) REFERENCES t.good (household_id, id));
            CREATE TABLE t.one (household_id uuid NOT NULL, id uuid PRIMARY KEY CHECK (id = '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01'));
            CREATE TABLE t.some (household_id uuid NOT NULL, person_id uuid, id uuid PRIMARY KEY CHECK (id = COALESCE(person_id, '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01')));
            CREATE TABLE t.few (household_id uuid NOT NULL, id uuid PRIMARY KEY CHECK (id IN ('7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01', '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a02')));
            CREATE TABLE t.turned (household_id uuid NOT NULL, id uuid PRIMARY KEY CHECK ('7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01' = id)); CREATE TABLE t.also (household_id uuid NOT NULL, name text, id uuid PRIMARY KEY, CHECK (name <> '' AND id = '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01'));
            CREATE TABLE t.only (household_id uuid NOT NULL, yes bool PRIMARY KEY DEFAULT true CHECK (yes)); CREATE TABLE t.single (household_id uuid NOT NULL, name text); CREATE UNIQUE INDEX just_one ON t.single ((true));
            CREATE TABLE t.given (household_id uuid NOT NULL, id uuid PRIMARY KEY DEFAULT '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01');
            CREATE TABLE t.made (household_id uuid NOT NULL, other uuid, id uuid PRIMARY KEY DEFAULT gen_random_uuid(), CHECK (id <> '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01'), CHECK (id = other));
            CREATE TABLE t.sorts (household_id uuid NOT NULL, kind smallint NOT NULL CHECK (kind BETWEEN 1 AND 4 OR kind = 7), about uuid NOT NULL, PRIMARY KEY (kind, about));
            CREATE TABLE t.sorted (household_id uuid NOT NULL, kind smallint NOT NULL CHECK (kind BETWEEN 1 AND 4 OR kind = 7), good_id uuid NOT NULL, PRIMARY KEY (kind, good_id), FOREIGN KEY (household_id, good_id) REFERENCES t.good (household_id, id));
            CREATE TABLE t.brought (household_id uuid NOT NULL, id uuid PRIMARY KEY, from_phone uuid UNIQUE);
            CREATE TABLE t.each (household_id uuid NOT NULL DEFAULT '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01', id uuid CHECK (id = '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01'), PRIMARY KEY (household_id, id));
            CREATE TABLE t.beside (household_id uuid NOT NULL, id uuid PRIMARY KEY CHECK (id = '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01'), name text, gone bool, good_id uuid REFERENCES t.good ON DELETE CASCADE,
              UNIQUE (household_id, id), FOREIGN KEY (household_id, good_id) REFERENCES t.good (household_id, id) ON DELETE CASCADE);
            CREATE UNIQUE INDEX old_name ON t.beside (lower(name)) WHERE NOT gone; CREATE UNIQUE INDEX new_name ON t.beside (household_id, lower(name)) WHERE NOT gone;
            CREATE TABLE t.half (household_id uuid NOT NULL, name text, gone bool, good_id uuid REFERENCES t.good ON DELETE CASCADE, FOREIGN KEY (household_id, good_id) REFERENCES t.good (household_id, id));
            CREATE UNIQUE INDEX old_half ON t.half (name); CREATE UNIQUE INDEX new_half ON t.half (household_id, name) WHERE NOT gone;
            """)) await make.ExecuteNonQueryAsync(Ct);
        var catalogue = await Catalogue.ReadAsync(data, "('t')");
        string Lacks(string table) => string.Join('|', catalogue.Lacks("t." + table, new HashSet<string> { "t.homes" }));
        Assert.Equal("", Lacks("good"));
        Assert.Equal("", Lacks("child"));
        Assert.Contains("no household_id", Lacks("none"), StringComparison.Ordinal);
        Assert.Contains("may be empty", Lacks("maybe"), StringComparison.Ordinal);
        Assert.Contains("only one home", Lacks("named"), StringComparison.Ordinal);
        Assert.Contains("only one home", Lacks("missing"), StringComparison.Ordinal);
        Assert.Contains("points at another home's row", Lacks("points"), StringComparison.Ordinal);
        Assert.Contains("clear the home too", Lacks("clears"), StringComparison.Ordinal);
        Assert.Contains("points at another home's row", Lacks("crossed"), StringComparison.Ordinal);
        foreach (var held in new[] { "one", "some", "few", "turned", "also", "only", "single", "given", "sorts", "brought" }) Assert.Contains("only one home", Lacks(held), StringComparison.Ordinal);
        foreach (var free in new[] { "made", "sorted", "each" }) Assert.Equal("", Lacks(free));
        Assert.Equal(["t.also", "t.beside", "t.few", "t.given", "t.one", "t.some", "t.turned"], catalogue.Fixed.Select(f => f.Table));
        // A uuid that nothing says the whereabouts of may have come with a phone or a file ("sorts", "brought"); one that points at a row is that row's ("sorted").
        // Held to one row by something that's no id at all: that's a key like any other, and found as one above.

        // Two stages. With the new ones beside the old a policy can do its work; what's only nearly the same doesn't count.
        string[] Old(string table) => [.. catalogue.OldBeside("t." + table, new HashSet<string> { "t.homes" }).Order(StringComparer.Ordinal)];
        Assert.Equal("", Lacks("beside"));
        Assert.Equal(["t.beside.beside_good_id_fkey", "t.beside.beside_pkey", "t.beside.old_name"], Old("beside"));
        Assert.Contains("old_half would let only one home", Lacks("half"), StringComparison.Ordinal);
        Assert.Contains("half_good_id_fkey points at another home's row", Lacks("half"), StringComparison.Ordinal);
        foreach (var table in new[] { "good", "child", "named", "half", "each" }) Assert.Empty(Old(table));
    }

    /// <summary>Both layers, or neither: a table with the home in it has the filter in its context, and one with the filter has the column. Its default is a home, and never the nought that EF Core would write.</summary>
    [Fact]
    public async Task Every_table_with_the_home_is_shown_only_to_its_own()
    {
        var (filtered, above, yet, mapped) = (new List<string>(), new List<string>(), new List<string>(), new List<string>());
        foreach (var type in Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Where(f => File.Exists(Path.ChangeExtension(f, ".pdb")) && !Path.GetFileName(f).Contains("Tests", StringComparison.Ordinal)).SelectMany(f => System.Reflection.Assembly.Load(Path.GetFileNameWithoutExtension(f)).GetTypes()).Where(t => t.IsSubclassOf(typeof(DbContext)) && !t.IsAbstract))
        {
            await using var db = (DbContext)Activator.CreateInstance(type, ((DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(type))!).UseNpgsql("Host=nowhere").Options)!;
            // A part that was an application of its own doesn't name its schema.
            var schema = type.Name switch { "MiseDbContext" => "mise", "ProsperaDbContext" => "prospera", "FeedingContext" => "feeding", _ => null };
            string Named(Microsoft.EntityFrameworkCore.Metadata.IEntityType t) => $"{t.GetSchema() ?? schema}.{t.GetTableName()}";
            var (part, types) = ((PartDbContext)db, db.Model.GetEntityTypes().Where(t => t.BaseType is null && !t.IsOwned() && t.GetTableName() is not null).ToList());
            mapped.AddRange(types.Select(Named));
            filtered.AddRange(types.Where(t => t.IsKeptApart()).Select(Named));
            above.AddRange(types.Where(t => part.Installations.ContainsKey(t.ClrType)).Select(Named));
            yet.AddRange(types.Where(t => !part.Installations.ContainsKey(t.ClrType) && part.HasNoHomeYet(t.ClrType)).Select(Named));
            Assert.All(part.Installations, i => { Assert.True(i.Value.Length > 9, $"Why is {i.Key.Name} the installation's?"); Assert.Contains(types, t => t.ClrType == i.Key); });
        }

        Assert.Equal(6, mapped.Select(t => t.Split('.')[0]).Distinct().Count());
        Same(filtered, [.. found.Catalogue.WithHome.Except(Whose.Installations.Keys).Except(Whose.NotYetTables).Except(Whose.Both.Keys).Intersect(mapped)], "the contexts");
        // What the contexts say isn't a home's, or not yet, is what the lists say. A table that only a migration or SQL by hand knows is in no context, and has no filter.
        Same(above, [.. Whose.Installations.Keys.Where(t => !t.Contains("__", StringComparison.Ordinal))], "Installations of a context");
        // A part may point at another's table, which is kept apart in that one's context.
        Assert.Empty(yet.Except(Whose.NotYetTables).Except(Whose.Both.Keys).Except(filtered));
        Assert.Empty(filtered.Intersect(Whose.NotYetTables));
        Assert.Empty(await found.AskAsync($"SELECT n.nspname || '.' || c.relname FROM pg_attrdef d JOIN pg_attribute a ON (a.attrelid, a.attnum) = (d.adrelid, d.adnum) JOIN pg_class c ON c.oid = d.adrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE a.attname = 'household_id' AND n.nspname IN {Found.Schemas} AND pg_get_expr(d.adbin, d.adrelid) LIKE '%00000000-0000-0000-0000-000000000000%'"));
    }

    /// <summary>A second home needs its own of these, given as it begins: a migration runs once for all.</summary>
    [Fact]
    public void Rows_that_come_with_a_table_are_known() =>
        Same(found.Filled.Keys.Where(t => !Whose.Installations.ContainsKey(t) && !Whose.Both.ContainsKey(t)), Whose.BeginsWith.Keys, nameof(Whose.BeginsWith));

    [Fact]
    public async Task Triggers_views_and_rules_of_overlap_are_known()
    {
        Same((await found.AskAsync($"SELECT DISTINCT n.nspname || '.' || p.proname FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_proc p ON p.oid = t.tgfoid WHERE NOT t.tgisinternal AND n.nspname IN {Found.Schemas}")).Select(r => r[0]), Whose.Triggers.Keys, nameof(Whose.Triggers));
        Same((await found.AskAsync($"SELECT n.nspname || '.' || con.conname FROM pg_constraint con JOIN pg_namespace n ON n.oid = con.connamespace WHERE con.contype = 'x' AND n.nspname IN {Found.Schemas}")).Select(r => r[0]), Whose.Overlaps.Keys, nameof(Whose.Overlaps));
        // A view reads as its owner does, who passes by the policies, unless it says otherwise. A materialized one can't say so.
        var views = (await found.AskAsync($"SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind IN ('v','m') AND n.nspname IN {Found.Schemas} AND NOT (c.relkind = 'v' AND coalesce(c.reloptions::text, '') ~ 'security_invoker=(true|on|1)')")).Select(r => r[0]).ToList();
        Assert.True(views.Count == 0, $"Would read every home's rows; give it security_invoker: {string.Join(", ", views)}");
    }

    [Fact]
    public void What_is_kept_in_memory_says_whose_it_is() => Same([.. found.Kept.Keys, .. found.Statics.Keys], [.. Whose.MemoryIsFine.Keys, .. Whose.MemoryHasToChange.Keys], "MemoryIsFine or MemoryHasToChange");

    [Fact]
    public void What_two_containers_would_get_wrong_is_still_there() => Assert.Empty(Whose.SeveralContainers.Keys.Except(found.Kept.Keys));

    [Fact]
    public void Every_background_service_says_whose_work_it_does()
    {
        Same(found.Workers, [.. Whose.WorkIsFine.Keys, .. Whose.WorkHasToChange.Keys], "WorkIsFine or WorkHasToChange");
        Same(found.Each(Worker()).Select(w => w.What).Where(c => found.Workers.All(w => !w.EndsWith("." + c, StringComparison.Ordinal))), Whose.NeverStarted, nameof(Whose.NeverStarted));
    }

    /// <summary>Begun without what its request had, work has no home either, unless it's told.</summary>
    [Fact]
    public void Work_that_leaves_its_request_is_told_the_home()
    {
        var leaves = found.In(Leaves()).ToList();
        Assert.NotEmpty(leaves);
        Assert.DoesNotContain(leaves, f => Regex.Count(found.Sources[f], @"\bCurrentHome\.Be\(") < Leaves().Count(found.Sources[f]));
    }

    [Fact]
    public void Shared_caches_channels_and_live_pages_are_known()
    {
        Same(found.In(Cache()), Whose.Caches.Keys, nameof(Whose.Caches));
        Same(found.In(Shared()), Whose.SharedKinds.Keys, nameof(Whose.SharedKinds));
        Same(found.In(Channel()), Whose.Channels.Keys, nameof(Whose.Channels));
        Same(found.Each(Hub()).Select(h => h.What), Whose.Hubs.Keys, nameof(Whose.Hubs));
        Same(found.In(ToldByHub()), Whose.ToldByHubs.Keys, nameof(Whose.ToldByHubs));
    }

    [Fact]
    public void Sql_connections_and_turns_are_known_and_nobody_holds_a_whole_table()
    {
        var listed = Listed().Matches(File.ReadAllText(Path.Combine(Found.Root, "tests/Foyer.UnitTests/RawSqlTests.cs"))).Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(listed);
        Same(listed, Whose.Sql.Keys, nameof(Whose.Sql));
        Same(found.In(Opens()), Whose.OpensByHand.Keys, nameof(Whose.OpensByHand));
        // A whole table is every home's, and nobody holds one. What is a home's own rule about all its rows is a turn. A migration does, as the table itself changes.
        Assert.Empty(found.In(WholeTable()).Except(["Foyer.Shared/Data/KeepApart.cs", "Modules/Prospera/StartAgain/KeptCopies.cs"]));
        // Every other turn goes through TurnTaking, which is the one place that has to put the home in its name.
        Same(found.In(Advisory()), ["Foyer.Shared/Data/TurnTaking.cs", "Foyer.Shared/ModuleDatabase.cs"], "… nowhere: a turn goes through TakeTurnAsync");
    }

    [Fact]
    public void Every_part_that_keeps_files_is_known()
    {
        using var scope = found.Foyer.Front.Services.CreateScope();
        Same(scope.ServiceProvider.GetServices<IFilesInUse>().Select(f => f.Part), Whose.Files.Keys, nameof(Whose.Files));
    }

    [Fact]
    public void What_Foyer_connects_to_is_known()
    {
        Same(found.Each(Client()).Select(c => c.What).Distinct(), Whose.Clients.Keys, nameof(Whose.Clients));
        Same(found.In(Socket()), Whose.Sockets.Keys, nameof(Whose.Sockets));
    }

    [Fact]
    public void What_only_the_servers_files_say_is_known()
    {
        var keys = (string[])typeof(ServersOwn).GetField("Keys", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        Same(keys, Whose.ServersFiles.Keys, nameof(Whose.ServersFiles));
    }

    [GeneratedRegex(@"class (\w+)[^\n{]*[:,] ?BackgroundService")]
    private static partial Regex Worker();

    [GeneratedRegex(@"\(ExecutionContext\.SuppressFlow\(\)|\.Unsafe(?:QueueUserWorkItem|RegisterWaitForSingleObject|Start)\(")]
    private static partial Regex Leaves();

    [GeneratedRegex(@"\bI?MemoryCache\b|AddOutputCache|AddResponseCaching|\bIDistributedCache\b|\bHybridCache\b|\bI?ConnectionMultiplexer\b")]
    private static partial Regex Cache();

    [GeneratedRegex(@"\bShared = true\b")]
    private static partial Regex Shared();

    [GeneratedRegex(@"Channel\.Create")]
    private static partial Regex Channel();

    [GeneratedRegex(@"MapHub<(\w+)>")]
    private static partial Regex Hub();

    [GeneratedRegex(@"\bClients\.\w+|Groups\.AddToGroupAsync")]
    private static partial Regex ToldByHub();

    [GeneratedRegex(@"\[""([^""]+\.cs)""\] = ")]
    private static partial Regex Listed();

    [GeneratedRegex(@"OpenConnectionAsync|\.OutsideThePool\(|\.OpenConnection\(|GetRequiredService<NpgsqlDataSource>\(\)\.CreateCommand|NpgsqlDataSourceBuilder|NpgsqlDataSource\.Create|new NpgsqlConnection\(")]
    private static partial Regex Opens();

    [GeneratedRegex("LOCK TABLE ")]
    private static partial Regex WholeTable();

    [GeneratedRegex("pg_(try_)?advisory")]
    private static partial Regex Advisory();

    [GeneratedRegex(@"\.AddHttpClient(?:<([^>]+)>)?\((?:([A-Z][\w.]+),)?")]
    private static partial Regex Client();

    [GeneratedRegex(@"new (HttpClient|HttpMessageInvoker|Socket|TcpClient|ClientWebSocket|AmazonS3Client|BlobServiceClient|BlobContainerClient)\b")]
    private static partial Regex Socket();
}
