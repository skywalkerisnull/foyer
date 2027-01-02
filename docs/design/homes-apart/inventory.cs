// Writes inventory.md, from the code as it's built and a database it has just migrated. Throwaway: step 1 of docs/design/homes-apart.md turns what it checks into tests, and it goes then.
// It starts Foyer on an EMPTY database of its own, so never give it a real one:
//   docker run -d --name homes-pg -p 127.0.0.1:55991:5432 -e POSTGRES_PASSWORD=x postgres:17-alpine
//   dotnet run docs/design/homes-apart/inventory.cs -- "Host=127.0.0.1;Port=55991;Database=postgres;Username=postgres;Password=x" docs/design/homes-apart/inventory.md
#:project ../../../src/Foyer.Host/Foyer.Host.csproj
#:property PublishAot=false
#:property TreatWarningsAsErrors=false
#:property NoWarn=CA1050;CA2100;CA1861;IL2026;IL3050;IL2075;IL2070
using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Foyer;
using Foyer.Host;
using Google.Protobuf.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

// ---- What a person decides. Everything else is found. A name here that isn't there stops it, and so does something found that needs an answer and has none. ----

// Every table is a household's unless it's here.
var installations = new Dictionary<string, string>
{
    ["home.__migrations"] = "which migrations have run", ["mise.__EFMigrationsHistory"] = "which migrations have run", ["prospera.__EFMigrationsHistory"] = "which migrations have run",
    ["feeding.__EFMigrationsHistory"] = "which migrations have run", ["potager.__migrations"] = "which migrations have run", ["tablinum.__migrations"] = "which migrations have run",
    ["home.households"] = "the list of homes. Reached through functions alone",
    ["home.sign_ins"] = "joins an account to the person they are in each home, and is read before a home is known (ADR-0029). Gains the home, in its unique indexes too, and a policy. Across homes it's reached through functions alone",
    ["home.kept_sign_ins"] = "a browser's session, found by its random id. An account's sessions are ended across its homes (ADR-0029). Gains which home it's for",
    ["home.vapid_keys"] = "one push key for the installation, or phones would need signing up again",
    ["home.setting_trials"] = "trials of the installation's own settings",
    ["home.files_mark"] = "whose the file store is: this installation's",
    ["home.files_looked_at"] = "when each part's folder was last tidied: one round over the store",
    ["feeding.DataProtectionKeys"] = "keys of the app Feeding was. Nothing writes it now",
    ["feeding.DistributedCache"] = "a cache of the app Feeding was. Nothing writes it now",
    ["feeding.SeedHistory"] = "which seeds ran, in the app Feeding was",
    ["potager.plant_figures"] = "the figures as each release shipped them, to tell what a home has changed. Nothing in it is a home's",
};
// Both today: each becomes two.
var both = new Dictionary<string, string>
{
    ["home.parts"] = "what's running is the installation's; on or off, and who may open it, is a household's",
    ["home.setting_values"] = "the server's files' and Running Foyer's rows are the installation's; a home's, a child's or a person's are a household's",
    ["home.setting_changes"] = "the history of those, split the same way",
    ["home.settings_version"] = "one row for the installation and one for each home",
    ["home.settings"] = "from before setting_values: models chosen and agreed to are a household's, the gateway's recipient is the installation's",
};
// What a thing kept in memory has to become. "-" is fine as it is.
var memory = new Dictionary<string, string>
{
    ["Feeding.Module.Api.Answers"] = "by conversation, of a chat that's off for good; goes with it", ["Feeding.Module.Api.RoomReadings"] = "**one sensor station for the whole installation**: a home's own, or absent",
    ["Feeding.Module.Api.Turns"] = "**household in the key**: a turn is named by child", ["Feeding.Module.Live"] = "**a version for each home**", ["Feeding.Module.LiveChanges"] = "**a group for each home**: it tells every open page today",
    ["Feeding.Module.ModuleChanges"] = "**says which home changed**", ["Feeding.Module.Web.CameraSource"] = "**one camera for the whole installation**: the first home's, and absent for others", ["Feeding.Module.Web.CameraWatchers"] = "**household in the key**",
    ["Feeding.Services.ChangeSignal"] = "**the home's id goes with the notice**", ["Feeding.Services.SleepStateSingleton"] = "**household in the key**: by child today, from all rows", ["Feeding.Services.SubmissionDedupService"] = "**household in the key**",
    ["Foyer.Host.Assistants.ToolSet"] = "-", ["Foyer.Host.Auth.KeptSignIns"] = "- by the session's id, which is random", ["Foyer.Host.Calendar.CalendarWatch"] = "**the shared loop**; by calendar, a random id", ["Foyer.Host.Calendar.WebCalendarWatch"] = "**the shared loop**; by calendar, a random id",
    ["Foyer.Host.Connections.AccessTokens"] = "**household in the key**: outside tokens by connection", ["Foyer.Host.Files.FilesWatch"] = "- one round over the store; rows are asked for home by home", ["Foyer.Host.Files.StoreMark"] = "-",
    ["Foyer.Host.Home.HouseholdFeatures"] = "- what the parts declare", ["Foyer.Host.Home.HouseholdSettings"] = "**by home**: who signs in by which subject, what's been chosen", ["Foyer.Host.Home.SettingsReader"] = "**by home**: every chosen value",
    ["Foyer.Host.Infrastructure.Assets"] = "-", ["Foyer.Host.Infrastructure.QuietFailures"] = "-", ["Foyer.Host.Infrastructure.RequestLimits"] = "**a limit for a home beside each person's**", ["Foyer.Host.Lumen.Answers"] = "**household in the key**: answers being written",
    ["Foyer.Host.Lumen.Gateway"] = "- which models the gateway has", ["Foyer.Host.Models.ModelChoices"] = "**by home**: which model, and who was agreed to", ["Foyer.Host.Models.ModelProof"] = "- single-use, random", ["Foyer.Host.Notifications.HeardBackBell"] = "- only wakes a reader",
    ["Foyer.Host.Notifications.PagesSent"] = "**household in the key**: by subject", ["Foyer.Host.Notifications.VapidKeys"] = "- the installation's", ["Foyer.Host.Parts.ModuleSet"] = "-", ["Foyer.Host.Parts.PartsStore"] = "**by home, then by subject**: what's on, who may open what, zones, who's confirmed. By subject alone one account in two homes would have one home's rights in the other",
    ["Foyer.Host.Services.ServiceStore"] = "- the installation's own services", ["Foyer.OwnCall"] = "- says only that a container of ours asks. **It must carry the home**", ["Mise.Server.Coles.SearchToken"] = "- the installation's agreement with a search",
    ["Mise.Server.Notifications.NotificationQueue"] = "**each item names its home**", ["Mise.Server.Notifications.NotificationWorker"] = "**the shared loop**", ["Mise.Server.Plans.WeekRule"] = "**by home**: which day weeks start on",
    ["Prospera.Server.Feeds.FeedProviders"] = "-", ["Prospera.Server.Feeds.FeedRounds"] = "**the shared loop**", ["Prospera.Server.Feeds.FeedWorker"] = "**the shared loop**", ["Prospera.Server.Infrastructure.HouseholdMemory"] = "**household in the key**: every worked-out figure. Still one worked out at a time, for the memory it takes, and homes take turns",
    ["Prospera.Server.Infrastructure.SideBySide"] = "**homes take turns**: how many forecasts at once", ["Prospera.Server.Mcp.AssistantTurns"] = "**household in the key**", ["Prospera.Server.Recurring.ComingBillsMemory"] = "**by home**: the bills to come",
    ["Prospera.Server.Recurring.SuggestionsMemory"] = "**by home**", ["Prospera.Server.Web.AttentionMemory"] = "**by home**: what needs a look", ["Prospera.Server.Web.ExportTurn"] = "**homes take turns**", ["Prospera.Server.Web.SentForms"] = "- by the form's id, random; **household in the key** all the same",
    ["Foyer.AccessTokenHandler.Already"] = "-", ["Foyer.Wording.Now"] = "- the request's own", ["Feeding.Data.WhoseRecords.Current"] = "- the request's own", ["Mise.Server.Infrastructure.PhotoMaker.Turn"] = "**homes take turns**: one picture at a time, for the memory it takes",
    ["Prospera.Server.Imports.ImportGrpcService.OnePlan"] = "**homes take turns**: one import worked out at a time", ["Prospera.Server.ProsperaSettings.all"] = "-", ["Prospera.Server.Web.AppPages.routes"] = "-", ["Prospera.Server.Web.AppPages.matchers"] = "-",
    ["Foyer.Host.Weather.Towns.All"] = "-", ["Foyer.Host.Models.StrictJson.Faults"] = "- by type", ["Foyer.Host.About.Libraries.<Unsaid>k__BackingField"] = "-",
};

