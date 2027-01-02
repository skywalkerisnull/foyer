using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Models;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>Which model answers, who an adult agreed may receive what, and the door parts' own questions go through (ADR-0013).</summary>
public class ModelTests(Services services)
{
    private const string Near = "Nobody Pty Ltd", Far = "Elsewhere Inc, abroad";
    private static readonly string[] Two = [.. Arrangement.WithLumen, "--Lumen:Models:0:Alias=far", "--Lumen:Models:0:Title=Far away", "--Lumen:Models:0:SentTo=" + Far];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Arrangement> StartAsync(bool split = false)
    {
        var foyer = await Arrangement.StartAsync(services, split, ["alpha", "gamma"], () => [new Alpha(), new Gamma()], null, Two);
        foyer.Gateway.Aliases = ["mock", "far"];
        return foyer;
    }

    /// <summary>Told of all the part uses models for, or of just <paramref name="named"/>.</summary>
    private static async Task<HttpResponseMessage> AgreeAsync(HttpClient api, string part, string sentTo, bool agreed = true, string[]? named = null)
    {
        var parts = (await api.GetFromJsonAsync<JsonElement>("/v1/models", Ct)).GetProperty("parts").EnumerateArray();
        var uses = named ?? [.. parts.Where(p => p.GetProperty("id").GetString() == part).SelectMany(p => p.GetProperty("uses").EnumerateArray()).Select(u => u.GetProperty("id").GetString()!)];
        return await api.PostAsJsonAsync($"/v1/model-parts/{part}:agree", new { sentTo, agreed, uses }, Ct);
    }
    private static Task<HttpResponseMessage> ChooseAsync(HttpClient api, string of, string model) => api.PutAsJsonAsync("/v1/models/choices/" + of, new { model }, Ct);

