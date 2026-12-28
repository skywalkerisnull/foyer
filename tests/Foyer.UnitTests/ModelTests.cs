using System.ComponentModel;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Foyer.Host.Home;
using Foyer.Host.Lumen;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Foyer.UnitTests;

/// <summary>Which model answers for a part's use, who may receive it, and what's never sent (ADR-0013).</summary>
public class ModelTests
{
    private const string Ours = "This house", Theirs = "Elsewhere Inc, abroad";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Heard : ILogger<ModelDesk>
    {
        public StringBuilder All { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.AppendLine(formatter(state, exception) + exception);
    }

    private sealed class Zone : IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.Utc;
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    private sealed class Parts : IParts
    {
        public bool On { get; set; } = true;
        public Task<PartState> StateAsync(string id, ClaimsPrincipal user, string? feature = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> IsOnAsync(string id, CancellationToken ct = default) => Task.FromResult(On);
    }

    private sealed class Clients(HttpMessageHandler to) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(to, false);
    }

    /// <summary>Alpha, with things to ask a model.</summary>
    private sealed class House
    {
        public Dictionary<string, string?> Said { get; } = new()
        {
            ["Lumen:On"] = "true", ["Lumen:LiteLlm:BaseUrl"] = "http://gateway.example:4000", ["Lumen:LiteLlm:ApiKey"] = MockGateway.Key, ["Lumen:LiteLlm:DefaultModel"] = "mock", ["Lumen:SentTo"] = Ours,
            ["Lumen:Models:0:Alias"] = "far", ["Lumen:Models:0:Title"] = "Far away", ["Lumen:Models:0:SentTo"] = Theirs,
        };

        public Dictionary<string, string> Rows { get; } = [];
        public MockGateway Gateway { get; } = new() { Aliases = ["mock", "far"] };
        public Heard Log { get; } = new();
        public Parts Parts { get; } = new();
        public HttpContextAccessor Accessor { get; } = new() { HttpContext = Someone(Roles.Child) };
        private readonly CountInMemory count = new();

        public ModuleSet Modules { get; } = new([new Beta { Info = new Beta().Info with { Models = [new("beta.tidy", "Tidying", "Tidies."), new("beta.nightly", "Nightly", "By itself.", Background: true, ADay: 2)] } }], new ConfigurationBuilder().Build());

        public static DefaultHttpContext Someone(params string[] roles) => new() { User = new(new ClaimsIdentity(roles.Select(r => new Claim(Roles.ClaimType, r)), "test")) };

        public void Agree(string use, string to) => Rows[ModelChoices.RowOf(use, to)] = to;
        public void Choose(string of, string alias) => Rows[ModelChoices.RowOf(of)] = alias;

        public (ModelChoices Choices, ModelDesk Desk, IModels Models) Open()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(Said).Build();
            var choices = new ModelChoices(Modules, configuration);
            choices.TakeUp(new Dictionary<string, string>(Rows));
            var desk = new ModelDesk(new Gateway(new Clients(Gateway), configuration, TimeProvider.System), choices, Modules, Parts, count, new Zone(), TimeProvider.System, configuration, Log);
            return (choices, desk, new ModelsHere(desk, Modules, Accessor));
        }
    }

    private static ModelQuestion Ask(string text = "Robin ate", string instructions = "Tidy this.", params string[] hide) => new(instructions, text, new("child", hide.Length > 0 ? hide : ["Robin"]));

    [Fact]
    public void The_nearest_choice_answers_and_no_other_is_tried()
    {
        var house = new House();
        var use = house.Modules.ModelUses.First(u => u.Id == "beta.tidy");
        Assert.Equal("mock", house.Open().Choices.For(use).Model?.Alias);
        house.Choose("home", "far");
        Assert.Equal(new Model("far", "Far away", Theirs), house.Open().Choices.For(use).Model);
        house.Choose("beta", "mock");
        Assert.Equal(Ours, house.Open().Choices.For(use).Model?.SentTo);
        house.Choose("beta.tidy", "was-here");
        Assert.Equal(new Answerer("was-here", null), house.Open().Choices.For(use));
    }