// What's wrong once two containers run the same part, home or no home.
var several = new Dictionary<string, string>
{
    ["Foyer.Host.Lumen.Answers"] = "an answer being written is in one container. A page that asks another finds none: kept in `lumen_messages` as it grows, every second or so", ["Feeding.Module.Live"] = "each container counts from when it started: a page would go back and forth. The version comes from the database",
    ["Feeding.Module.LiveChanges"] = "tells only its own pages. Each container hears of changes (`ChangeSignal`), and tells its own", ["Feeding.Services.SubmissionDedupService"] = "a second press may reach the other container. The database says what was sent",
    ["Foyer.Host.Models.ModelProof"] = "a proof is good once in each container. Good once is the database's to say, or it names the container it's for", ["Foyer.Host.Infrastructure.RequestLimits"] = "each container counts by itself, so a limit is as many times larger. Let be: it's against floods",
    ["Foyer.Host.Notifications.PagesSent"] = "the same", ["Mise.Server.Notifications.NotificationQueue"] = "what waits in it goes with its container. It becomes work that's due, in the database", ["Feeding.Module.Web.CameraWatchers"] = "each container closes only what it opened. Let be",
    ["Prospera.Server.Infrastructure.HouseholdMemory"] = "each works an answer out for itself. Let be: it goes by the home's version",
};

// ---- Foyer, whole, on an empty database ----
var (database, into) = (args[0], args[1]);
var root = new DirectoryInfo(Directory.GetCurrentDirectory());
while (!File.Exists(Path.Combine(root!.FullName, "Foyer.slnx"))) root = root.Parent;
var src = Path.Combine(root.FullName, "src");
await using var data = NpgsqlDataSource.Create(database);
async Task<List<string[]>> Ask(string sql)
{
    await using var command = data.CreateCommand(sql);
    await using var reader = await command.ExecuteReaderAsync();
    var rows = new List<string[]>();
    while (await reader.ReadAsync()) rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "" : reader.GetValue(i).ToString()!)]);
    return rows;
}

if ((await Ask("SELECT 1 FROM pg_namespace WHERE nspname = 'home'")).Count > 0) throw new InvalidOperationException("That database isn't empty.");
IServiceCollection registered = null!;
var keys = Directory.CreateTempSubdirectory().FullName;
var app = FoyerApp.Create(["--environment=Testing", "--urls=http://127.0.0.1:55994", "--Self:BaseUrl=http://127.0.0.1:55994/", "--Self:FrontUrl=http://127.0.0.1:55994/", "--Modules=foyer,mise,prospera,potager,tablinum,feeding",
    "--ConnectionStrings:foyer=" + database, "--DataProtection:KeysPath=" + keys, "--Auth:Authority=http://localhost:1/foyer", "--Auth:RequireHttpsMetadata=false", "--Auth:AssistantScope=assistant", "--Logging:LogLevel:Default=None",
    // So that Lumen's and the sensors' services are there to be found. Nothing answers at these.
    "--Lumen:LiteLlm:BaseUrl=http://gateway.example:4000", "--Lumen:LiteLlm:DefaultModel=made-up", "--Lumen:SentTo=Nobody"],
    [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], s => registered = s);
