using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Foyer.Host.Parts;
using Google.Protobuf.Reflection;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

[assembly: AssemblyFixture(typeof(Foyer.Tests.Services))]

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Writes docs/design/homes-apart/inventory.md: what <see cref="Found"/> finds beside what <see cref="Whose"/> says, for someone to read. It checks nothing, so it's only run when it's asked for.</summary>
public sealed partial class InventoryTests(Found found) : IClassFixture<Found>
{
    private readonly StringBuilder page = new();

    private void Say(string line = "") => page.Append(line).Append('\n');

    private void Table(string[] head, IEnumerable<string[]> rows)
    {
        Say("| " + string.Join(" | ", head) + " |");
        Say("|" + string.Concat(head.Select(_ => "---|")));
        foreach (var row in rows) Say("| " + string.Join(" | ", row.Select(c => c.Replace("|", "\\|", StringComparison.Ordinal))) + " |");
        Say();
    }

    private void List(string title, string head, IEnumerable<KeyValuePair<string, string>> answers, string then = "Then")
    {
        Say(title);
        Say();
        Table([head, then], answers.Select(a => new[] { $"`{a.Key}`", a.Value }));
    }

    private static string Part(string table) => table.Split('.')[0];
    private static string Bare(string table) => table.Split('.')[1];

    [Fact]
    public async Task Write()
    {
        Say("# Inventory for keeping homes apart");
        Say();
        Say("Written from the code as built and a database just made. Don't edit it, run this again:");
        Say();
        Say("```bash");
        Say("dotnet test tests/Foyer.IntegrationTests --filter \"FullyQualifiedName~InventoryTests\" -- xUnit.Explicit=only");
        Say("```");
        Say();
        Say("What becomes of each thing is said in `tests/Foyer.IntegrationTests/HomesApart/Whose.cs`. The tests there fail for anything new that has no answer, so that list is always whole; this page is as it was when it was last written. The steps are those of [the plan](../homes-apart.md).");
        Say();
        Tables();
        await DatabaseAsync();
        Memory();
        Outside();
        Settings();
        Everything();
        Directory.CreateDirectory(Path.Combine(Found.Root, "results")); await File.WriteAllTextAsync(Path.Combine(Found.Root, "results/inventory.md"), page.ToString().TrimEnd('\n') + "\n", TestContext.Current.CancellationToken);
    }

    private void Tables()
    {
        var all = found.Catalogue;
        bool House(string table) => !Whose.Installations.ContainsKey(table);
        var inside = all.Points.Where(p => House(p.Table) && House(p.At)).ToList();
        var said = all.Uniques.Where(u => House(u.Table) && !u.HasId && !u.Columns.Contains(Catalogue.Home)).ToList();
        var rows = all.Tables.GroupBy(Part).Select(g => (Part: g.Key, Counts: (int[])[g.Count(), g.Count(Whose.Installations.ContainsKey), g.Count(Whose.Both.ContainsKey), g.Count(t => House(t) && !Whose.Both.ContainsKey(t)), g.Count(Whose.NotYetTables.Contains), inside.Count(p => Part(p.Table) == g.Key), said.Count(u => Part(u.Table) == g.Key)])).ToList();
        Say("## Tables");
        Say();
        Table(["Schema", "Tables", "Installation's", "Both, to be split", "A household's", "Not yet kept apart", "Foreign keys that take the household", "Unique indexes that need it and haven't"],
            [.. rows.Select(r => (string[])[r.Part, .. r.Counts.Select(Number)]), ["**All**", .. Enumerable.Range(0, 7).Select(i => $"**{rows.Sum(r => r.Counts[i])}**")]]);
        Say($"With the home in them and an old key still beside the new: {(Whose.OldKeyTables.Any() ? string.Join(", ", Whose.OldKeyTables.Select(t => $"`{t}`")) : "none")}.");
        Say();
        Say("### The installation's");
        Say();
        Table(["Table", "Why"], Whose.Installations.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new[] { t.Key, t.Value }));
        Say("### Both today, to be split");
        Say();
        Table(["Table", "Why"], Whose.Both.Select(t => new[] { t.Key, t.Value }));
        Say("### A household's");
        Say();
        Say("Everything a home wrote, chose or was told, and what was worked out or fetched for it.");
        Say();
        foreach (var g in all.Tables.Where(t => House(t) && !Whose.Both.ContainsKey(t)).GroupBy(Part)) Say($"- **{g.Key}** ({g.Count()}): {string.Join(", ", g.Select(t => $"`{Bare(t)}`"))}");
        Say();
        Say("### Rows that are there before anyone signs in");
        Say();
        Say("Each home needs its own, given as it begins and not by a migration.");
        Say();
        Table(["Table", "Rows", "What"], Whose.BeginsWith.Select(t => new[] { t.Key, Number((int)found.Filled[t.Key]), t.Value }));
        Say("### Keys that are the same in every home");
        Say();
        Say("A second home couldn't have its row until the key has the household.");
        Say();
        Table(["Table", "Key", "Held by", "Then"], all.Fixed.Where(f => House(f.Table) && !Whose.Both.ContainsKey(f.Table)).Select(f => new[] { f.Table, f.Column, $"`{f.By}`", Whose.FixedKeys[f.Table] }));
        Say("## Foreign keys");
        Say();
        Say($"{all.Points.Count} in all. {inside.Count} join two tables of a household's and take the household. They point at {inside.Select(p => p.At + string.Join(',', p.AtColumns)).Distinct().Count()} different keys, each of which needs a unique index with the household first. {inside.Count(p => p.Gone == "n")} set their column to nothing when the other row goes, and must name that one column. {inside.Count(p => Part(p.Table) != Part(p.At))} cross from a part into `home`.");
        Say();
        foreach (var g in inside.GroupBy(p => Part(p.Table)))
        {
            Say($"<details><summary>{g.Key}: {g.Count()}</summary>");
            Say();
            Table(["Table", "Columns", "Points at", "When that goes"], g.Select(p => new[] { Bare(p.Table), string.Join(", ", p.Columns), $"{(Part(p.At) == g.Key ? Bare(p.At) : $"**{p.At}**")} ({string.Join(", ", p.AtColumns)})", p.Gone switch { "c" => "cascade", "n" => "**set null**", "r" => "restrict", _ => "no action" } }));
            Say("</details>");
            Say();
        }

