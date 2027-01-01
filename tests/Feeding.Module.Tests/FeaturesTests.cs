using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Mcp;
using Feeding.Module.Tests.Api;
using Feeding.Module.Web;
using Foyer;
using Google.Api;
using Google.Protobuf.Reflection;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests;

/// <summary>What of Feeding can be turned off: everything says what it's of, and is gone and refused when that's off, for the household and for one child.</summary>
public partial class FeaturesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly HashSet<string> Ids = [.. Switches.All.Select(f => f.Id)];

    private static IReadOnlyList<MethodDescriptor> Methods => [.. typeof(TodayReflection).Assembly.GetTypes().Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal))
        .Select(t => (FileDescriptor)t.GetProperty("Descriptor")!.GetValue(null)!).SelectMany(f => f.Services).SelectMany(s => s.Methods)];

    [GeneratedRegex("case \"([a-z]+)\"|or \"([a-z]+)\"")] private static partial Regex Cases();
    [GeneratedRegex(@"\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\}")] private static partial Regex Place();

    [Fact]
    public void Every_kind_form_chart_and_file_says_what_it_is_of()
    {
        foreach (var kind in Enum.GetValues<EntryKind>().Where(k => k != EntryKind.Unspecified)) Assert.Contains(Switches.Of(kind), Ids);
        foreach (var kind in Enum.GetValues<Entry>()) Assert.Contains(Switches.OfKind(kind.ToString().ToLowerInvariant())!, Ids);
        foreach (var kind in Marks.ToLog.Select(k => k.Kind).Concat(Logbook.Kinds).Concat(Corrections.Kinds)) Assert.Contains(Switches.OfKind(kind)!, Ids);
        foreach (var kind in Enum.GetValues<FileKind>().Where(k => k is not (FileKind.Unspecified or FileKind.Everything or FileKind.Workbook))) Assert.Contains(Switches.Of(kind)!, Ids);
        var charts = new FeedingModule().Info.Tabs.Single(t => t.Name == "Charts").Under!;
        Assert.Equal(ChartAt.All.Select(c => (string?)Switches.OfChart(c.Name)), charts.Select(u => u.Feature));
        Assert.All(charts, u => Assert.Contains(u.Feature!, Ids));
        Assert.Equal(Switches.Camera, new FeedingModule().Info.Tabs.Single(t => t.Name == "Camera").Feature);

        // Every form there is, by the one component that draws them.
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "buf.yaml"))) root = Path.GetDirectoryName(root)!;
        var forms = Cases().Matches(File.ReadAllText(Path.Combine(root, "src/Modules/Feeding.Module/Web/Partials/LogForm.razor")).Split("@code")[0]).Select(m => m.Groups[1].Value + m.Groups[2].Value).ToList();
        Assert.True(forms.Count >= 14, string.Join(' ', forms));
        Assert.All(forms, f => Assert.True(Switches.Kinds.ContainsKey(f), $"Say in Switches what the form '{f}' is of."));
        Assert.All(Switches.Kinds.Values.OfType<string>(), f => Assert.Contains(f, Ids));
    }

    /// <summary>What an address, a method or a tool says it's of. One that says nothing, or two things, is a mistake.</summary>
    private static string? Wrong(string what, IReadOnlyCollection<object> says) =>
        (says.OfType<NeedsFeatureAttribute>().Any() ? 1 : 0) + (says.OfType<OfFeaturesAttribute>().Any() ? 1 : 0) != 1 ? $"{what} doesn't say what it's of, once."
        : says.OfType<NeedsFeatureAttribute>().Select(n => n.Feature).Concat(says.OfType<AnyFeatureAttribute>().SelectMany(a => a.Features)).FirstOrDefault(f => !Ids.Contains(f)) is { } unknown ? $"{what} is of {unknown}, which there isn't." : null;

    private static IReadOnlyList<RouteEndpoint> Addresses(FeedingApp app) => [.. app.Own.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
        .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("feeding", StringComparison.OrdinalIgnoreCase) && !e.RoutePattern.RawText.Contains("_assets", StringComparison.Ordinal)
            // Foyer's own, for every part: its first page, and what's asked of it for Home and the rest.
            && e.RoutePattern.RawText.Trim('/') != "feeding" && !e.RoutePattern.RawText.Contains("/_parts/", StringComparison.Ordinal))];

    [Fact]
    public async Task Every_page_piece_and_method_says_what_it_is_of()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var all = Addresses(app);
        Assert.True(all.Count > 100, $"Only {all.Count} found.");
        // The shell adds gRPC's own answers for a method there isn't.
        var wrong = all.Where(e => !e.DisplayName!.Contains("Unimplemented", StringComparison.Ordinal)).Select(e => Wrong(e.RoutePattern.RawText!, [.. e.Metadata])).OfType<string>().Distinct().ToList();
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.Equal(Methods.Select(m => m.FullName).Order(), all.Select(e => e.Metadata.GetMetadata<GrpcMethodMetadata>()?.Method.FullName.Trim('/').Replace('/', '.')).OfType<string>().Distinct().Order());
    }

    [Fact]
    public async Task Every_tool_is_of_what_it_calls()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var of = Addresses(app).Where(e => e.Metadata.GetMetadata<GrpcMethodMetadata>() is not null).GroupBy(e => e.Metadata.GetMetadata<GrpcMethodMetadata>()!.Method.Name).ToDictionary(g => g.Key, g => g.First().Metadata);
        List<string> wrong = [];
        foreach (var tool in new FeedingModule().Tools.SelectMany(t => t.GetMethods()).Where(m => m.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>() is not null))
        {
            var name = tool.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>()!.Name!;
            var own = tool.GetCustomAttributes().Where(a => a is NeedsFeatureAttribute or OfFeaturesAttribute).ToList();
            object[] says = own.Count > 0 ? [.. own] : [.. tool.DeclaringType!.GetCustomAttributes().Where(a => a is NeedsFeatureAttribute or OfFeaturesAttribute)];
            if (Wrong(name, says) is { } mistake) { wrong.Add(mistake); continue; }
            // Whatever a call of its needs, it says it needs.
            var needs = (tool.GetCustomAttribute<RpcAttribute>()?.Names ?? []).SelectMany(n => of[n].OfType<NeedsFeatureAttribute>()).Select(n => n.Feature).Distinct().ToList();
            if (needs.Count == 1 && !says.OfType<NeedsFeatureAttribute>().Any(n => n.Feature == needs[0])) wrong.Add($"{name} calls what's of {needs[0]}, and doesn't say so.");
            if (needs.Count > 1 && says is not [ByKindAttribute]) wrong.Add($"{name} calls what's of {string.Join(", ", needs)}, so it goes by the kind.");
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    /// <summary>Asks for everything there is as each feature is turned off, for one of two children or for the household.</summary>
    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public async Task What_is_off_is_not_there_and_takes_nothing_and_the_rest_is_as_it_was(bool split, bool household)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split, "--Camera:Gateway=http://127.0.0.1:1/nursery/whep");
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg.Id } } });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        var second = await ChildrenTests.SecondAsync(api);
        var adult = await app.SignInAsync("sam");
        await app.GiveAsync("feeding.clear", "sam");
        // Of the second child, whose switches are turned.
        var served = (await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { BabyId = second, TimeZone = "UTC", FoodIds = { egg.Id } })).Servings[0].Id;
        var ids = new Dictionary<string, int>
        {
            ["feed"] = (await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Breast = true })).Id, ["nappy"] = (await api.PostAsync<Nappy>($"nappies?baby_id={second}", new Nappy { Wet = NappySize.Small })).Id,
            ["sleep"] = (await api.PostAsync<Sleep>($"sleeps?baby_id={second}", new Sleep { StartTime = Rest.Ago(3), EndTime = Rest.Ago(2) })).Id, ["dose"] = (await api.PostAsync<Dose>($"doses?baby_id={second}", new Dose { MedicineId = medicine.Id })).Id,
            ["measurement"] = (await api.PostAsync<Measurement>($"measurements?baby_id={second}", new Measurement { WeightKg = 5 })).Id, ["event"] = (await api.PostAsync<Event>($"events?baby_id={second}", new Event { Title = "Smiled", Category = EventCategory.Milestone })).Id,
            ["reaction"] = (await api.PostAsync<Reaction>($"reactions?time_zone=UTC&baby_id={second}", new Reaction { Description = "Rash", Severity = ReactionSeverity.Mild })).Id, ["solids"] = int.Parse(served[5..], System.Globalization.CultureInfo.InvariantCulture),
        };
        Assert.Equal(ids.Keys.Order(), Logbook.Kinds.Order());
        // The same again, deleted, to be read.
        var gone = new Dictionary<string, int>();
        foreach (var (kind, list) in new[] { ("feed", "feeds"), ("nappy", "nappies"), ("sleep", "sleeps"), ("dose", "doses"), ("measurement", "measurements"), ("event", "events"), ("reaction", "reactions") })
        {
            using var read = await api.GetAsync($"/feeding/v1/{list}/{ids[kind]}?baby_id={second}", Ct);
            var copy = System.Text.Json.Nodes.JsonNode.Parse(await read.Content.ReadAsStringAsync(Ct))!.AsObject();
            foreach (var name in (string[])["id", "clientId", "updateTime"]) copy.Remove(name);
            // A sleep can't be inside another.
            if (kind == "sleep") (copy["startTime"], copy["endTime"]) = ($"{DateTime.UtcNow.AddHours(-9):yyyy-MM-ddTHH:mm:ssZ}", $"{DateTime.UtcNow.AddHours(-8):yyyy-MM-ddTHH:mm:ssZ}");
            using var made = await api.PostAsync($"/feeding/v1/{list}?baby_id={second}&time_zone=UTC", new StringContent(copy.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), Ct);
            Assert.True(made.IsSuccessStatusCode, $"{kind}: {await made.Content.ReadAsStringAsync(Ct)}");
            gone[kind] = (int)System.Text.Json.Nodes.JsonNode.Parse(await made.Content.ReadAsStringAsync(Ct))!["id"]!;
            using (await api.DeleteAsync($"/feeding/v1/{list}/{gone[kind]}?baby_id={second}", Ct)) { }
        }

        var again = (await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { BabyId = second, TimeZone = "UTC", FoodIds = { egg.Id } })).Servings[0].Id;
        using (await api.DeleteAsync($"/feeding/v1/servings/{again}?baby_id={second}", Ct)) { }
        gone["solids"] = int.Parse(again[5..], System.Globalization.CultureInfo.InvariantCulture);

        var pages = typeof(FeedingModule).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<RouteAttribute>(false).Select(r => (r.Template, Says: t.GetCustomAttributes().ToList()))).SelectMany(p => (p.Template switch
        {
            "/feeding/foods/{Id:int}" => [($"/feeding/foods/{egg.Id}", null)], "/feeding/meals/{Id:int}" => [($"/feeding/meals/{brunch.Id}", null)], "/feeding/medicines/{Id:int}" => [($"/feeding/medicines/{medicine.Id}", null)],
            "/feeding/solids/sitting/{Id}" => [($"/feeding/solids/sitting/{served}", null)], "/feeding/solids/plan/{Date}/{Meal}" => [($"/feeding/solids/plan/{DateTime.UtcNow:yyyy-MM-dd}/lunch", null)],
            "/feeding/timeline/{Kind}/{Id:int}" => ids.Select(k => ($"/feeding/timeline/{k.Key}/{k.Value}?alone=true", (string?)Switches.OfKind(k.Key))), "/feeding/timeline/{Kind}/{Id:int}/deleted" => gone.Select(k => ($"/feeding/timeline/{k.Key}/{k.Value}/deleted", (string?)Switches.OfKind(k.Key))),
            "/feeding/log/{Kind}" => Logbook.Kinds.Select(k => ($"/feeding/log/{k}", (string?)Switches.OfKind(k))),
            "/feeding/charts/{Name}" => ChartAt.All.Select(c => ($"/feeding/charts/{c.Name}", (string?)Switches.OfChart(c.Name))), "/feeding/lumen/{Id:int}" => [],
            _ => (IEnumerable<(string, string?)>)[(p.Template, null)],
        }).Select(a => (Address: a.Item1, Of: a.Item2 ?? p.Says.OfType<NeedsFeatureAttribute>().SingleOrDefault()?.Feature))).ToList();
        Assert.DoesNotContain(pages, p => p.Address.Contains('{', StringComparison.Ordinal));
        var methods = Addresses(app).Where(e => e.Metadata.GetMetadata<GrpcMethodMetadata>() is not null).GroupBy(e => e.Metadata.GetMetadata<GrpcMethodMetadata>()!.Method.Name).ToDictionary(g => g.Key, g => g.First().Metadata);

        List<string> wrong = [];
        // Other milk is off until a home chooses it, and a child's own switch only narrows the home's.
        await app.TurnAsync(Switches.OtherMilk, true);
        foreach (var feature in Switches.All.Where(f => household || f.ForEach))
        {
            await app.TurnAsync(feature.Id, false, household ? null : second);
            foreach (var child in (int[])[1, second])
            {
                var off = household || child == second;
                foreach (var (address, of) in pages)
                {
                    // An entry is the second child's.
                    if (child == 1 && address.StartsWith("/feeding/timeline/", StringComparison.Ordinal) || child == 1 && address.Contains("/sitting/", StringComparison.Ordinal)) continue;
                    using var answer = await adult.GetAsync($"{address}{(address.Contains('?', StringComparison.Ordinal) ? '&' : '?')}baby={child}", Ct);
                    var expected = off && of == feature.Id ? HttpStatusCode.NotFound : HttpStatusCode.OK;
                    if (answer.StatusCode != expected) wrong.Add($"{feature.Id} off, child {child}: {address} {(int)answer.StatusCode}");
                }

                foreach (var method in Methods)
                {
                    // One that's asked of no child is for all of them, so only the household's switch is for it.
                    var theirs = method.InputType.FindFieldByName("baby_id") is not null && !methods[method.Name].OfType<EveryChildsAttribute>().Any();
                    // Asked here about a medicine still to be given (DoseGrpcService).
                    var needs = off && (household || theirs) && (method.Name == "GetDoseCheck" ? feature.Id == Switches.Medicines : methods[method.Name].OfType<NeedsFeatureAttribute>().Any(n => n.Feature == feature.Id));
                    var refused = await OffAsync(api, method, child);
                    if (refused != needs) wrong.Add($"{feature.Id} off, child {child}: {method.Name} {(refused ? "was" : "wasn't")} refused");
                }
            }

            await app.TurnAsync(feature.Id, true, household ? null : second);
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    /// <summary>Whether a method says it's turned off. Asked with nothing it could do, as it's refused before it looks.</summary>
    private static async Task<bool> OffAsync(HttpClient api, MethodDescriptor method, int child)
    {
        var rule = method.GetOptions()!.GetExtension(AnnotationsExtensions.Http)!;
        var (verb, path) = rule.PatternCase switch { HttpRule.PatternOneofCase.Get => (HttpMethod.Get, rule.Get), HttpRule.PatternOneofCase.Put => (HttpMethod.Put, rule.Put), HttpRule.PatternOneofCase.Post => (HttpMethod.Post, rule.Post), HttpRule.PatternOneofCase.Delete => (HttpMethod.Delete, rule.Delete), _ => (HttpMethod.Patch, rule.Patch) };
        // Never one that empties something.
        path = "/feeding" + Place().Replace(path, "999999");
        var whose = method.InputType.FindFieldByName("baby_id") is not null;
        if (whose && rule.Body != "*") path += $"?baby_id={child}";
        using var ask = new HttpRequestMessage(verb, path);
        if (rule.Body.Length > 0) ask.Content = new StringContent(whose && rule.Body == "*" ? $"{{\"babyId\":{child}}}" : "{}", Encoding.UTF8, method.Name == "ImportRecords" ? "application/octet-stream" : "application/json");
        using var answer = await api.SendAsync(ask, Ct);
        return answer.StatusCode == HttpStatusCode.BadRequest && await answer.Content.ReadAsStringAsync(Ct) is var said && Switches.All.Any(f => said.Contains($"{f.Title} is turned off", StringComparison.Ordinal));
    }
}