await app.StartFoyerAsync();

var o = new StringBuilder();
void Say(string line = "") => o.Append(line).Append('\n');
void Table(string[] head, IEnumerable<string[]> rows)
{
    Say("| " + string.Join(" | ", head) + " |");
    Say("|" + string.Concat(head.Select(_ => "---|")));
    foreach (var r in rows) Say("| " + string.Join(" | ", r.Select(c => c.Replace("|", "\\|"))) + " |");
    Say();
}
const string Ours = "('home','mise','prospera','feeding','potager','tablinum')";
var modules = (IReadOnlyList<ModuleInfo>)app.Services.GetRequiredService<Foyer.Host.Parts.ModuleSet>().Known;

// ---- Tables ----
var tables = (await Ask($"SELECT n.nspname || '.' || c.relname, n.nspname, (SELECT count(*) FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind IN ('r','p') AND n.nspname IN {Ours} ORDER BY 1"));
var names = tables.Select(t => t[0]).ToHashSet();
if (installations.Keys.Concat(both.Keys).Where(n => !names.Contains(n)).ToList() is { Count: > 0 } gone) throw new InvalidOperationException("No such table: " + string.Join(", ", gone));
bool House(string table) => !installations.ContainsKey(table);
var filled = new Dictionary<string, string>();
foreach (var t in tables)
{
    var count = (await Ask($"SELECT count(*) FROM {string.Join('.', t[0].Split('.').Select(p => '"' + p + '"'))}"))[0][0];
    if (count != "0") filled[t[0]] = count;
}

Say("# Inventory for keeping homes apart");
Say();
Say("Written by `docs/design/homes-apart/inventory.cs` from the code as built and a database just migrated. Don't edit it: run that again. What each thing should become is said in that file, and it stops when something new has no answer. Step 1 of");
Say("[the plan](../homes-apart.md) makes the same checks tests. Main is as it was on 2 January 2027, before people-3-sign-ins and people-4-merging.");
Say();
var fks = await Ask($"""
    SELECT con.conname, n.nspname || '.' || c.relname, pn.nspname || '.' || p.relname, con.confdeltype::text,
      (SELECT string_agg(a.attname, ', ' ORDER BY k.i) FROM unnest(con.conkey) WITH ORDINALITY k(n, i) JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.n),
      (SELECT string_agg(a.attname, ', ' ORDER BY k.i) FROM unnest(con.confkey) WITH ORDINALITY k(n, i) JOIN pg_attribute a ON a.attrelid = con.confrelid AND a.attnum = k.n)
    FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_class p ON p.oid = con.confrelid JOIN pg_namespace pn ON pn.oid = p.relnamespace
    WHERE con.contype = 'f' AND n.nspname IN {Ours} ORDER BY 2, 1
    """);
// A key with a column that is somebody's id (a uuid, a number the database counts, or what points at one) is already one home's: only what people or the calendar say can meet another home's.
// Not where the id may be missing and two missing ones count as the same (NULLS NOT DISTINCT).
var uniques = await Ask($"""
    SELECT n.nspname || '.' || c.relname, ic.relname, i.indisprimary::text, pg_get_indexdef(i.indexrelid), coalesce(pg_get_expr(i.indpred, i.indrelid), ''),
      (i.indexprs IS NULL AND EXISTS (SELECT 1 FROM unnest(i.indkey::int2[]) k JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k
        WHERE (a.attnotnull OR NOT i.indnullsnotdistinct) AND (a.atttypid = 'uuid'::regtype OR a.attidentity <> '' OR EXISTS (SELECT 1 FROM pg_constraint f JOIN pg_attribute fa ON fa.attrelid = f.confrelid AND fa.attnum = ANY (f.confkey) WHERE f.contype = 'f' AND f.conrelid = c.oid AND a.attnum = ANY (f.conkey) AND fa.attidentity <> ''))))::text
    FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE i.indisunique AND n.nspname IN {Ours} ORDER BY 1, 2
    """);
var said = uniques.Where(u => House(u[0]) && u[5] == "false").ToList();
var inside = fks.Where(f => House(f[1]) && House(f[2])).ToList();
var pointedAt = inside.Select(f => f[2] + " (" + f[5] + ")").Distinct().Order(StringComparer.Ordinal).ToList();
var byPart = tables.GroupBy(t => t[1]).Select(g => new[] { g.Key, $"{g.Count()}", $"{g.Count(t => installations.ContainsKey(t[0]))}", $"{g.Count(t => both.ContainsKey(t[0]))}", $"{g.Count(t => House(t[0]) && !both.ContainsKey(t[0]))}",
    $"{inside.Count(f => f[1].StartsWith(g.Key + ".", StringComparison.Ordinal))}", $"{said.Count(u => u[0].StartsWith(g.Key + ".", StringComparison.Ordinal))}" }).ToList();
Say("## Tables");
Say();
Table(["Schema", "Tables", "Installation's", "Both, to be split", "A household's", "Foreign keys that need the household", "Unique indexes that do"],
    [.. byPart, ["**All**", .. Enumerable.Range(1, 6).Select(i => "**" + byPart.Sum(r => int.Parse(r[i])) + "**")]]);
