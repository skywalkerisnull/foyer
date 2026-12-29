using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Potager.Rules;

namespace Potager.IntegrationTests;

/// <summary>The harvest is saved whatever Mise does; only the offer comes and goes.</summary>
public partial class PantryLinkTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    private const string Offer = "Put it in Mise&#x27;s pantry too", Quiet = "Mise isn&#x27;t available just now";

    private static async Task<JsonNode> PickAsync(HttpClient api, string plant, bool pantry = true, double grams = 500) =>
        await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = await api.PlantAsync(plant), amount = grams, unit = "HARVEST_UNIT_GRAM" }, putInPantry = pantry });

    private static async Task<JsonNode?> InGardenAsync(HttpClient api, string name) =>
        (await api.ReadAsync("/mise/v1/pantry-items")).All("items").SingleOrDefault(i => (string)i!["location"]! == "PANTRY_LOCATION_GARDEN" && string.Equals((string)i["name"]!, name, StringComparison.OrdinalIgnoreCase));

    private static async Task<string> PageAsync(HttpClient who, string path)
    {
        using var answer = await who.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return (await answer.Content.ReadAsStringAsync(Ct)).Replace("Mise's", "Mise&#x27;s").Replace("isn't", "isn&#x27;t");
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_a_child_picks_goes_in_the_pantry_as_them(bool split)
    {
        var heard = new Heard();
        await using var foyer = await StartAsync(split, heard);
        using var child = await foyer.ApiAsync("child");
        Assert.Contains(Offer, await PageAsync(await foyer.SignInAsync("child-robin"), "/potager/harvests/new"));
        var saved = await PickAsync(child, "Tomatoes");
        Assert.True(((string)saved["pantry"]!, (bool)saved["harvest"]!["inPantry"]!) == ("PANTRY_READY", true), $"{saved["pantry"]}\n" + string.Join('\n', heard.Lines));
        var item = (await InGardenAsync(child, "Tomatoes"))!;
        Assert.True((bool)item["inSeason"]!);
        Assert.Matches("^Picked .*: 500 g$", (string)item["note"]!);

        // Again is the same one, and a note of their own is theirs.
        await PickAsync(child, "Tomatoes", grams: 750);
        Assert.EndsWith("750 g", (string)(await InGardenAsync(child, "Tomatoes"))!["note"]!);
        (await child.PutAsJsonAsync("/mise/v1/pantry-items/" + (string)item["id"]!, new { name = "tomato", location = "PANTRY_LOCATION_GARDEN", note = "By the gate" }, Ct)).EnsureSuccessStatusCode();
        await PickAsync(child, "Tomatoes");
        var kept = (await InGardenAsync(child, "tomato"))!;
        Assert.Equal(("By the gate", true), ((string)kept["note"]!, (bool)kept["inSeason"]!));

        // Not asked for: Mise hears nothing, and it can be put there later.
        var quiet = await PickAsync(child, "Basil", pantry: false);
        Assert.Equal("PANTRY_UNSPECIFIED", (string)quiet["pantry"]!);
        Assert.Null(await InGardenAsync(child, "Basil"));
        var later = await child.AddAsync($"/potager/v1/harvests/{(string)quiet["harvest"]!["id"]!}:putInPantry", new { });
        Assert.Equal("PANTRY_READY", (string)later["pantry"]!);
        Assert.NotNull(await InGardenAsync(child, "Basil"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task With_mise_off_or_closed_to_them_there_is_no_sign_of_it(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        var robin = await foyer.SignInAsync("child-robin");
        // Closed to these two children, and not to the adult.
        foreach (var p in (await api.ReadAsync("/v1/people")).All("people").Where(p => ((string)p!["role"]!).EndsWith("CHILD", StringComparison.Ordinal)))
        {
            (await api.PatchAsJsonAsync($"/v1/people/{(string)p!["id"]!}/access", new { changes = new Dictionary<string, bool> { ["mise"] = false } }, Ct)).EnsureSuccessStatusCode();
        }

        await Arrangement.SettleAsync();
        await NoneAsync(child, robin);
        Assert.Equal("PANTRY_READY", (string)(await PickAsync(api, "Carrots"))["pantry"]!);

        (await api.PutAsJsonAsync("/v1/parts/mise", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await NoneAsync(api, await foyer.SignInAsync("alex"));

        static async Task NoneAsync(HttpClient api, HttpClient browser)
        {
            var saved = await PickAsync(api, "Zucchini");
            Assert.NotNull(saved["harvest"]!["id"]);
            Assert.Equal("PANTRY_UNSPECIFIED", (string)saved["pantry"]!);
            Assert.False((bool)saved["harvest"]!["pantryWaiting"]!);
            Assert.Equal("PANTRY_UNSPECIFIED", (string)(await api.ReadAsync("/potager/v1/harvests"))["pantry"]!);
            foreach (var path in (string[])["/potager/harvests/new", "/potager/harvests", "/potager/harvests?pantry=waiting"])
            {
                var page = await PageAsync(browser, path);
                Assert.DoesNotContain("pantry", page[page.IndexOf("<main", StringComparison.Ordinal)..], StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Mise", page[page.IndexOf("<main", StringComparison.Ordinal)..], StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task With_mise_stopped_the_harvest_is_kept_and_can_be_tried_again()
    {
        // It has failed once and not said why, so what each container says of Mise is kept, to be shown if it does again.
        var (heard, clock) = (new Heard(), System.Diagnostics.Stopwatch.StartNew());
        await using var foyer = await StartAsync(true, heard);
        using var api = await foyer.ApiAsync("parent");
        var alex = await foyer.SignInAsync("alex");
        await foyer.StopOneAsync("mise");
        heard.Add($"{clock.ElapsedMilliseconds} ms: Mise was stopped");

        // Stopped cleanly or not, the page answers in good time and says so.
        var token = Token().Match(await PageAsync(alex, "/potager/harvests/new")).Groups[1].Value;
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        using var posted = await alex.PostAsync("/potager/harvests/new", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["_handler"] = "harvest", ["Form.What"] = "plant:" + await api.PlantAsync("Beans"), ["Form.Amount"] = "1,5", ["Form.Unit"] = "Kilogram", ["Form.On"] = Garden.Day(0), ["Form.InPantry"] = "true",
        }), Ct);
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(6));
        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.EndsWith("&pantry=waiting", posted.Headers.Location!.ToString());
        var page = await PageAsync(alex, posted.Headers.Location.ToString());
        Assert.Contains("The harvest is saved.", page);
        Assert.Contains("Beans, 1.5 kg", page);
        Assert.Contains("Try again", page);
        Assert.Contains(Quiet, page);

        await foyer.StartOneAsync("mise");
        heard.Add($"{clock.ElapsedMilliseconds} ms: Mise was started");
        await Arrangement.SettleAsync();
        page = await PageAsync(alex, "/potager/harvests");
        Assert.DoesNotContain(Quiet, page);
        var id = (string)(await api.ReadAsync("/potager/v1/harvests"))["harvests"]![0]!["id"]!;
        heard.Add($"{clock.ElapsedMilliseconds} ms: tried again");
        using var again = await alex.PostAsync("/potager/harvests/pantry", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value, ["id"] = id, ["on"] = Garden.Day(0) }), Ct);
        if (again.Headers.Location?.ToString().EndsWith("&pantry=in", StringComparison.Ordinal) != true)
        {
            heard.Add($"{clock.ElapsedMilliseconds} ms: answered {(int)again.StatusCode} {again.Headers.Location}");
            using var asked = await api.GetAsync("/mise/v1/pantry-items", Ct);
            heard.Add($"{clock.ElapsedMilliseconds} ms: Mise's pantry answered {(int)asked.StatusCode} {await asked.Content.ReadAsStringAsync(Ct)}");
            Assert.Fail("It didn't go in the pantry.\n" + string.Join('\n', heard.Lines));
        }

        Assert.NotNull(await InGardenAsync(api, "Beans"));
        Assert.DoesNotContain("Try again", await PageAsync(alex, "/potager/harvests"));
    }

    /// <summary>Mise's first answer on a busy machine can take longer than the garden waits, so here it's given longer. How long it waits is SprayDiaryTests' to check.</summary>
    /// <param name="heard">Keeps what each container says.</param>
    private Task<Arrangement> StartAsync(bool split, Heard? heard = null) => Arrangement.StartAsync(services, split, ["mise", "potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], s =>
    {
        Arrangement.NoRounds(s);
        var theirs = s.Last(d => d.ServiceType == typeof(ISettings)).ImplementationFactory!;
        s.AddSingleton<ISettings>(sp => new Patient((ISettings)theirs(sp)));
        if (heard is not null) s.AddSingleton<ILoggerProvider>(heard);
    }, "--Logging:LogLevel:Default=Warning");

    /// <summary>As the home has them, but for a wait longer than anyone may choose.</summary>
    private sealed class Patient(ISettings settings) : ISettings
    {
        public T Get<T>(Setting<T> setting, Whom whom = default) => setting.Id == GardenSettings.PantryWait.Id ? (T)(object)TimeSpan.FromSeconds(30) : settings.Get(setting, whom);
    }

    private sealed class Heard : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        public void Add(string line) => Lines.Enqueue(line);
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Add($"{DateTime.UtcNow:HH:mm:ss.fff} {formatter(state, exception)} {exception?.GetType().Name} {exception?.Message}");
        public void Dispose() { }
    }

    [Fact]
    public async Task What_someone_wrote_in_the_pantry_is_theirs()
    {
        await using var foyer = await StartAsync(split: false);
        using var api = await foyer.ApiAsync("parent");
        foreach (var (plant, name, note) in new[] { ("Radishes", "radish", "By the gate"), ("Tomatoes", "Tomato", "Picked over by possums"), ("Beans", "beans", "Picked 3 January: 2 kg") })
        {
            await api.AddAsync("/mise/v1/pantry-items", new { name, location = "PANTRY_LOCATION_GARDEN", note });
            await PickAsync(api, plant);
            await PickAsync(api, plant);
            var item = (await InGardenAsync(api, name))!;
            Assert.Equal((name, note, true), ((string)item["name"]!, (string)item["note"]!, (bool)item["inSeason"]!));
        }

        // A mistake put right: what we wrote ourselves is ours to change, though its harvest has gone.
        var wrong = (string)(await PickAsync(api, "Basil", grams: 5000))["harvest"]!["id"]!;
        (await api.DeleteAsync("/potager/v1/harvests/" + wrong, Ct)).EnsureSuccessStatusCode();
        await PickAsync(api, "Basil", grams: 50);
        Assert.EndsWith(": 50 g", (string)(await InGardenAsync(api, "Basil"))!["note"]!);
    }

    [Fact]
    public async Task An_old_harvest_changes_nothing_in_the_pantry()
    {
        await using var foyer = await StartAsync(split: false);
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        await PickAsync(api, "Basil", grams: 70);
        var note = (string)(await InGardenAsync(api, "Basil"))!["note"]!;

        // Last week's, found on a piece of paper: the pantry already has something newer.
        Assert.Equal("PANTRY_READY", (string)(await OnAsync("Basil", -6, true))["pantry"]!);
        Assert.Equal(note, (string)(await InGardenAsync(api, "Basil"))!["note"]!);

        // Long ago, asked for at once or later: Mise isn't told, and it isn't offered.
        Assert.Equal("PANTRY_UNSPECIFIED", (string)(await OnAsync("Carrots", -300, true))["pantry"]!);
        var id = (string)(await OnAsync("Carrots", -300, false))["harvest"]!["id"]!;
        Assert.Equal("PANTRY_UNSPECIFIED", (string)(await api.AddAsync($"/potager/v1/harvests/{id}:putInPantry", new { }))["pantry"]!);
        Assert.Null(await InGardenAsync(api, "Carrots"));
        var page = await PageAsync(alex, "/potager/harvests?on=" + Garden.Day(-300));
        Assert.Contains("Carrots", page);
        Assert.DoesNotContain("Add to the pantry", page);
        Assert.DoesNotContain("Not in the pantry yet", page);

        async Task<JsonNode> OnAsync(string plant, int day, bool pantry) =>
            await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = await api.PlantAsync(plant), amount = 9, unit = "HARVEST_UNIT_EACH", pickedOn = Garden.Day(day) }, putInPantry = pantry });
    }

    [Fact]
    public async Task A_removed_harvest_doesnt_stand_in_a_later_ones_way()
    {
        await using var foyer = await StartAsync(split: false);
        using var api = await foyer.ApiAsync("parent");
        var wrong = (string)(await PickAsync(api, "Basil", grams: 5000))["harvest"]!["id"]!;
        (await api.DeleteAsync("/potager/v1/harvests/" + wrong, Ct)).EnsureSuccessStatusCode();
        var right = await api.AddAsync("/potager/v1/harvests", new { harvest = new { plantId = await api.PlantAsync("Basil"), amount = 50, unit = "HARVEST_UNIT_GRAM", pickedOn = Garden.Day(-1) }, putInPantry = true });
        Assert.Equal("PANTRY_READY", (string)right["pantry"]!);
        Assert.EndsWith(": 50 g", (string)(await InGardenAsync(api, "Basil"))!["note"]!);
    }

    /// <summary>Mise takes one new item at a time under a name, as its own key makes it: whoever comes second while the first is going in gets an error.</summary>
    [Fact]
    public async Task Pressed_twice_with_the_pantry_both_hear_its_in()
    {
        var (going, posts) = (0, 0);
        var builder = WebApplication.CreateBuilder();
        Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
        await using var mise = builder.Build();
        mise.Run(async c =>
        {
            c.Response.ContentType = "application/json";
            if (c.Request.Method == "GET") { await c.Response.WriteAsync("""{"items":[]}""", c.RequestAborted); return; }
            Interlocked.Increment(ref posts);
            if (Interlocked.Increment(ref going) > 1) { c.Response.StatusCode = 500; return; }
            await Task.Delay(600, c.RequestAborted);
            Interlocked.Exchange(ref going, 0);
            await c.Response.WriteAsync("""{"id":"1","name":"Basil"}""", c.RequestAborted);
        });
        await mise.StartAsync(Ct);
        await using var foyer = await Garden.StartAsync(services, split: false, null, $"--Self:FrontUrl={mise.Urls.First()}/");
        using var api = await foyer.ApiAsync("parent");
        var press = new { harvest = new { id = Guid.CreateVersion7(), plantId = await api.PlantAsync("Basil"), amount = 5, unit = "HARVEST_UNIT_GRAM" }, putInPantry = true };
        var both = await Task.WhenAll(api.AddAsync("/potager/v1/harvests", press), api.AddAsync("/potager/v1/harvests", press));
        Assert.All(both, b => Assert.Equal(("PANTRY_READY", true), ((string)b["pantry"]!, (bool)b["harvest"]!["inPantry"]!)));
        Assert.Equal(1, posts);

        // Two harvests of one plant at once are one after the other too.
        both = await Task.WhenAll(PickAsync(api, "Mint", grams: 5), PickAsync(api, "Mint", grams: 6));
        Assert.All(both, b => Assert.Equal("PANTRY_READY", (string)b["pantry"]!));
    }

    [Fact]
    public async Task Someone_closed_out_of_mise_leaves_anothers_harvest_waiting()
    {
        await using var foyer = await Garden.StartAsync(services, split: true);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await child.ReadAsync("/v1/assistants");
        await foyer.StopOneAsync("mise");
        var id = (string)(await PickAsync(api, "Beans"))["harvest"]!["id"]!;
        foreach (var p in (await api.ReadAsync("/v1/people")).All("people").Where(p => ((string)p!["role"]!).EndsWith("CHILD", StringComparison.Ordinal)))
        {
            (await api.PatchAsJsonAsync($"/v1/people/{(string)p!["id"]!}/access", new { changes = new Dictionary<string, bool> { ["mise"] = false } }, Ct)).EnsureSuccessStatusCode();
        }

        await Arrangement.SettleAsync();
        Assert.Equal("PANTRY_UNSPECIFIED", (string)(await child.AddAsync($"/potager/v1/harvests/{id}:putInPantry", new { }))["pantry"]!);
        Assert.True((bool)Assert.Single((await api.ReadAsync("/potager/v1/harvests")).All("harvests"))!["pantryWaiting"]!);
    }

    /// <summary>Only a stored item is "in the pantry". What can't work isn't offered again, and nobody's token follows a redirect.</summary>
    [Fact]
    public async Task What_mise_says_is_believed_only_when_its_an_answer()
    {
        var says = "";
        var asked = new System.Collections.Concurrent.ConcurrentQueue<(string Method, string Path, bool Cookie)>();
        Func<Task>? during = null;
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
        await using var mise = builder.Build();
        mise.Run(async c =>
        {
            asked.Enqueue((c.Request.Method, c.Request.Path, c.Request.Headers.Cookie.Count > 0));
            c.Response.Headers.SetCookie = "who=someone; path=/";
            var get = c.Request.Method == "GET";
            if (says.StartsWith('g') != get && says is not "302" && int.TryParse(says.TrimStart('g'), out _)) { await c.Response.WriteAsync("""{"items":[]}""", c.RequestAborted); return; }
            if (int.TryParse(says.TrimStart('g'), out var code))
            {
                (c.Response.StatusCode, c.Response.Headers.Location) = (code, "/elsewhere");
                return;
            }

            if (during is not null && get) await during();
            c.Response.ContentType = says == "html" && !get ? "text/html" : "application/json";
            await c.Response.WriteAsync(get ? """{"items":[]}""" : says switch { "html" => "<h1>Sign in to the wifi</h1>", "empty" => "{}", _ => """{"id":"1","name":"Basil"}""" }, c.RequestAborted);
        });
        await mise.StartAsync(Ct);
        await using var foyer = await Garden.StartAsync(services, split: false, null, $"--Self:FrontUrl={mise.Urls.First()}/");
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        foreach (var (answer, pantry, waiting) in new[]
        {
            ("html", "PANTRY_NOT_ANSWERING", true), ("empty", "PANTRY_NOT_ANSWERING", true), ("302", "PANTRY_NOT_ANSWERING", true), ("500", "PANTRY_NOT_ANSWERING", true), ("429", "PANTRY_NOT_ANSWERING", true),
            ("400", "PANTRY_REFUSED", false), ("401", "PANTRY_REFUSED", false), ("403", "PANTRY_REFUSED", false), ("g401", "PANTRY_REFUSED", false), ("g403", "PANTRY_REFUSED", false),
            // As if it weren't there: it was closed or turned off a moment ago.
            ("g404", "PANTRY_UNSPECIFIED", false),
            ("ok", "PANTRY_READY", false),
        })
        {
            says = answer;
            asked.Clear();
            var saved = await PickAsync(api, "Basil");
            Assert.Equal((answer, pantry, waiting), (answer, (string)saved["pantry"]!, (bool)saved["harvest"]!["pantryWaiting"]!));
            Assert.DoesNotContain(asked, a => a.Path == "/elsewhere" || a.Cookie);
        }

        says = "403";
        var page = await PageAsync(alex, "/potager/harvests/new");
        using var posted = await alex.PostAsync("/potager/harvests/new", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value, ["_handler"] = "harvest", ["Form.What"] = "plant:" + await api.PlantAsync("Mint"), ["Form.Amount"] = "2", ["Form.Unit"] = "Bunch", ["Form.On"] = Garden.Day(0), ["Form.InPantry"] = "true",
        }), Ct);
        Assert.EndsWith("&pantry=refused", posted.Headers.Location!.ToString());
        Assert.Contains("Mise wouldn&#x27;t take it", (await PageAsync(alex, posted.Headers.Location.ToString())).Replace("wouldn't", "wouldn&#x27;t"));

        // Removed by someone while Mise was being asked.
        says = "ok";
        during = async () =>
        {
            foreach (var h in (await api.ReadAsync("/potager/v1/harvests")).All("harvests")) (await api.DeleteAsync("/potager/v1/harvests/" + (string)h!["id"]!, Ct)).EnsureSuccessStatusCode();
        };
        using var gone = await api.PostAsJsonAsync("/potager/v1/harvests", new { harvest = new { plantId = await api.PlantAsync("Basil"), amount = 1, unit = "HARVEST_UNIT_BUNCH" }, putInPantry = true }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