    [Fact]
    public void Only_models_that_say_who_receives_things_are_offered()
    {
        var house = new House();
        house.Said["Lumen:Models:1:Alias"] = "quiet";
        house.Said["Lumen:Models:2:Alias"] = "far";
        house.Said["Lumen:Models:2:SentTo"] = "Someone else";
        Assert.Equal(["mock"], house.Open().Choices.Offered.Select(m => m.Alias));
        house.Said["Lumen:SentTo"] = " ";
        Assert.Empty(house.Open().Choices.Offered);
        Assert.False(LumenOptions.IsSet(new ConfigurationBuilder().AddInMemoryCollection(house.Said).Build()));
    }

    [Fact]
    public async Task Nothing_is_sent_until_its_recipient_is_agreed_to_and_not_once_that_changes()
    {
        var house = new House();
        Assert.Equal((null, NoAnswer.Off), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Agree("beta.nightly", Ours);
        Assert.Equal((null, NoAnswer.Off), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Agree("beta.tidy", Ours);
        Assert.True((await house.Open().Models.StateAsync("beta.tidy", Ct)).Ready);
        Assert.Equal(("Hello.", null), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.Single(house.Gateway.Asked);

        // By the home's choice, and by whoever runs it saying otherwise of the same model.
        house.Choose("home", "far");
        Assert.Equal(new ModelState(Theirs, NoAnswer.NotAgreed), await house.Open().Models.StateAsync("beta.tidy", Ct));
        Assert.Equal((null, NoAnswer.NotAgreed), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Rows.Remove(ModelChoices.RowOf("home"));
        house.Said["Lumen:SentTo"] = Ours + ", now sold";
        Assert.Equal((null, NoAnswer.NotAgreed), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.Single(house.Gateway.Asked);
    }

    [Fact]
    public async Task Off_for_its_part_or_everywhere_is_off()
    {
        var house = new House();
        house.Agree("beta.tidy", Ours);
        house.Said["Lumen:On"] = "false";
        Assert.Equal((null, NoAnswer.Off), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Said["Lumen:On"] = "true";
        house.Parts.On = false;
        Assert.Equal((null, NoAnswer.Off), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.Empty(house.Gateway.Asked);
    }

    [Fact]
    public async Task One_the_gateway_no_longer_has_answers_nothing()
    {
        var house = new House();
        house.Agree("beta.tidy", Ours);
        house.Gateway.Aliases = ["far"];
        Assert.Equal((null, NoAnswer.NoModel), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.Empty(house.Gateway.Asked);
        // It may only not be saying.
        house.Gateway.Aliases = null;
        Assert.Equal(("Hello.", null), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
    }

    [Fact]
    public async Task Names_go_out_as_something_else_and_none_go_without_them()
    {
        var house = new House { Gateway = { Does = (_, _) => new("beta-child-1 ate well.") } };
        house.Agree("beta.tidy", Ours);
        Assert.Equal((null, NoAnswer.NothingHidden), Of(await house.Open().Models.AskAsync("beta.tidy", new("Tidy", "Robin ate", null), Ct)));
        Assert.Empty(house.Gateway.Asked);
        Assert.Equal(("Robin ate well.", null), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.DoesNotContain("Robin", house.Gateway.AllAsked, StringComparison.OrdinalIgnoreCase);
        var asked = house.Gateway.Asked.Single();
        Assert.Equal(("mock", true), ((string)asked["model"]!, (bool)asked["disable_fallbacks"]!));
        Assert.Null(asked["tools"]);
        Assert.DoesNotContain("ate", house.Log.All.ToString());
        Assert.Contains("beta.tidy", house.Log.All.ToString());
    }

    [Fact]
    public async Task With_nobody_there_only_a_use_that_says_so_is_answered()
    {
        var house = new House();
        house.Agree("beta.tidy", Ours);
        house.Agree("beta.nightly", Ours);
        house.Accessor.HttpContext = null;
        Assert.Equal((null, NoAnswer.NobodyAsking), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.Equal(("Hello.", null), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        // Someone who hasn't signed in isn't nobody.
        house.Accessor.HttpContext = new DefaultHttpContext();
        Assert.Equal((null, NoAnswer.NobodyAsking), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
    }

    [Fact]
    public async Task No_assistant_is_given_another_to_ask()
    {
        var house = new House();
        house.Agree("beta.tidy", Ours);
        house.Accessor.HttpContext!.User.AddIdentity(new([new(Roles.AssistantClaim, "helper")]));
        Assert.Equal((null, NoAnswer.NotForAssistants), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        // One of Lumen's own tools, here and in a part's container.
        house.Accessor.HttpContext = House.Someone(Roles.Adult);
        house.Accessor.HttpContext.Items[AssistantCall.Item] = "proof";
        Assert.Equal((null, NoAnswer.NotForAssistants), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Accessor.HttpContext = House.Someone(Roles.Adult);
        house.Accessor.HttpContext.Request.Headers[AssistantCall.Header] = "proof";
        Assert.Equal(NoAnswer.NotForAssistants, (await house.Open().Models.StateAsync("beta.tidy", Ct)).Why);
        Assert.Empty(house.Gateway.Asked);
    }

    [Fact]
    public async Task There_are_only_so_many_a_day_and_one_that_never_began_is_none()
    {
        var house = new House();
        house.Agree("beta.nightly", Ours);
        house.Gateway.Does = (_, _) => new(Down: true);
        Assert.Equal((null, NoAnswer.NotAnswering), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        house.Gateway.Does = (_, _) => new("Fine.");
        for (var i = 0; i < 2; i++) Assert.Equal(("Fine.", null), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        Assert.Equal((null, NoAnswer.EnoughToday), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        Assert.Equal(NoAnswer.EnoughToday, (await house.Open().Models.StateAsync("beta.nightly", Ct)).Why);
        house.Said["Lumen:UsesADay:beta.nightly"] = "3";
        Assert.Equal(("Fine.", null), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
    }

    [Fact]
    public async Task An_answer_cut_short_is_none()
    {
        var house = new House { Gateway = { Does = (_, _) => new("Half of", Ends: "length") } };
        house.Agree("beta.tidy", Ours);
        Assert.Equal((null, NoAnswer.TooLong), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.Equal((null, NoAnswer.TooLong), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(new string('a', 200_000)), Ct)));
        Assert.Single(house.Gateway.Asked);
    }

    [Fact]
    public async Task Lumens_chat_and_what_nobody_listed_cant_be_asked()
    {
        var models = new House().Open().Models;
        await Assert.ThrowsAsync<ArgumentException>(() => models.AskAsync("beta.other", Ask(), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => models.StateAsync("beta.chat", Ct));
    }

    public enum Course { Main, SideDish }
    public sealed record Dish(string Name, Course Course, int Minutes, string? Note = null, Course? Again = null, IReadOnlyList<Dish>? With = null);

    [Fact]
    public async Task Json_is_asked_for_by_its_schema_and_read_as_it()
    {
        var house = new House { Gateway = { Does = (_, _) => new("""{"name":"beta-child-1's roast","course":"SideDish","minutes":20,"with":[{"name":"Peas","course":"Main","minutes":3}]}""") } };
        house.Agree("beta.tidy", Ours);
        var got = await house.Open().Models.AskAsync<Dish>("beta.tidy", Ask(), Ct);
        Assert.Equal(("Robin's roast", Course.SideDish, "Peas"), (got.Value!.Name, got.Value.Course, got.Value.With![0].Name));
        var asked = house.Gateway.Asked.Single();
        var schema = asked["response_format"]!["json_schema"]!["schema"]!;
        Assert.Equal("""["Main","SideDish"]""", schema["properties"]!["course"]!["enum"]!.ToJsonString());
        Assert.False((bool)schema["additionalProperties"]!);
        // For a model that can't be held to one.
        Assert.Contains("SideDish", (string)asked["messages"]![0]!["content"]!);
    }

    [Theory]
    [InlineData("""{"name":"Peas","course":"Pudding","minutes":3}""")]
    [InlineData("""{"name":"Peas","course":"main","minutes":3}""")]
    [InlineData("""{"name":"Peas","course":"Main, SideDish","minutes":3}""")]
    [InlineData("""{"name":"Peas","course":0,"minutes":3}""")]
    [InlineData("""{"name":"Peas","course":"Main","minutes":"3"}""")]
    [InlineData("""{"name":"Peas","course":"Main","minutes":3.5}""")]
    [InlineData("""{"name":null,"course":"Main","minutes":3}""")]
    [InlineData("""{"name":"Peas","course":"Main"}""")]
    [InlineData("""{"name":"Peas","course":"Main","minutes":3,"run":"rm"}""")]
    [InlineData("""{"Name":"Peas","course":"Main","minutes":3}""")]
    [InlineData("""{"name":"Peas","name":"Beans","course":"Main","minutes":3}""")]
    [InlineData("""{"name":"Peas","course":"Main","minutes":3,"with":[{"name":"x"}]}""")]
    [InlineData("""{"name":"Peas","course":"Main","minutes":3} and more""")]
    [InlineData("""{"name":"Peas","course":"Main","minutes":3,}""")]
    [InlineData("""{"name":"Peas","course":"Main","minutes":3,"again":"Pudding"}""")]
    [InlineData("""Here you are: {"name":"Peas","course":"Main","minutes":3}""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("Peas")]
    public async Task Json_that_isnt_what_was_asked_for_is_no_answer(string said)
    {
        var house = new House { Gateway = { Does = (_, _) => new(said) } };
        house.Agree("beta.tidy", Ours);
        var got = await house.Open().Models.AskAsync<Dish>("beta.tidy", Ask(), Ct);
        Assert.Equal((null, NoAnswer.Unreadable), (got.Value, got.Why));
    }

    [Fact]
    public async Task Json_between_fences_is_still_json()
    {
        var house = new House { Gateway = { Does = (_, _) => new("```json\n{\"name\":\"Peas\",\"course\":\"Main\",\"minutes\":3,\"again\":null}\n```") } };
        house.Agree("beta.tidy", Ours);
        Assert.Equal("Peas", (await house.Open().Models.AskAsync<Dish>("beta.tidy", Ask(), Ct)).Value?.Name);
    }

    [Fact]
    public void A_proof_is_for_one_question_once_and_not_for_long()
    {
        var (keys, clock) = (new EphemeralDataProtectionProvider(), new Clock());
        var (part, front) = (new ModelProof(keys, clock), new ModelProof(keys, clock));
        var (tidy, nightly) = (Encoding.UTF8.GetBytes("""{"use":"beta.tidy"}"""), Encoding.UTF8.GetBytes("""{"use":"beta.nightly"}"""));

        var proof = part.Make("/a", tidy);
        Assert.True(front.IsOne(proof));
        Assert.False(front.Take(proof, "/a", nightly));
        Assert.False(front.Take(proof, "/b", tidy));
        Assert.True(front.Take(proof, "/a", tidy));
        Assert.False(front.Take(proof, "/a", tidy));

        var late = part.Make("/a", tidy);
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.False(front.IsOne(late));
        Assert.False(front.Take(late, "/a", tidy));
        // Used once and forgotten isn't good again.
        Assert.False(front.Take(proof, "/a", tidy));

        foreach (var forged in new[] { null, "", "x", new ModelProof(new EphemeralDataProtectionProvider(), clock).Make("/a", tidy), keys.CreateProtector("foyer.assistant-call.v1").Protect(JsonSerializer.Serialize(new { Until = clock.Now.AddDays(1) })) })
        {
            Assert.False(front.IsOne(forged));
            Assert.False(front.Take(forged, "/a", tidy));
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task What_was_said_to_one_recipient_isnt_sent_to_another()
    {
        var gamma = new Gamma();
        Task<Outgoing> To(string who) => Outgoing.OpenAsync(new("any", "Any", who), [gamma.Info], _ => gamma, null!, Ct);
        var (ours, theirs) = (await To(Ours), await To(Theirs));
        Assert.True((await To(Ours)).Covers(ours.Kept, asking: false));
        Assert.False(theirs.Covers(ours.Kept, asking: false));
        Assert.True(Outgoing.WentElsewhere(ours.Kept, Theirs));
        // Being asked: told who would receive it, and it's them or nobody.
        Assert.True(ours.Covers([Outgoing.ToOf(Ours), "gamma"], asking: true));
        Assert.False(theirs.Covers([Outgoing.ToOf(Ours), "gamma"], asking: true));
        // From before anyone wrote down who received it.
        Assert.False(ours.Covers([.. ours.Kept.Skip(1)], asking: false));
    }

    [Theory]
    [InlineData("alpha.tidy")]
    [InlineData("beta.chat")]
    [InlineData("beta.Tidy")]
    [InlineData("beta.")]
    public void A_use_is_named_for_its_part(string id) => Assert.Throws<InvalidOperationException>(() => new ModuleSet([new Beta { Info = new Beta().Info with { Models = [new(id, "X", "X")] } }], new ConfigurationBuilder().Build()));

    private static (string?, NoAnswer?) Of(ModelAnswer<string> answer) => (answer.Value, answer.Why);
}