Say("### The installation's"); Say();
Table(["Table", "Why"], installations.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new[] { t.Key, t.Value }));
Say("### Both today, to be split"); Say();
Table(["Table", "Why"], both.Select(t => new[] { t.Key, t.Value }));
Say("### A household's"); Say();
Say("Everything a home wrote, chose or was told, and what was worked out or fetched for it. That's the rule: a table is a household's unless it's above with its reason."); Say();
foreach (var g in tables.Where(t => House(t[0]) && !both.ContainsKey(t[0])).GroupBy(t => t[1])) Say($"- **{g.Key}** ({g.Count()}): {string.Join(", ", g.Select(t => "`" + t[0].Split('.')[1] + "`"))}");
Say();
Say("### Rows that are there before anyone signs in"); Say();
Say("Each home needs its own of those that are a household's, given as it begins and not by a migration."); Say();
Table(["Table", "Rows", "Whose"], filled.Where(f => !f.Key.Contains("igrations", StringComparison.Ordinal)).Select(f => new[] { f.Key, f.Value, installations.ContainsKey(f.Key) ? "installation's" : both.ContainsKey(f.Key) ? "both" : "a household's" }));

// ---- One row for the house ----
var single = await Ask($"""
    SELECT n.nspname || '.' || c.relname, 'its check says ' || pg_get_constraintdef(con.oid) FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE con.contype = 'c' AND n.nspname IN {Ours} AND pg_get_constraintdef(con.oid) ~ '^CHECK \(\(\w+ = \d+\)\)$' ORDER BY 1
    """);
// No check says so, but the key is a plain number nobody counts: the code always uses the same one, or a few.
var few = await Ask($"""
    SELECT n.nspname || '.' || c.relname, 'its key, ' || a.attname || ', is a number the code gives' FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = i.indkey[0]
    WHERE i.indisprimary AND i.indnatts = 1 AND a.attidentity = '' AND a.atttypid IN ('int2'::regtype, 'int4'::regtype) AND n.nspname IN {Ours} ORDER BY 1
    """);
Say("### One row, or a fixed few, for the house"); Say();
var one = single.Concat(few.Where(f => single.All(s => s[0] != f[0]))).Append(["feeding.AppSettings", "by name: each name once, no check says so"]).Append(["feeding.Babies", "a first child is put in by a migration"]);
Table(["Table", "How it's known", "Whose"], one.OrderBy(r => r[0], StringComparer.Ordinal).Select(r => new[] { r[0], r[1], installations.ContainsKey(r[0]) ? "installation's: stays one" : "one for each home" }));

Say("## Foreign keys"); Say();
Say($"{fks.Count} in all. {inside.Count} join two tables of a household's and take the household; they point at {pointedAt.Count} different keys, each of which needs a unique index with the household first. {inside.Count(f => f[3] == "n")} set their column to nothing when the other row goes, and must name that one column.");
Say($"{inside.Count(f => f[1].Split('.')[0] != f[2].Split('.')[0])} cross from a part into `home`. Those left out: {string.Join(", ", fks.Except(inside).Select(f => $"`{f[1]}.{f[4]}` to `{f[2]}`"))}."); Say();
string Goes(string how) => how switch { "c" => "cascade", "n" => "**set null**", "r" => "restrict", "a" => "no action", _ => how };
foreach (var g in inside.GroupBy(f => f[1].Split('.')[0]))
{
    Say($"<details><summary>{g.Key}: {g.Count()}</summary>"); Say();
    Table(["Table", "Columns", "Points at", "When that goes"], g.Select(f => new[] { f[1].Split('.')[1], f[4], (f[2].StartsWith(g.Key + ".", StringComparison.Ordinal) ? f[2].Split('.')[1] : "**" + f[2] + "**") + " (" + f[5] + ")", Goes(f[3]) }));
    Say("</details>"); Say();
}

Say("## Unique indexes"); Say();
Say($"{uniques.Count} in all, {uniques.Count(u => u[2] == "true")} of them primary keys. {uniques.Count(u => House(u[0]) && u[5] == "true")} of a household's have somebody's id in them (a uuid, a counted number, or a column that points at one), so two homes can't meet there once every foreign key has the household.");
Say($"These {said.Count} are only of what people say, a date or a fixed number, or have an id that may be missing where two missing ones count as the same, so two homes would: they take the household, and `ON CONFLICT` names it. {said.Count(u => u[2] == "true")} are primary keys."); Say();
foreach (var g in said.GroupBy(f => f[0].Split('.')[0]))
{
    Say($"<details><summary>{g.Key}: {g.Count()}</summary>"); Say();
    Table(["Table", "Index", "On", ""], g.Select(u => new[] { u[0].Split('.')[1], u[1], Regex.Match(u[3], @"USING \w+ (\(.*?\))( NULLS| WHERE|$)").Groups[1].Value + (u[4].Length > 0 ? " where " + u[4] : ""), u[2] == "true" ? "primary key" : "" }));
    Say("</details>"); Say();
}
var indexes = await Ask($"SELECT count(*), count(*) FILTER (WHERE i.indnatts = 1 AND i.indisunique AND a.atttypid IN ('uuid'::regtype, 'int4'::regtype, 'int8'::regtype)) FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = i.indkey[0] WHERE n.nspname IN {Ours}");
Say($"**For speed the household goes first in all the others too**, unique or not, but for a key that is one id by itself ([measured](measured.md)): there are {indexes[0][0]} indexes, and {indexes[0][1]} are one id by itself."); Say();
var excluded = await Ask($"SELECT n.nspname || '.' || c.relname, con.conname, pg_get_constraintdef(con.oid) FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE con.contype = 'x' AND n.nspname IN {Ours}");
Say("Rules that no two rows overlap: " + string.Join("; ", excluded.Select(x => $"`{x[0]}` `{x[2]}`")) + ". Its first column is an account's id, so it needs nothing."); Say();