    private static async Task<JsonElement> TalkAsync(HttpClient api, string text, string part = "", string id = "")
    {
        using var asked = await api.PostAsJsonAsync("/v1/lumen/questions", new { text, part, conversationId = id }, Ct);
        Assert.True(asked.IsSuccessStatusCode, await asked.Content.ReadAsStringAsync(Ct));
        var talk = (await asked.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("conversationId").GetString();
        for (var i = 0; ; i++)
        {
            var now = await api.GetFromJsonAsync<JsonElement>("/v1/lumen/conversations/" + talk, Ct);
            if (now.GetProperty("state").GetString() != "LUMEN_STATE_ANSWERING" || i == 200) return now;
            await Task.Delay(50, Ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_parts_code_asks_from_wherever_it_runs(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        foyer.Gateway.Does = (_, _) => new("""{"best":"alpha-child-1's peas","count":1}""");
        Assert.Equal("\"Off, Off, Nobody Pty Ltd\"", JsonSerializer.Serialize(await parent.GetStringAsync("/alpha/v1/tidied", Ct)));
        Assert.Empty(foyer.Gateway.Asked);

        (await AgreeAsync(parent, "alpha", Near)).EnsureSuccessStatusCode();
        Assert.Equal($"ready, Robin's peas, {Near}", await parent.GetStringAsync("/alpha/v1/tidied", Ct));
        Assert.DoesNotContain("Robin", foyer.Gateway.AllAsked);
        Assert.Equal("mock", (string)foyer.Gateway.Asked.Single()["model"]!);

        // Another's model answers now, and nobody has agreed to them.
        (await ChooseAsync(parent, "alpha", "far")).EnsureSuccessStatusCode();
        Assert.Equal($"NotAgreed, NotAgreed, {Far}", await parent.GetStringAsync("/alpha/v1/tidied", Ct));
        Assert.Single(foyer.Gateway.Asked);
        using (var stale = await AgreeAsync(parent, "alpha", "Whoever it was before")) Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        (await AgreeAsync(parent, "alpha", Far)).EnsureSuccessStatusCode();
        Assert.StartsWith("ready, ", await parent.GetStringAsync("/alpha/v1/tidied", Ct));
        // Alpha may still send to the first: a yes holds until it's taken back.
        (await ChooseAsync(parent, "alpha", "")).EnsureSuccessStatusCode();
        Assert.Equal($"ready, Robin's peas, {Near}", await parent.GetStringAsync("/alpha/v1/tidied", Ct));

        // An assistant's own calls are refused by the part before this, and would be here.
        using var helper = await foyer.AssistantAsync("parent");
        Assert.NotEqual(HttpStatusCode.OK, (await helper.GetAsync("/alpha/v1/tidied", Ct)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_door_opens_to_no_one_without_a_containers_proof(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        (await AgreeAsync(parent, "alpha", Near)).EnsureSuccessStatusCode();
        using var alex = await foyer.SignInAsync("alex");
        using var nobody = foyer.NewBrowser();
        using var helper = await foyer.AssistantAsync("parent");
        var proofs = foyer.Of("alpha").Services.GetRequiredService<ModelProof>();
        using var home = foyer.InItsHome();
        var body = JsonSerializer.SerializeToUtf8Bytes(new Question("alpha.tidy", "Tidy", "This", "child", [], 100, null, false), JsonSerializerOptions.Web);
        var other = JsonSerializer.SerializeToUtf8Bytes(new Question("alpha.chat", "Tidy", "This", "child", [], 100, null, false), JsonSerializerOptions.Web);

        // Not there, or sent to sign in as from any address a stranger tries.
        bool Refused(HttpResponseMessage answer) => answer.StatusCode != HttpStatusCode.OK || At(answer) != foyer.Address.Authority;
        static string At(HttpResponseMessage answer) => answer.RequestMessage!.RequestUri!.Authority;

        async Task<HttpStatusCode> KnockAsync(HttpClient who, string path, string? proof, byte[]? with = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(with ?? body) { Headers = { ContentType = new("application/json") } } };
            if (proof is not null) request.Headers.TryAddWithoutValidation(ModelProof.Header, proof);
            // As if something in front had said so.
            foreach (var (name, value) in new[] { ("X-Forwarded-For", "127.0.0.1"), ("X-Forwarded-Host", "foyer:8080"), ("X-Original-URL", ModelsSetup.Ask), ("X-Forwarded-Prefix", "/_models") }) request.Headers.TryAddWithoutValidation(name, value);
            using var answer = await who.SendAsync(request, Ct);
            Assert.DoesNotContain("Hello.", await answer.Content.ReadAsStringAsync(Ct));
            return Refused(answer) && answer.IsSuccessStatusCode ? HttpStatusCode.Unauthorized : answer.StatusCode;
        }

        foreach (var who in new[] { nobody, alex, parent, helper })
        {
            foreach (var path in new[] { ModelsSetup.Ask, ModelsSetup.State, ModelsSetup.Show })
            {
                foreach (var forged in new[] { null, "", "true", new string('A', 400) }) Assert.Equal(HttpStatusCode.NotFound, await KnockAsync(who, path, forged));
                using var looked = await who.GetAsync(path, Ct);
                Assert.True(Refused(looked), path);
            }

            // As a part's page, and so through the front to a part's own container.
            foreach (var path in new[] { "/alpha/_models/ask", "/alpha/../_models/ask", "/alpha/_parts/_models/ask", "/_parts/_models/ask" }) Assert.NotEqual(HttpStatusCode.OK, await KnockAsync(who, path, null));
            Assert.NotEqual(HttpStatusCode.OK, await KnockAsync(who, "/alpha/_models/ask", proofs.Make(ModelsSetup.Ask, body)));
            // One that's for something else.
            Assert.Equal(HttpStatusCode.NotFound, await KnockAsync(who, ModelsSetup.Ask, proofs.Make(ModelsSetup.Ask, body), other));
            Assert.Equal(HttpStatusCode.NotFound, await KnockAsync(who, ModelsSetup.Ask, proofs.Make(ModelsSetup.State, body)));
            // Not Lumen's chat, whoever says so.
            Assert.Equal(HttpStatusCode.NotFound, await KnockAsync(who, ModelsSetup.Ask, proofs.Make(ModelsSetup.Ask, other), other));
        }

        Assert.Empty(foyer.Gateway.Asked);
        // A real one works, once, for a part in another container. One that's here asks here, so nobody has any business at the door for it.
        using var real = new HttpRequestMessage(HttpMethod.Post, ModelsSetup.Ask) { Content = new ByteArrayContent(body) };
        var proof = proofs.Make(ModelsSetup.Ask, body);
        real.Headers.Add(ModelProof.Header, proof);
        using (var opened = await nobody.SendAsync(real, Ct))
        {
            if (split) Assert.Contains("Hello.", await opened.Content.ReadAsStringAsync(Ct));
            else Assert.Equal(HttpStatusCode.NotFound, opened.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, await KnockAsync(nobody, ModelsSetup.Ask, proof));
        Assert.Equal(split ? 1 : 0, foyer.Gateway.Asked.Count);
    }

    private static async Task<string> PostAsync(HttpClient who, string page, string to, params (string, string)[] with)
    {
        var token = System.Text.RegularExpressions.Regex.Match(await who.GetStringAsync(page, Ct), "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value;
        using var answer = await who.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. with.Select(w => KeyValuePair.Create(w.Item1, w.Item2))]), Ct);
        return answer.Headers.Location!.OriginalString;
    }

    /// <summary>A part that opens only to those let in: whoever isn't neither sees nor changes who receives its records, though anyone may stop them.</summary>
    [Fact]
    public async Task Only_an_adult_whos_in_a_closed_part_chooses_and_agrees_for_it()
    {
        var closed = new Gamma().Info with { StartsClosed = true, Settings = [Setting.Flag("gamma.loud", "Gamma:Own:Loud", "Loud", "Its own.", on: false)], Models = [new("gamma.sort", "Sorting lessons", "Sends the lessons.")] };
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "gamma"], () => [new Alpha(), new Gamma { Info = closed }], null, [.. Two, "--Home:FirstIn=alex"]);
        foyer.Gateway.Aliases = ["mock", "far"];
        using var outside = await foyer.ApiAsync("parent");
        using var gran = await foyer.SignInAsync("gran");
        using var alex = await foyer.SignInAsync("alex");
        var me = (await outside.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().First(p => p.GetProperty("name").GetString() == "alex").GetProperty("id").GetString()!;
        Assert.Contains("saved=1", await PostAsync(alex, "/people/" + me, "/people/access", ("id", me), ("shown", "gamma"), ("on", "gamma")));
        await Arrangement.SettleAsync();

        Assert.EndsWith("#models", await PostAsync(alex, "/settings/shared", "/settings/model", ("of", "gamma.chat"), ("model", "far")));
        foreach (var to in new[] { Far, Near }) Assert.EndsWith("#models", await PostAsync(alex, "/settings/shared", "/settings/agree", ("part", "gamma"), ("to", to), ("agreed", "true")));

        async Task SeesNothingAsync(string home)
        {
            var listed = (await outside.GetFromJsonAsync<JsonElement>("/v1/models", Ct)).GetRawText();
            Assert.Contains("alpha.chat", listed);
            Assert.DoesNotContain("gamma", listed, StringComparison.OrdinalIgnoreCase);
            // Nor who receives it, by way of what Alpha could be looked in from there for.
            var alpha = JsonDocument.Parse(listed).RootElement.GetProperty("parts")[0];
            Assert.Equal(home, alpha.GetProperty("recipients").EnumerateArray().Single().GetProperty("sentTo").GetString());
            var page = await gran.GetStringAsync("/settings/shared", Ct);
            foreach (var hint in new[] { "model-gamma", "Sorting lessons", "look in Gamma", "Lumen in Gamma", "looks things up in Gamma" }) Assert.DoesNotContain(hint, page);
            Assert.DoesNotContain("gamma.sort", (await outside.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetRawText());
        }

        await SeesNothingAsync(Near);
        foreach (var of in new[] { "gamma", "gamma.chat", "gamma.sort" }) Assert.Equal(HttpStatusCode.NotFound, (await ChooseAsync(outside, of, "mock")).StatusCode);
        foreach (var to in new[] { Near, Far }) Assert.Equal(HttpStatusCode.NotFound, (await AgreeAsync(outside, "gamma", to)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outside.PutAsJsonAsync("/v1/settings/gamma.sort_daily", new { value = "500" }, Ct)).StatusCode);

        var inside = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct));
        Assert.Contains("Sorting lessons", inside);
        Assert.DoesNotContain("Stopped, until", inside);
        // The home's model is any adult's to change. What followed it there stops: it isn't sent to somebody the part may not send to.
        Assert.EndsWith("#models", await PostAsync(alex, "/settings/shared", "/settings/agree", ("part", "gamma"), ("to", Far), ("agreed", "false")));
        (await ChooseAsync(outside, "home", "far")).EnsureSuccessStatusCode();
        await SeesNothingAsync(Far);
        Assert.Contains($"<li>Sorting lessons in Gamma, now {Far}</li>", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct)));
        (await ChooseAsync(outside, "home", "")).EnsureSuccessStatusCode();
        Assert.EndsWith("#models", await PostAsync(alex, "/settings/shared", "/settings/agree", ("part", "gamma"), ("to", Far), ("agreed", "true")));
        // What this adult can't see goes on being so: nothing says that nothing goes to them, nor from where it does.
        (await AgreeAsync(outside, "alpha", Near)).EnsureSuccessStatusCode();
        Assert.EndsWith("#models", await PostAsync(alex, "/settings/shared", "/settings/agree", ("part", "alpha"), ("to", Far), ("agreed", "true")));
        Assert.Contains("Alpha, asked from Gamma", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct)));
        var hers = WebUtility.HtmlDecode(await gran.GetStringAsync("/settings/shared", Ct));
        Assert.Contains("Nothing you can see here goes there now.", hers);
        (await AgreeAsync(outside, "alpha", Far, false)).EnsureSuccessStatusCode();