        Say("## Unique indexes");
        Say();
        Say($"{all.Uniques.Count} in all, {all.Uniques.Count(u => u.IsKey)} of them primary keys. {all.Uniques.Count(u => House(u.Table) && u.HasId)} of a household's have somebody's id in them (a uuid, a counted number, or a column that points at one), so two homes can't meet there once every foreign key has the household.");
        Say($"These {said.Count} are only of what people say, a date or a fixed value, or have an id that may be missing where two missing ones count as the same. Two homes would meet there, so they take the household, and `ON CONFLICT` names it. {said.Count(u => u.IsKey)} are primary keys.");
        Say();
        foreach (var g in said.GroupBy(u => Part(u.Table)))
        {
            Say($"<details><summary>{g.Key}: {g.Count()}</summary>");
            Say();
            Table(["Table", "Index", "On", ""], g.Select(u => new[] { Bare(u.Table), u.Name, On().Match(u.Text).Groups[1].Value + (u.Where.Length > 0 ? " where " + u.Where : ""), u.IsKey ? "primary key" : "" }));
            Say("</details>");
            Say();
        }
    }

    private async Task DatabaseAsync()
    {
        // An index whose operators PostgreSQL doesn't call leakproof can't be used under a policy.
        var leaky = await found.AskAsync($"""
            SELECT DISTINCT n.nspname || '.' || c.relname, ic.relname, am.amname FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_am am ON am.oid = ic.relam JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN {Found.Schemas} AND NOT i.indisunique AND EXISTS (SELECT 1 FROM unnest(i.indclass::oid[]) oc JOIN pg_opclass opc ON opc.oid = oc JOIN pg_amop ao ON ao.amopfamily = opc.opcfamily JOIN pg_operator o ON o.oid = ao.amopopr JOIN pg_proc p ON p.oid = o.oprcode
              WHERE NOT p.proleakproof AND ao.amoplefttype = opc.opcintype AND (am.amname <> 'btree' OR ao.amoprighttype = opc.opcintype)) ORDER BY 1, 2
            """);
        var bytes = await found.AskAsync($"SELECT n.nspname || '.' || c.relname || '.' || a.attname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE a.atttypid = 'bytea'::regtype AND c.relkind = 'r' AND n.nspname IN {Found.Schemas} ORDER BY 1");
        var extensions = await found.AskAsync("SELECT e.extname, n.nspname FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname <> 'plpgsql' ORDER BY 1");
        var indexes = (await found.AskAsync($"SELECT count(*), count(*) FILTER (WHERE i.indnatts = 1 AND i.indisunique AND a.atttypid IN ('uuid'::regtype, 'int4'::regtype, 'int8'::regtype)) FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = i.indkey[0] WHERE n.nspname IN {Found.Schemas}"))[0];
        Say("## Other things in the database");
        Say();
        Say($"- **For speed the household goes first in the other indexes too** ([measured](measured.md)), but for a key that is one id by itself: there are {indexes[0]} indexes, and {indexes[1]} are one id by itself.");
        foreach (var t in Whose.Triggers) Say($"- **Trigger** `{t.Key}`: {t.Value}.");
        foreach (var t in Whose.Overlaps) Say($"- **Rule of overlap** `{t.Key}`: {t.Value}.");
        Say("- **Views**: none that reads as its owner. One made later needs `security_invoker`.");
        Say($"- **Indexes a policy puts out of use**, as their operators aren't called leakproof: {string.Join(", ", leaky.Select(l => $"`{l[1]}` on `{l[0]}` ({l[2]})"))}.");
        Say($"- **Extensions**: {string.Join(", ", extensions.Select(e => $"`{e[0]}` in `{e[1]}`"))}. Only the owner may add one.");
        Say($"- **Columns of bytes** (files, what's encrypted, prints): {string.Join(", ", bytes.Select(b => $"`{b[0]}`"))}.");
        Say();
        List("### SQL by hand", "File (`RawSqlTests` says why)", Whose.Sql);
        List("### Connections opened by hand", "File", Whose.OpensByHand);
        List("### Whole tables held", "Where", Whose.WholeTables);
        var turns = found.Each(Turn()).Where(t => !t.File.EndsWith("TurnTaking.cs", StringComparison.Ordinal)).ToList();
        Say($"Besides these, {turns.Count} turns are taken, in {turns.Select(t => t.File).Distinct().Count()} files, by a name that's the same for every home. `TurnTaking` puts the home in each. The migrations' own (`ModuleDatabase`) stays everyone's.");
        Say();
    }

    private void Memory()
    {
        var all = found.Kept.Concat(found.Statics).ToDictionary();
        Say("## Kept in memory");
        Say();
        Say("Every singleton and background service of ours with something in it that can change, and every static that can.");
        Say();
        foreach (var (title, answers) in new[] { ("### Has to change", Whose.MemoryHasToChange), ("### Right as it is", Whose.MemoryIsFine) })
        {
            Say(title);
            Say();
            Table(["What", "Holds", "Then"], answers.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => new[] { $"`{a.Key}`", all[a.Key], a.Value }));
        }

        Say($"Left out: {found.OnlyRead} static lists of words and figures that are only read, and what has nothing that changes.");
        Say();
        List("### Wrong, or only looser, once two containers run the same part", "What", Whose.SeveralContainers, "Why");
        List("### Caches everybody shares", "File", Whose.Caches);
        List("### Queues in memory", "File", Whose.Channels);
        List("### Live pages", "Hub", Whose.Hubs);
        List("### What tells them something", "File", Whose.ToldByHubs);
        Say("## Background services");
        Say();
        Say($"{found.Workers.Count} run. In the code and never started: {string.Join(", ", Whose.NeverStarted.Select(n => $"`{n}`"))}.");
        Say();
        List("### Has to change", "Service", Whose.WorkHasToChange);
        List("### Right as it is", "Service", Whose.WorkIsFine);
    }

    private void Outside()
    {
        Say("## Files in the store");
        Say();
        Say("Names are `{part}/{name}`, and the mark `foyer-mark.txt` is beside the parts' folders. Each becomes `homes/{household}/{part}/{name}`, put there by `PartFiles` and not by the part.");
        Say();
        Table(["Part", "Names"], Whose.Files.Select(f => new[] { f.Key, f.Value }));
        Say("## What Foyer connects to");
        Say();
        Table(["Client", "Where", "What, and whose"], found.Each(Client()).Select(c => new[] { $"`{c.What}`", $"`{c.File}`", Whose.Clients[c.What] }));
        List("Without a client of its own:", "File", Whose.Sockets, "What");
        Say("Besides: PostgreSQL, the sign-in provider (ASP.NET Core's own client), and traces (`OTEL_EXPORTER_OTLP_ENDPOINT`). All the installation's.");
        Say();
    }

    private void Settings()
    {
        var all = found.Foyer.Front.Services.GetRequiredService<ModuleSet>().Settings.Select(s => s.Setting).DistinctBy(s => s.Id).OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        var platform = all.Where(s => s is { Highest: SettingLevel.Platform, Lowest: SettingLevel.Platform }).ToList();
        Say("## Settings");
        Say();
        Say($"{all.Count} are declared. Each says itself who may set it. {platform.Count} are the platform's alone. The other {all.Count - platform.Count} are a home's, a child's, a person's or a screen's, though whoever runs Foyer may narrow them. The platform's:");
        Say();
        foreach (var g in platform.GroupBy(s => s.Id.Split('.')[0])) Say($"- **{g.Key}** ({g.Count()}): {string.Join(", ", g.Select(s => $"`{s.Id.Split('.', 2)[1]}`"))}");
        Say();
        List("What only the server's files say:", "Key", Whose.ServersFiles, "Whose");
    }

    private void Everything()
    {
        var modules = found.Foyer.Front.Services.GetRequiredService<ModuleSet>().Known;
        var endpoints = ((IEndpointRouteBuilder)found.Foyer.Front).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().ToList();
        string PartOf(RouteEndpoint e) => modules.Select(m => m.Id).FirstOrDefault(id => e.RoutePattern.RawText!.Trim('/') is var path && (path == id || path.StartsWith(id + "/", StringComparison.Ordinal))) ?? "home";
        var methods = endpoints.Select(e => e.Metadata.GetMetadata<GrpcMethodMetadata>()).OfType<GrpcMethodMetadata>().Select(m => m.Method).DistinctBy(m => m.FullName).ToList();
        static string MethodsPart(string name) => name.TrimStart('/').Split('.')[0] is var first && first == "foyer" ? "home" : first;
        static bool Takes(global::Grpc.Core.IMethod m) => TakesId((MessageDescriptor)m.GetType().GenericTypeArguments[0].GetProperty("Descriptor")!.GetValue(null)!, 0);
        var pages = endpoints.Where(e => e.Metadata.Any(m => m.GetType().Name == "ComponentTypeMetadata")).ToList();
        var others = endpoints.Except(pages).Where(e => e.Metadata.GetMetadata<GrpcMethodMetadata>() is null && e.RoutePattern.RawText is { } p && !p.Contains("_assets", StringComparison.Ordinal) && !p.Contains("unimplemented", StringComparison.OrdinalIgnoreCase)).ToList();
        int Tools(string part) => AppDomain.CurrentDomain.GetAssemblies().Where(a => part == "home" ? a.GetName().Name == "Foyer.Host" : a.GetName().Name!.StartsWith(part, StringComparison.OrdinalIgnoreCase) && !a.GetName().Name!.Contains("Tests", StringComparison.Ordinal))
            .SelectMany(a => a.GetTypes()).SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)).Count(m => m.GetCustomAttributesData().Any(c => c.AttributeType.Name == "McpServerToolAttribute"));
        Say("## What the two-household test has to go through");
        Say();
        Table(["Part", "Methods", "of them take an id", "Pages", "of them have one in the address", "Other addresses", "Assistants' tools"], modules.Select(m => m.Id).Prepend("home").Distinct().Select(part => (string[])
        [
            part, Number(methods.Count(m => MethodsPart(m.FullName) == part)), Number(methods.Count(m => MethodsPart(m.FullName) == part && Takes(m))), Number(pages.Count(e => PartOf(e) == part)), Number(pages.Count(e => PartOf(e) == part && e.RoutePattern.Parameters.Count > 0)),
            Number(others.Count(e => PartOf(e) == part)), Number(Tools(part)),
        ]));
        Say("The test lists these itself, from the running app, so none can be left out.");
    }

    private static bool TakesId(MessageDescriptor message, int deep) =>
        message.Fields.InDeclarationOrder().Any(f => Id().IsMatch(f.Name) || (deep < 2 && f.FieldType == FieldType.Message && !f.MessageType.File.Package.StartsWith("google", StringComparison.Ordinal) && TakesId(f.MessageType, deep + 1)));

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"USING \w+ (\(.*?\))( NULLS| WHERE|$)")]
    private static partial Regex On();

    [GeneratedRegex("(^|_)(id|ids|key|keys)$")]
    private static partial Regex Id();

    [GeneratedRegex(@"\.(TakeTurnAsync|ShareTurnAsync)\(")]
    private static partial Regex Turn();

    [GeneratedRegex(@"\.AddHttpClient(?:<([^>]+)>)?\((?:([A-Z][\w.]+),)?")]
    private static partial Regex Client();
}