Say("## Other things in the database"); Say();
var triggers = await Ask($"SELECT n.nspname, p.proname, count(DISTINCT t.tgrelid) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_proc p ON p.oid = t.tgfoid WHERE NOT t.tgisinternal AND n.nspname IN {Ours} GROUP BY 1, 2");
foreach (var t in triggers) Say($"- **Triggers**: `{t[0]}.{t[1]}` on {t[2]} tables. It moves rows of `household_version`, which needs a set for each home.");
var views = await Ask($"SELECT schemaname || '.' || viewname FROM pg_views WHERE schemaname IN {Ours}");
Say($"- **Views**: {(views.Count == 0 ? "none" : string.Join(", ", views.Select(v => v[0])))}. One made later needs `security_invoker`, or it reads every home's rows as its owner.");
// What the policies come before: an index whose operator PostgreSQL doesn't call leakproof can't be used under one.
var leaky = await Ask($"""
    SELECT DISTINCT n.nspname || '.' || c.relname, ic.relname, am.amname, (SELECT string_agg(DISTINCT o.oprname, ' ') FROM unnest(i.indclass::oid[]) oc JOIN pg_opclass opc ON opc.oid = oc JOIN pg_amop ao ON ao.amopfamily = opc.opcfamily JOIN pg_operator o ON o.oid = ao.amopopr JOIN pg_proc p ON p.oid = o.oprcode WHERE NOT p.proleakproof AND ao.amoplefttype = opc.opcintype AND ao.amoprighttype = opc.opcintype)
    FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_am am ON am.oid = ic.relam JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname IN {Ours} AND NOT i.indisunique AND EXISTS (SELECT 1 FROM unnest(i.indclass::oid[]) oc JOIN pg_opclass opc ON opc.oid = oc JOIN pg_amop ao ON ao.amopfamily = opc.opcfamily JOIN pg_operator o ON o.oid = ao.amopopr JOIN pg_proc p ON p.oid = o.oprcode WHERE NOT p.proleakproof AND ao.amoplefttype = opc.opcintype AND (am.amname <> 'btree' OR ao.amoprighttype = opc.opcintype)) ORDER BY 1
    """);
Say($"- **Indexes a policy puts out of use**, as their operators aren't called leakproof: {string.Join(", ", leaky.Select(l => $"`{l[1]}` on `{l[0]}` ({l[2]})"))}.");
Say("- **Extensions**: " + string.Join(", ", (await Ask("SELECT e.extname, n.nspname FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname <> 'plpgsql' ORDER BY 1")).Select(e => $"`{e[0]}` in `{e[1]}`")) + ". Only the owner may add one.");
Say();

// ---- Memory ----
bool Mine(Type t) => t.Assembly.GetName().Name is { } n && Regex.IsMatch(n, "^(Foyer|Mise|Prospera|Feeding|Potager|Tablinum)");
const string Holds = "Dictionary|List|Queue|HashSet|Cache|Channel|Lazy|Semaphore|Bag|TaskCompletionSource|Timer|AsyncLocal|ConditionalWeak|KeptAnswer|Settles|PartitionedRateLimiter|Lock$";
static string Name(Type t) => t.IsGenericType ? t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(Name)) + ">" : t.Name;
static string Field(FieldInfo f) => Regex.Match(f.Name, "<(.+)>") is { Success: true } m ? m.Groups[1].Value : f.Name;
var kept = new SortedDictionary<string, string>(StringComparer.Ordinal);
foreach (var d in registered.Where(d => d.Lifetime == ServiceLifetime.Singleton))
{
    var t = d.IsKeyedService ? d.KeyedImplementationType : d.ImplementationType;
    if (t is null && !d.ServiceType.ContainsGenericParameters && d.ServiceType != typeof(IHostedService)) t = (d.IsKeyedService ? app.Services.GetKeyedService(d.ServiceType, d.ServiceKey) : d.ImplementationInstance ?? app.Services.GetService(d.ServiceType))?.GetType();
    if (t is null || !Mine(t) || t.ContainsGenericParameters) continue;
    var fields = new List<string>();
    for (var b = t; b is not null && Mine(b); b = b.BaseType)
    {
        foreach (var f in b.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            if (f.Name.EndsWith(">P", StringComparison.Ordinal) || typeof(Delegate).IsAssignableFrom(f.FieldType) && f.IsInitOnly) continue;
            if (!f.IsInitOnly || Regex.IsMatch(Name(f.FieldType), Holds)) fields.Add($"{Field(f)} ({Name(f.FieldType)})");
        }
    }

    if (fields.Count > 0 || memory.ContainsKey(t.FullName!)) kept[t.FullName!] = string.Join(", ", fields);
}

var statics = new SortedDictionary<string, string>(StringComparer.Ordinal);
var sources = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal)).Where(f => !Regex.IsMatch(f, @"[/\\](obj|bin|Migrations)[/\\]")).Order(StringComparer.Ordinal).ToDictionary(f => Path.GetRelativePath(src, f).Replace('\\', '/'), File.ReadAllText);
var tablesInCode = 0;
foreach (var t in AppDomain.CurrentDomain.GetAssemblies().Where(a => Regex.IsMatch(a.GetName().Name!, "^(Foyer|Mise|Prospera|Feeding|Potager|Tablinum)")).SelectMany(a => a.GetTypes())
    .Where(t => !t.ContainsGenericParameters && !t.FullName!.Contains('<') && t.Namespace?.Contains(".V1", StringComparison.Ordinal) != true && t.Namespace?.Contains("Migrations", StringComparison.Ordinal) != true))
{
    foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly).Where(f => !f.IsLiteral && !f.Name.StartsWith("<>", StringComparison.Ordinal) && f.FieldType.Name != "FileDescriptor"))
    {
        if (f.IsInitOnly && !Regex.IsMatch(Name(f.FieldType), "^(Concurrent|Dictionary|List|Queue|HashSet|Channel|Lazy|Semaphore|AsyncLocal|ConditionalWeak|ThreadLocal|Lock|Object|.*Cache)")) continue;
        // A list of words in the code is only ever read. One that's written to anywhere in its own file isn't.
        if (Regex.IsMatch(Name(f.FieldType), "^(Dictionary|HashSet|List)") && f.IsInitOnly && !sources.Values.Any(s => s.Contains(" " + t.Name, StringComparison.Ordinal) && Regex.IsMatch(s, $@"\b{Regex.Escape(f.Name)}(\[[^\]]+\]\s*=[^=]|\.(Add|TryAdd|Remove|Clear|UnionWith)\()"))) { tablesInCode++; continue; }
        statics[$"{t.FullName}.{f.Name}"] = Name(f.FieldType);
    }
}