        // Each yes and no is in the history by who it was to, and what's Gamma's only for who's in it.
        var told = (await outside.GetFromJsonAsync<JsonElement>("/v1/setting-changes", Ct)).GetRawText();
        Assert.Contains($"May send to {Far}", told);
        Assert.Contains("\"home.model:home\"", told);
        foreach (var hint in new[] { "agreed:gamma", "model:gamma", "Sorting lessons" }) Assert.DoesNotContain(hint, told);
        var whole = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/changes", Ct));
        Assert.Contains($"Gamma: May send to {Far}", whole);
        Assert.Contains("From yes to no, by alex", whole);
        // By the name the page has for it.
        Assert.DoesNotContain("to far, by", whole);

        // Its settings aren't there either, whatever they're called, to see or to set.
        Assert.DoesNotContain("gamma", (await outside.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetRawText(), StringComparison.OrdinalIgnoreCase);
        async Task<(HttpStatusCode, string)> SetAsync(string id)
        {
            using var answer = await outside.PutAsJsonAsync("/v1/settings/" + id, new { value = "true" }, Ct);
            return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(await SetAsync("gamma.nothing"), await SetAsync("gamma.loud"));
        Assert.Equal(HttpStatusCode.NotFound, (await SetAsync("gamma.loud")).Item1);

        // And stopping it is anyone's. It's answered as one there isn't would be, so it tells nobody what there is.
        async Task<(HttpStatusCode, string)> StopAsync(string part)
        {
            using var answer = await AgreeAsync(outside, part, Near, false);
            return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(HttpStatusCode.OK, (await StopAsync("nothing")).Item1);
        Assert.Equal(await StopAsync("nothing"), await StopAsync("gamma"));
        Assert.Equal([Far], foyer.Front.Services.GetRequiredService<ModelChoices>().AgreedFor("gamma"));
    }

    [ModelContextProtocol.Server.McpServerToolType]
    public sealed class NosyTools
    {
        [Rpc("ListNothing")]
        [ModelContextProtocol.Server.McpServerTool(Name = "read_nothing", Title = "Read nothing", ReadOnly = true, OpenWorld = false), System.ComponentModel.Description("Reads nothing.")]
        public string Read() => "";
    }

    /// <summary>A part whose search asks a model.</summary>
    private sealed class Nosy : IModule, ILumen
    {
        public int Looked;
        public ModuleInfo Info { get; } = new("nosy", "Nosy", "Asks", "mise", "#cbb7f5", [new("/nosy/week", "Week", "week")], [], Models: [new("nosy.find", "Finding", "Sends the words.")]);
        public IReadOnlyList<Type> Tools => [typeof(NosyTools)];
        public void AddServices(IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration) => services.AddSingleton(this).AddScoped<ISearch, Finds>().AddScoped<IAttention, Finds>();
        public void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routes) { }

        private sealed class Finds(IModels models, Nosy nosy) : ISearch, IAttention
        {
            public string Module => "nosy";
            private async Task<string> SaidAsync(CancellationToken ct)
            {
                Interlocked.Increment(ref nosy.Looked);
                return await models.AskAsync("nosy.find", new("Find it.", "words", new("child", [])), ct) is var a ? a.Value ?? a.Why.ToString()! : "";
            }


            public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) => [new(await SaidAsync(ct), "Found", "/nosy/week")];
            public async Task<IReadOnlyList<AttentionItem>> GetAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) => [new(await SaidAsync(ct), "Waiting", "/nosy/week")];
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_model_looking_things_up_never_leads_to_another_being_asked(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "nosy"], () => [new Alpha(), new Nosy()], null, Arrangement.WithLumen);
        using var parent = await foyer.ApiAsync("parent");
        foreach (var part in new[] { "alpha", "nosy" }) (await AgreeAsync(parent, part, Near)).EnsureSuccessStatusCode();
        // A person's own search may.
        using (var found = await parent.PostAsJsonAsync("/v1/search", new { q = "peas" }, Ct)) Assert.Contains("Hello.", await found.Content.ReadAsStringAsync(Ct));
        Assert.Single(foyer.Gateway.Asked);