Say("## Kept in memory"); Say();
Say("Every singleton and background service of ours with something that can change in it, and every static that can. **Bold** is what has to change."); Say();
var unanswered = kept.Keys.Concat(statics.Keys).Where(k => !memory.ContainsKey(k)).ToList();
var unfound = memory.Keys.Where(k => !kept.ContainsKey(k) && !statics.ContainsKey(k)).ToList();
Table(["What", "Holds", "Then"], kept.Concat(statics).Select(k => new[] { "`" + k.Key.Replace("Foyer.Host.", "Host…").Replace("Mise.Server.", "Mise…").Replace("Prospera.Server.", "Prospera…") + "`", k.Value, memory.GetValueOrDefault(k.Key, "?") }));
Say($"Left out: {tablesInCode} static lists of words and figures that are only read, and singletons with nothing that changes.");
Say(); Say("**Wrong, or only looser, once two containers run the same part:**"); Say();
if (several.Keys.Except(kept.Keys).ToList() is { Count: > 0 } none) throw new InvalidOperationException("Not kept in memory: " + string.Join(", ", none));
foreach (var (what, why) in several.OrderBy(x => x.Key, StringComparer.Ordinal)) Say($"- `{what}`: {why}.");
Say("- What's held between two pages in `IMemoryCache` (a file brought in, and what came of it): the next page may be the other container's. It goes in the database."); Say();
Say("- **`IMemoryCache`**, shared by all: " + string.Join(", ", sources.Where(s => s.Value.Contains("IMemoryCache", StringComparison.Ordinal)).Select(s => "`" + s.Key + "`")) + ". Keys take the household.");
Say("- **Hubs**: " + string.Join(", ", sources.SelectMany(s => Regex.Matches(s.Value, @"MapHub<(\w+)>\(""([^""]+)""\)").Select(m => $"`{m.Groups[1].Value}` at `{m.Groups[2].Value}` (`{s.Key}`)"))) + ". Groups take the household; told today: " + string.Join(", ", sources.SelectMany(s => Regex.Matches(s.Value, @"Clients\.(All|Groups?\([^)]*\)?)").Select(m => $"`{m.Value}` in `{s.Key}`"))) + ".");
Say("- **Channels**: " + string.Join(", ", sources.Where(s => s.Value.Contains("Channel.Create", StringComparison.Ordinal)).Select(s => "`" + s.Key + "`")) + ".");
Say("- **Output cache**: " + (sources.Values.Any(s => s.Contains("AddOutputCache", StringComparison.Ordinal)) ? "**used**" : "none") + ". **Response caching**: " + (sources.Values.Any(s => s.Contains("AddResponseCaching", StringComparison.Ordinal)) ? "**used**" : "none") + ".");
Say();

Say("## Background services"); Say();
var workers = registered.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType ?? d.ImplementationFactory!.Invoke(app.Services).GetType()).Where(Mine).Select(t => t.FullName!).Distinct().Order(StringComparer.Ordinal).ToList();
var installationsWork = new Dictionary<string, string>
{
    ["Foyer.Host.Parts.Heartbeat"] = "the installation's: what's running", ["Foyer.Host.Home.SettingsWatch"] = "the installation's: one question for every home's version, then only those that changed", ["Foyer.Host.Files.FilesWatch"] = "the installation's: one round over the store, asking rows home by home",
    ["Feeding.Services.ChangeSignal"] = "the installation's: one connection that listens, and each notice names its home", ["Feeding.Module.Web.CameraWatchers"] = "the installation's: closes what nobody watches", ["Feeding.Module.Web.CameraSource"] = "one home's: the camera in the server's files",
    ["Feeding.Module.Api.RoomReadings"] = "one home's: the station in the server's files",
};
Table(["Service", "Then"], workers.Select(w => new[] { "`" + w + "`", installationsWork.GetValueOrDefault(w, "the shared loop, a home at a time") }));
var notRunning = sources.SelectMany(s => Regex.Matches(s.Value, @"class (\w+)[^\n{]*[:,] ?BackgroundService").Select(m => m.Groups[1].Value)).Where(c => workers.All(w => !w.EndsWith("." + c, StringComparison.Ordinal))).ToList();
Say($"{workers.Count} run. In the code and never started: {(notRunning.Count == 0 ? "none" : string.Join(", ", notRunning.Select(n => "`" + n + "`")))}."); Say();

Say("## Turns and whole-table locks"); Say();
Say("`TakeTurnAsync` and `ShareTurnAsync` go by a name that's the same for every home, so one home would wait for another. The household goes into the lock in that one place (`TurnTaking`)."); Say();
var turns = sources.Where(s => !s.Key.EndsWith("TurnTaking.cs", StringComparison.Ordinal)).SelectMany(s => Regex.Matches(s.Value, @"\.(TakeTurnAsync|ShareTurnAsync|HoldTableAsync)(<\w+>)?\(").Select(m => (File: s.Key, What: m.Groups[1].Value, Of: m.Groups[2].Value))).ToList();
Say($"- {turns.Count(t => t.What != "HoldTableAsync")} turns, in {turns.Where(t => t.What != "HoldTableAsync").Select(t => t.File).Distinct().Count()} files. The one that must stay everyone's is the migrations' (`ModuleDatabase`).");
Say("- **Whole tables held**, which would stop every home writing: " + string.Join(", ", turns.Where(t => t.What == "HoldTableAsync").Select(t => $"`{t.Of.Trim('<', '>')}` (`{t.File}`)")) + ". Each becomes a turn of the household's."); Say();

Say("## SQL by hand"); Say();
var allowed = Regex.Matches(File.ReadAllText(Path.Combine(root.FullName, "tests/Foyer.UnitTests/RawSqlTests.cs")), @"\[""([^""]+\.cs)""\] = ""([^""]+)""").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
var then = new Dictionary<string, string>
{
    ["Foyer.Host/Infrastructure/BeforeReplaced.cs"] = "**by home**: when a home's records were replaced becomes a row", ["Foyer.Shared/Data/TurnTaking.cs"] = "**the household goes into each name**", ["Foyer.Shared/Data/Upserts.cs"] = "**`ON CONFLICT` takes the household**", ["Foyer.Shared/ModuleDatabase.cs"] = "**the owner's connection**",
    ["Modules/Feeding.Core/Services/ChangeSignal.cs"] = "**the home's id is what's said**; listens on a connection with no home", ["Modules/Feeding.Module/Api/Kept.cs"] = "**the size of a table is every home's**: count the home's own rows", ["Modules/Prospera/Data/HouseholdVersion.cs"] = "**a version for each home**, and the owner's connection for its triggers",
    ["Modules/Prospera/Data/ProsperaDatabase.cs"] = "**the owner's connection**", ["Modules/Prospera/StartAgain/KeptCopies.cs"] = "**makes schemas, which the app may no longer do**: copies become rows with a household", ["Modules/Prospera/Transactions/StraightThrough.cs"] = "- through the home's connection, and the policy holds",
    ["Modules/Prospera/Transactions/TransferCandidates.cs"] = "- through the home's connection, and the policy holds",
};
if (allowed.Keys.Except(then.Keys).ToList() is { Count: > 0 } unsaid) throw new InvalidOperationException("SQL with no answer: " + string.Join(", ", unsaid));
Table(["File (`RawSqlTests`)", "Why it's SQL", "Then"], allowed.Select(a => new[] { "`" + a.Key + "`", a.Value, then[a.Key] }));
Say("Connections opened by hand, which the one place has to give instead: " + string.Join(", ", sources.Where(s => Regex.IsMatch(s.Value, @"OpenConnectionAsync|\bdata\.CreateCommand|GetRequiredService<NpgsqlDataSource>\(\)\.CreateCommand|NpgsqlDataSourceBuilder")).Select(s => "`" + s.Key + "`")) + "."); Say();

Say("## Files in the store"); Say();
Say("Names are `{part}/{name}`, and the mark `foyer-mark.txt` is beside the parts' folders. Every name a part makes:"); Say();
foreach (var s in sources.Where(s => s.Value.Contains("IFilesInUse", StringComparison.Ordinal) && Regex.IsMatch(s.Value, @": IFilesInUse|, IFilesInUse")))
    foreach (Match m in Regex.Matches(s.Value, @"=> \$""([^""]+\{[^""]+)"";")) Say($"- `{m.Groups[1].Value}` (`{s.Key}`)");
Say(); Say("Each becomes `homes/{household}/{part}/{name}`, put there by `PartFiles` and not by the part. Files that are there stay where they are: see the plan."); Say();
Say("Kept in tables instead: " + string.Join(", ", (await Ask($"SELECT n.nspname || '.' || c.relname || '.' || a.attname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE a.atttypid = 'bytea'::regtype AND c.relkind = 'r' AND n.nspname IN {Ours} ORDER BY 1")).Select(r => "`" + r[0] + "`")) + " (every column of bytes: files, and what's encrypted or is a print)."); Say();

Say("## What Foyer connects to"); Say();
var outside = new Dictionary<string, string>
{
    ["BankSyncClient.Name"] = "a bank feed's company. Each home's own key", ["RedbarkClient.Name"] = "a bank feed's company. Each home's own key", ["OpenMeteo.Client"] = "the weather, for a rounded place. Shared pace, a home's own place", ["HomeAssistantLink.Client"] = "**a home's own Home Assistant, at a private address**: on a hosted Foyer that would be the host's network, so it's off there",
    ["Calendar.WebCalendars.Client"] = "calendars by address. Public addresses only. A home's own", ["Microsoft365Link.Client"] = "each person's calendars, by the installation's registration", ["GoogleLink.Client"] = "each person's calendars, by the installation's registration", ["ServiceTries.Client"] = "whoever runs Foyer, trying a service",
    ["Gateway.Client"] = "the model gateway: the installation's. Which company, and the agreement, are a home's", ["ModelsAtFront.Client"] = "our own front. **Carries the home**", ["IPushTransport, WebPushTransport"] = "push services, by the installation's key", ["PartsGateway"] = "our own parts. **Carries the home**",
    ["TClient"] = "our own API, for pages and links. **Carries the home**", ["MiseApiClient"] = "our own API. **Carries the home**", ["ProsperaApiClient"] = "our own API. **Carries the home**", ["IProductSearch, ProductSearch"] = "the Coles search partner: one agreement, the installation's; off for other homes until they have their own",
    ["RecipeImporter"] = "recipe pages by address. Public addresses only", ["IEcowittClient, EcowittClient"] = "**the weather station in the server's files**: one home's", ["CameraEndpoints.Client"] = "**the camera's server in the server's files**: one home's", ["CameraSource.Client"] = "**the same**",
    ["ILiteLlmClient, LiteLlmClient"] = "Feeding's old chat, which is off for good",
};
var clients = sources.SelectMany(s => Regex.Matches(s.Value, @"\.AddHttpClient(?:<([^>]+)>)?\((?:([A-Z][\w.]+),)?").Select(m => (File: s.Key, Who: m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))).ToList();
if (clients.Where(c => !outside.ContainsKey(c.Who)).ToList() is { Count: > 0 } strange) throw new InvalidOperationException("A client with no answer: " + string.Join(", ", strange));
Table(["Client", "Where", "What, and whose"], clients.Select(c => new[] { "`" + c.Who + "`", "`" + c.File + "`", outside[c.Who] }));
Say("Besides HTTP: PostgreSQL (`Pipeline.DataSource`, `ModuleDatabase`), the file store (`Files/`: S3 or Azure, the installation's), the sign-in provider (ASP.NET Core's own client), and traces (`OTEL_EXPORTER_OTLP_ENDPOINT`). All the installation's."); Say();