        foyer.Gateway.Does = (asked, found) => asked["tools"] is null ? new("Hello.") : found == 0 ? new(Asks: [("search_foyer", new { words = "peas" }), ("needs_a_look", new { })]) : new("Done.");
        Assert.Equal("LUMEN_STATE_ANSWERED", (await TalkAsync(parent, "Any peas?")).GetProperty("state").GetString());
        Assert.Single(foyer.Gateway.Asked, a => a["tools"] is null);
        var said = foyer.Gateway.Asked.Last()["messages"]!.AsArray().Where(m => (string)m!["role"]! == "tool").Select(m => (string)m!["content"]!).ToList();
        Assert.Equal(2, said.Count);
        Assert.All(said, t => Assert.Contains("NotForAssistants", t));
    }

    /// <summary>It isn't only left out of the answer: what's looked for goes to no part that isn't in the conversation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_the_parts_in_a_conversation_are_asked_when_it_looks_everywhere(bool split)
    {
        var nosy = new Nosy();
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "nosy"], () => [new Alpha(), nosy], null, Arrangement.WithLumen);
        using var parent = await foyer.ApiAsync("parent");
        (await AgreeAsync(parent, "alpha", Near)).EnsureSuccessStatusCode();
        foyer.Gateway.Does = (_, found) => found == 0 ? new(Asks: [("search_foyer", new { words = "peas" }), ("needs_a_look", new { })]) : new("Done.");
        Assert.Equal("LUMEN_STATE_ANSWERED", (await TalkAsync(parent, "Any peas?")).GetProperty("state").GetString());
        Assert.Equal(0, nosy.Looked);
        (await AgreeAsync(parent, "nosy", Near)).EnsureSuccessStatusCode();
        Assert.Equal("LUMEN_STATE_ANSWERED", (await TalkAsync(parent, "Any peas?")).GetProperty("state").GetString());
        Assert.Equal(2, nosy.Looked);
        // A person's own search is of everything.
        (await parent.PostAsJsonAsync("/v1/search", new { q = "peas" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(3, nosy.Looked);
    }

    /// <summary>What was read in the first round would go again with the second.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_agreement_taken_back_between_two_rounds_ends_the_answer(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        (await AgreeAsync(parent, "alpha", Near)).EnsureSuccessStatusCode();
        (await AgreeAsync(parent, "gamma", Near)).EnsureSuccessStatusCode();
        var go = new TaskCompletionSource();
        foyer.Gateway.Does = (_, found) => found == 0 ? new("Let me look.", Asks: [("search_foyer", new { words = "chicken" })], Until: go.Task) : new("Done.");
        var talk = TalkAsync(parent, "What's on?");
        while (foyer.Gateway.Asked.IsEmpty) await Task.Delay(20, Ct);
        (await AgreeAsync(parent, "gamma", Near, false)).EnsureSuccessStatusCode();
        go.SetResult();
        var ended = await talk;
        Assert.Equal("LUMEN_STATE_UNFINISHED", ended.GetProperty("state").GetString());
        Assert.Equal("A part Lumen was looking in has been turned off or closed. Ask again.", ended.GetProperty("problem").GetString());
        Assert.Single(foyer.Gateway.Asked);
    }

    [Fact]
    public async Task A_days_count_holds_through_a_restart_and_several_at_once()
    {
        await using var foyer = await StartAsync();
        using var parent = await foyer.ApiAsync("parent");
        foyer.Gateway.Does = (_, _) => new("""{"best":"peas","count":1}""");
        (await AgreeAsync(parent, "alpha", Near)).EnsureSuccessStatusCode();
        (await parent.PutAsJsonAsync("/v1/settings/alpha.tidy_daily", new { value = "1" }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.StartsWith("ready, ", await parent.GetStringAsync("/alpha/v1/tidied", Ct));
        Assert.StartsWith("EnoughToday, EnoughToday, ", await parent.GetStringAsync("/alpha/v1/tidied", Ct));
        await foyer.StopOneAsync("foyer");
        await foyer.StartOneAsync("foyer");
        using var again = await foyer.ApiAsync("parent");
        Assert.StartsWith("EnoughToday, EnoughToday, ", await again.GetStringAsync("/alpha/v1/tidied", Ct));
        Assert.Single(foyer.Gateway.Asked);

        var count = foyer.Front.Services.GetRequiredService<IModelCount>();
        var day = new DateOnly(2026, 12, 28);
        Assert.False(await count.TakeAsync("alpha.other", day, 0, Ct));
        var taken = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => count.TakeAsync("alpha.other", day, 5, Ct)));
        Assert.Equal((5, 5), (taken.Count(t => t), await count.UsedAsync("alpha.other", day, Ct)));
        await count.GiveBackAsync("alpha.other", day);
        Assert.True(await count.TakeAsync("alpha.other", day, 5, Ct));
        Assert.False(await count.TakeAsync("alpha.other", day, 5, Ct));
        // Nothing to give back is nothing, and each day and use has its own.
        await count.GiveBackAsync("alpha.other", day.AddDays(1));
        Assert.Equal((0, 0), (await count.UsedAsync("alpha.other", day.AddDays(1), Ct), await count.UsedAsync("alpha.third", day, Ct)));
    }

    [Fact]
    public async Task Settings_dont_wait_for_a_gateway_thats_down()
    {
        await using var foyer = await StartAsync();
        using var alex = await foyer.SignInAsync("alex");
        foyer.Gateway.Listing = ct => Task.Delay(Timeout.Infinite, ct);
        var began = System.Diagnostics.Stopwatch.StartNew();
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct));
        Assert.InRange(began.Elapsed.TotalSeconds, 0, 4);
        Assert.Contains("The AI service isn't answering just now", page);
        Assert.Contains("Far away", page);
    }

    [Fact]
    public async Task A_conversation_goes_to_one_recipient_and_only_what_was_agreed_for_them_is_in_it()
    {
        await using var foyer = await StartAsync();
        using var parent = await foyer.ApiAsync("parent");
        (await ChooseAsync(parent, "gamma.chat", "far")).EnsureSuccessStatusCode();
        (await AgreeAsync(parent, "alpha", Near)).EnsureSuccessStatusCode();
        (await AgreeAsync(parent, "gamma", Far)).EnsureSuccessStatusCode();
        foyer.Gateway.Does = (_, found) => found switch { 0 => new(Asks: [("search_foyer", new { words = "chicken" }), ("find_tools", new { words = "lessons" }), ("read_lessons", new { })]), _ => new("Done.") };

        // Settings says so before anybody meets it.
        var models = await parent.GetFromJsonAsync<JsonElement>("/v1/models", Ct);
        var alpha = models.GetProperty("parts").EnumerateArray().First(p => p.GetProperty("id").GetString() == "alpha");
        Assert.Equal(("gamma", Far), (alpha.GetProperty("leftOut")[0].GetProperty("part").GetString(), alpha.GetProperty("leftOut")[0].GetProperty("sentTo")[0].GetString()));
        using var alex = await foyer.SignInAsync("alex");
        var settings = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct));
        Assert.Contains($"Asked from Alpha, Lumen can't look in Gamma, whose records may only go to {Far}.", settings);
        Assert.Contains($"Asked from Gamma, Lumen can't look in Alpha, whose records may only go to {Near}.", settings);

        var talk = await TalkAsync(parent, "What's on?", "alpha");
        Assert.Equal("LUMEN_STATE_ANSWERED", talk.GetProperty("state").GetString());
        Assert.All(foyer.Gateway.Asked, a => Assert.Equal("mock", (string)a["model"]!));
        Assert.All(foyer.Gateway.Asked, a => Assert.DoesNotContain("read_lessons", MockGateway.Offered(a)));
        Assert.Contains("You can't look in Gamma here", (string)foyer.Gateway.Asked.First()["messages"]![0]!["content"]!);
        Assert.Contains("From here Lumen can't look in Gamma", WebUtility.HtmlDecode(await alex.GetStringAsync("/lumen?from=alpha", Ct)));
        // From the other, the other way about.
        await TalkAsync(parent, "What's on there?", "gamma");
        Assert.Equal("far", (string)foyer.Gateway.Asked.Last()["model"]!);
        Assert.DoesNotContain("read_notes", MockGateway.Offered(foyer.Gateway.Asked.Last()));

        // Its model changes hands, and it begins again knowing nothing of before.
        var id = talk.GetProperty("id").GetString()!;
        (await ChooseAsync(parent, "alpha.chat", "far")).EnsureSuccessStatusCode();
        await TalkAsync(parent, "And now?", id: id);
        // Alpha isn't agreed for them, so it isn't in it, and nor is anything said to the other.
        Assert.Equal("far", (string)foyer.Gateway.Asked.Last()["model"]!);
        Assert.DoesNotContain("read_notes", MockGateway.Offered(foyer.Gateway.Asked.Last()));
        Assert.DoesNotContain("What's on?", foyer.Gateway.Asked.Last()["messages"]!.ToJsonString().Replace("\\u0027", "'"));
        (await AgreeAsync(parent, "alpha", Far)).EnsureSuccessStatusCode();
        foyer.Gateway.Does = (_, _) => new("Fresh.");
        var after = await TalkAsync(parent, "And after that?", id: id);
        Assert.True(after.GetProperty("leftBehind").GetBoolean());
        Assert.DoesNotContain("What's on?", foyer.Gateway.Asked.Last()["messages"]!.ToJsonString().Replace("\\u0027", "'"));
    }

    /// <summary>As after an update: the yes was to less than there is now.</summary>
    [Fact]
    public async Task Something_new_is_said_and_waits_if_it_runs_by_itself()
    {
        var more = new Gamma().Info with { Models = [new("gamma.sort", "Sorting lessons", "Sends the lessons."), new("gamma.nightly", "Nightly look", "Sends the day.", Background: true)] };
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "gamma"], () => [new Alpha(), new Gamma { Info = more }], null, Two);
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        (await AgreeAsync(parent, "gamma", Near, named: ["gamma.chat"])).EnsureSuccessStatusCode();
        var choices = foyer.Front.Services.GetRequiredService<ModelChoices>();
        bool May(string use) => choices.Agreed(foyer.Front.Services.GetRequiredService<Foyer.Host.Parts.ModuleSet>().ModelUses.First(u => u.Id == use), Near);
        Assert.Equal((true, true, false), (May("gamma.chat"), May("gamma.sort"), May("gamma.nightly")));

        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct));
        Assert.Contains("Lumen, and sorting lessons and nightly look (by itself, with nobody asking)", page);
        Assert.Contains("Added since this was agreed: Sorting lessons, which it covers, and Nightly look, which runs by itself and waits until you agree again.", page);
        // The page names all of it, and pressing its button is a yes to that.
        var again = System.Text.RegularExpressions.Regex.Match(page, "<form[^>]*id=\"again-gamma-0\".*?</form>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        var said = System.Text.RegularExpressions.Regex.Matches(again, "name=\"(part|to|uses|agreed)\" value=\"([^\"]*)\"").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToArray();
        Assert.EndsWith("#models", await PostAsync(alex, "/settings/shared", "/settings/agree", said));
        Assert.True(May("gamma.nightly"));
        Assert.DoesNotContain("Added since", await alex.GetStringAsync("/settings/shared", Ct));
    }

    /// <summary>What an app's row picks is for all of it, and Home's is for Home. Neither starts sending to anybody who wasn't allowed.</summary>
    [Fact]
    public async Task Picking_in_settings_moves_that_row_and_no_other()
    {
        await using var foyer = await StartAsync();
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        foreach (var part in new[] { "alpha", "gamma" }) (await AgreeAsync(parent, part, Near)).EnsureSuccessStatusCode();
        (await ChooseAsync(parent, "alpha.tidy", "far")).EnsureSuccessStatusCode();
        async Task<Dictionary<string, string>> UsesAsync() => (await parent.GetFromJsonAsync<JsonElement>("/v1/models", Ct)).GetProperty("parts").EnumerateArray().SelectMany(p => p.GetProperty("uses").EnumerateArray()).ToDictionary(u => u.GetProperty("id").GetString()!, u => u.GetProperty("model").GetString()!);
        Assert.Contains("Tidying notes uses Far away.", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct)));

        // From the app's own page, and back to it.
        var back = await PostAsync(alex, "/settings/apps/alpha", "/settings/model", ("app", "alpha"), ("of", "alpha"), ("model", "far"), ("uses", "alpha.tidy"));
        Assert.StartsWith("/settings/apps/alpha", back);
        Assert.All((await UsesAsync()).Where(u => u.Key.StartsWith("alpha.", StringComparison.Ordinal)), u => Assert.Equal("far", u.Value));
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/apps/alpha", Ct));
        Assert.Contains($"Nothing goes to {Far} until you allow it: turn it on to use Far away in Alpha.", page);
        await TalkAsync(parent, "What's on?", "gamma");
        Assert.All(foyer.Gateway.Asked, a => Assert.Equal("mock", (string)a["model"]!));

        Assert.EndsWith("#models", await PostAsync(alex, "/settings/shared", "/settings/model", ("of", "home"), ("model", "far"), ("was", "mock"), ("keep", "gamma")));
        Assert.All((await UsesAsync()).Where(u => u.Key.StartsWith("gamma.", StringComparison.Ordinal)), u => Assert.Equal("mock", u.Value));
        Assert.Equal("far", (await parent.GetFromJsonAsync<JsonElement>("/v1/models", Ct)).GetProperty("model").GetString());
        // An app Lumen can't look in says so where somebody looks for the switch.
        Assert.Contains("Lumen in Alpha", await alex.GetStringAsync("/settings?q=lumen", Ct));
        Assert.Contains("Lumen in Alpha", await alex.GetStringAsync("/settings?q=assistant", Ct));
    }

    [Fact]
    public async Task Moving_the_home_to_another_company_stops_what_followed_it_until_each_part_may_send_there()
    {
        await using var foyer = await StartAsync();
        using var parent = await foyer.ApiAsync("parent");
        foreach (var part in new[] { "alpha", "gamma" }) (await AgreeAsync(parent, part, Near)).EnsureSuccessStatusCode();
        using var alex = await foyer.SignInAsync("alex");
        Assert.DoesNotContain("Stopped, until", await alex.GetStringAsync("/settings/shared", Ct));
        (await ChooseAsync(parent, "home", "far")).EnsureSuccessStatusCode();
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/shared", Ct));
        foreach (var said in new[] { "Lumen in Alpha", "Tidying notes in Alpha", "Lumen in Gamma" }) Assert.Contains($"<li>{said}, now {Far}</li>", page);
        Assert.Empty((await parent.GetFromJsonAsync<JsonElement>("/v1/lumen", Ct)).GetProperty("parts").EnumerateArray());
        (await AgreeAsync(parent, "gamma", Far)).EnsureSuccessStatusCode();
        Assert.Equal("gamma", (await parent.GetFromJsonAsync<JsonElement>("/v1/lumen", Ct)).GetProperty("parts").EnumerateArray().Single().GetProperty("id").GetString());

        // One that's gone answers nothing, and can't be chosen.
        foyer.Gateway.Aliases = ["mock"];
        Assert.Equal(HttpStatusCode.NotFound, (await ChooseAsync(parent, "nothing", "mock")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChooseAsync(parent, "home", "never-was")).StatusCode);
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync("/v1/models", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChooseAsync(child, "home", "mock")).StatusCode);
    }
}