Say("## Settings that are the installation's"); Say();
var settings = modules.SelectMany(m => (m.Settings ?? []).Select(s => (Part: m.Id, Setting: s))).Concat(((IEnumerable)typeof(Foyer.Host.Parts.ModuleSet).GetProperty("Settings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(app.Services.GetRequiredService<Foyer.Host.Parts.ModuleSet>())!).Cast<object>()
    .Select(x => x as Setting ?? x.GetType().GetFields().Select(f => f.GetValue(x)).OfType<Setting>().FirstOrDefault() ?? x.GetType().GetProperties().Select(p => p.GetValue(x)).OfType<Setting>().First()).Select(s => (Part: s.Id.Split('.')[0], Setting: s))).DistinctBy(s => s.Setting.Id).OrderBy(s => s.Setting.Id, StringComparer.Ordinal).ToList();
var platform = settings.Where(s => s.Setting is { Highest: SettingLevel.Platform, Lowest: SettingLevel.Platform }).ToList();
Say($"{settings.Count} are declared. {platform.Count} are the platform's alone. The other {settings.Count - platform.Count} are a home's, a child's, a person's or a screen's, though whoever runs Foyer may narrow them."); Say();
foreach (var g in platform.GroupBy(s => s.Part)) Say($"- **{g.Key}** ({g.Count()}): {string.Join(", ", g.Select(s => "`" + s.Setting.Id.Split('.', 2)[1] + "`"))}");
Say(); Say("And what only the server's files say (`Parts/ServersOwn.cs`): " + string.Join(", ", Regex.Match(sources["Foyer.Host/Parts/ServersOwn.cs"], @"Keys =\s*\[(.*?)\];", RegexOptions.Singleline).Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => "`" + k.Trim('"') + "`")) + ".");
Say("Of those, one home's and not every home's: `Camera`, `Ecowitt`, `Home:FirstIn`, `Coles` (the search partner), and the home's own settings the files give a value."); Say();

Say("## What the two-household test has to go through"); Say();
var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
if (endpoints.Count == 0) endpoints = [.. ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()];
string PartOf(string path) => modules.Select(m => m.Id).FirstOrDefault(id => path.TrimStart('/').StartsWith(id + "/", StringComparison.Ordinal) || path.Trim('/') == id) ?? "home";
var rpcs = endpoints.Select(e => (End: e, Grpc: e.Metadata.GetMetadata<Grpc.AspNetCore.Server.GrpcMethodMetadata>())).Where(e => e.Grpc is not null).DistinctBy(e => e.Grpc!.Method.FullName).ToList();
static bool TakesId(MessageDescriptor m, int deep = 0) => m.Fields.InDeclarationOrder().Any(f => Regex.IsMatch(f.Name, "(^|_)(id|ids|key|keys)$") || deep < 2 && f.FieldType == FieldType.Message && !f.MessageType.File.Package.StartsWith("google", StringComparison.Ordinal) && TakesId(f.MessageType, deep + 1));
string PackagePart(string full) => full.TrimStart('/').Split('.')[0] is "foyer" ? "home" : full.TrimStart('/').Split('.')[0];
var pages = endpoints.Where(e => e.Metadata.Any(m => m.GetType().Name == "ComponentTypeMetadata")).ToList();
var others = endpoints.Where(e => e.Metadata.GetMetadata<Grpc.AspNetCore.Server.GrpcMethodMetadata>() is null && !pages.Contains(e) && e.RoutePattern.RawText is { } p && !p.Contains("_assets", StringComparison.Ordinal) && !p.Contains("unimplemented", StringComparison.OrdinalIgnoreCase)).ToList();
Table(["Part", "Methods", "of them take an id", "Pages", "of them have one in the address", "Other addresses", "Assistants' tools"], modules.Select(m => m.Id).Prepend("home").Distinct().Select(part => new[]
{
    part, $"{rpcs.Count(r => PackagePart(r.Grpc!.Method.FullName) == part)}", $"{rpcs.Count(r => PackagePart(r.Grpc!.Method.FullName) == part && TakesId((MessageDescriptor)r.Grpc!.Method.GetType().GenericTypeArguments[0].GetProperty("Descriptor")!.GetValue(null)!))}",
    $"{pages.Count(e => PartOf(e.RoutePattern.RawText!) == part)}", $"{pages.Count(e => PartOf(e.RoutePattern.RawText!) == part && e.RoutePattern.Parameters.Count > 0)}", $"{others.Count(e => PartOf(e.RoutePattern.RawText!) == part)}",
    $"{AppDomain.CurrentDomain.GetAssemblies().Where(a => Mine2(a.GetName().Name!, part)).SelectMany(a => a.GetTypes()).SelectMany(t => t.GetMethods()).Count(m => m.GetCustomAttributesData().Any(c => c.AttributeType.Name == "McpServerToolAttribute"))}",
}));
static bool Mine2(string assembly, string part) => part == "home" ? assembly == "Foyer.Host" : assembly.StartsWith(part, StringComparison.OrdinalIgnoreCase);
Say("The test lists these itself, from the running app, so none can be left out (`docs/design/homes-apart.md`).");

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(into))!);
File.WriteAllText(into, o.ToString());
await app.StopAsync();
Directory.Delete(keys, true);
if (unanswered.Count + unfound.Count > 0) { Console.Error.WriteLine("Kept in memory with no answer: " + string.Join(", ", unanswered) + "\nAnswers for what isn't there: " + string.Join(", ", unfound)); return 1; }
return 0;
