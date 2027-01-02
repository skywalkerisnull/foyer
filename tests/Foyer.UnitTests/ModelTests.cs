using System.ComponentModel;
using System.Collections.Concurrent;
using System.Net;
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
using Npgsql;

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
        public IModelCount Count { get; set; } = new CountInMemory();
        public TimeProvider Clock { get; set; } = TimeProvider.System;
        /// <summary>As they were last opened, to change while something is asked.</summary>
        public ModelChoices Opened { get; private set; } = null!;

        public ModuleSet Modules { get; } = new([new Alpha(), new Beta { Info = new Beta().Info with { Models = [new("beta.tidy", "Tidying", "Tidies."), new("beta.nightly", "Nightly", "By itself.", Background: true, ADay: 2), new("beta.look", "Looking", "Looks at a photo.", Pictures: true)] } }], new ConfigurationBuilder().Build());

        public static DefaultHttpContext Someone(params string[] roles) => new() { User = new(new ClaimsIdentity(roles.Select(r => new Claim(Roles.ClaimType, r)), "test")) };

        /// <summary>A yes to all the part has now, or, as before an update, to just what's named.</summary>
        public void Agree(string part, string to, params string[] named) => Rows[ModelChoices.RowOf(part, to)] = ModelChoices.Yes(to, Modules.ModelUses.Where(u => ModuleSet.PartOf(u) == part && (named.Length == 0 || named.Contains(u.Id))));
        public void Choose(string of, string alias) => Rows[ModelChoices.RowOf(of)] = alias;

        public (ModelChoices Choices, ModelDesk Desk, IModels Models) Open()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(Said).Build();
            var settings = new SettingsReader(Modules, HouseholdSettings.InFiles(Modules, configuration));
            var choices = new ModelChoices(Modules, configuration, settings);
            choices.TakeUp(new Dictionary<string, string>(Rows));
            Opened = choices;
            var desk = new ModelDesk(new Gateway(new Clients(Gateway), configuration, settings, Clock), choices, Modules, Parts, Count, new Zone(), Clock, configuration, settings, Log);
            return (choices, desk, new ModelsHere(desk, Modules, Accessor));
        }
    }

    private static ModelQuestion Ask(string text = "Robin ate", string hide = "Robin") => new("Tidy this.", text, new("child", [hide]));

    private sealed record Seen(string Verdict);
    private static readonly byte[] Photo = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

    [Fact, Setting("home.models_a_day")]
    public async Task A_home_can_ask_only_so_often_in_a_day_whatever_its_for()
    {
        var house = new House();
        house.Said["Home:ModelsADay"] = "3";
        house.Agree("beta", Ours);
        house.Gateway.Does = (_, _) => new("""{"verdict":"Fine"}""");
        var models = house.Open().Models;
        foreach (var use in new[] { "beta.tidy", "beta.look", "beta.tidy" }) Assert.Null((await models.AskAsync<Seen>(use, Ask(), Ct)).Why);
        Assert.Equal(NoAnswer.EnoughToday, (await models.AskAsync<Seen>("beta.look", Ask(), Ct)).Why);
        Assert.Equal(NoAnswer.EnoughToday, (await models.StateAsync("beta.tidy", Ct)).Why);
        Assert.Equal(3, house.Gateway.Asked.Count);
    }

    [Fact]
    public async Task A_photo_goes_beside_the_words_and_what_was_shown_first_is_what_goes()
    {
        var house = new House();
        house.Agree("beta", Ours);
        house.Gateway.Does = (_, _) => new("""{"verdict":"Fine"}""");
        var models = house.Open().Models;
        var question = Ask() with { Pictures = [Photo] };

        var shown = await models.PreviewAsync<Seen>("beta.look", question, Ct);
        Assert.Empty(house.Gateway.Asked);
        Assert.Equal(Ours, shown.SentTo);
        Assert.Equal("Fine", (await models.AskAsync<Seen>("beta.look", question, Ct)).Value?.Verdict);

        var went = Assert.Single(house.Gateway.Asked);
        var parts = went["messages"]![1]!["content"]!.AsArray();
        Assert.Equal("beta-child-1 ate", parts[0]!["text"]!.GetValue<string>());
        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(Photo), parts[1]!["image_url"]!["url"]!.GetValue<string>());
        // The same, but for the letters of the photo.
        parts[1]!["image_url"]!["url"] = "(your photo, 0 KB)";
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(went, System.Text.Json.Nodes.JsonNode.Parse(shown.Value!)));
        Assert.DoesNotContain("Robin", shown.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_that_cant_look_isnt_sent_a_photo_and_still_answers_words()
    {
        var house = new House();
        house.Agree("beta", Ours);
        house.Gateway.Looks = new() { ["mock"] = false };
        var models = house.Open().Models;
        Assert.Equal(new ModelState(Ours, null, false), await models.StateAsync("beta.look", Ct));
        Assert.Equal((null, NoAnswer.NoPictures), Of(await models.AskAsync("beta.look", Ask() with { Pictures = [Photo] }, Ct)));
        Assert.Empty(house.Gateway.Asked);
        Assert.Equal(("Hello.", null), Of(await models.AskAsync("beta.look", Ask(), Ct)));

        // One that only finds out when it's asked. That one went, so it counts.
        house.Gateway.Looks = null;
        house.Gateway.Does = (_, _) => new(Status: HttpStatusCode.BadRequest);
        models = house.Open().Models;
        Assert.Null((await models.StateAsync("beta.look", Ct)).ReadsPictures);
        Assert.Equal((null, NoAnswer.NoPictures), Of(await models.AskAsync("beta.look", Ask() with { Pictures = [Photo] }, Ct)));
        Assert.Equal((null, NoAnswer.NotAnswering), Of(await models.AskAsync("beta.look", Ask(), Ct)));

        house.Gateway.Looks = new() { ["mock"] = true };
        Assert.True((await house.Open().Models.StateAsync("beta.look", Ct)).ReadsPictures);
        // Nobody else's page waits to hear about pictures.
        Assert.Null((await house.Open().Models.StateAsync("beta.tidy", Ct)).ReadsPictures);
    }

    [Fact]
    public async Task Only_a_use_that_says_so_sends_pictures_and_only_jpegs_of_a_sensible_size()
    {
        var house = new House();
        house.Agree("beta", Ours);
        var models = house.Open().Models;
        await Assert.ThrowsAsync<ArgumentException>(() => models.AskAsync("beta.tidy", Ask() with { Pictures = [Photo] }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => models.AskAsync("beta.look", Ask() with { Pictures = ["%PDF-1.7"u8.ToArray()] }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => models.AskAsync("beta.look", Ask() with { Pictures = [[.. Photo, .. new byte[ModelQuestion.MostPictures]]] }, Ct));
        Assert.Empty(house.Gateway.Asked);
    }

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
    public async Task A_page_can_say_that_all_thats_missing_is_a_first_yes_and_to_whom()
    {
        var house = new House();
        var state = await house.Open().Models.StateAsync("beta.tidy", Ct);
        Assert.Equal((Ours, NoAnswer.Off, true), (state.SentTo, state.Why, state.AwaitsYes));
        house.Agree("beta", Ours);
        Assert.False((await house.Open().Models.StateAsync("beta.tidy", Ct)).AwaitsYes);
        // Off altogether: a yes wouldn't do.
        house = new House();
        house.Said["Lumen:On"] = "false";
        Assert.False((await house.Open().Models.StateAsync("beta.tidy", Ct)).AwaitsYes);
    }

    [Fact]
    public async Task Nothing_is_sent_until_its_recipient_is_agreed_to_and_not_once_that_changes()
    {
        var house = new House();
        Assert.Equal((null, NoAnswer.Off), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Agree("alpha", Ours);
        Assert.Equal((null, NoAnswer.Off), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Agree("beta", Ours);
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

    /// <summary>A yes is a part's, and to one company: for all it uses models for, and for no other part.</summary>
    [Fact]
    public async Task One_yes_covers_a_part_and_no_other()
    {
        var house = new House();
        house.Agree("beta", Ours);
        var (choices, _, models) = house.Open();
        foreach (var use in new[] { "beta.tidy", "beta.nightly" }) Assert.True((await models.StateAsync(use, Ct)).Ready, use);
        Assert.False(choices.Agreed(house.Modules.ChatOf("alpha")!, Ours));
        Assert.Empty(choices.AgreedFor("alpha"));
        // Each use still has its own model, and one that goes to somebody else stops by itself.
        house.Choose("beta.tidy", "far");
        models = house.Open().Models;
        Assert.Equal(new ModelState(Theirs, NoAnswer.NotAgreed), await models.StateAsync("beta.tidy", Ct));
        Assert.True((await models.StateAsync("beta.nightly", Ct)).Ready);
        house.Agree("beta", Theirs);
        models = house.Open().Models;
        foreach (var use in new[] { "beta.tidy", "beta.nightly" }) Assert.True((await models.StateAsync(use, Ct)).Ready, use);
        Assert.Equal(new[] { Ours, Theirs }.Order(StringComparer.Ordinal), house.Opened.AgreedFor("beta"));
    }

    /// <summary>An update may bring a part something new to ask for. The yes covers it, unless nobody would be there to see it sent.</summary>
    [Fact]
    public async Task Something_new_that_runs_by_itself_waits_to_be_agreed_to()
    {
        var house = new House();
        house.Agree("beta", Ours, "beta.tidy", "beta.look");
        Assert.Equal(new ModelState(Ours, NoAnswer.NotAgreed), await house.Open().Models.StateAsync("beta.nightly", Ct));
        Assert.Equal((null, NoAnswer.NotAgreed), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        Assert.Empty(house.Gateway.Asked);
        Assert.Equal(["beta.nightly"], house.Opened.AddedSince("beta", Ours).Select(u => u.Id));
        house.Agree("beta", Ours, "beta.nightly", "beta.look");
        foreach (var use in new[] { "beta.tidy", "beta.nightly" }) Assert.True((await house.Open().Models.StateAsync(use, Ct)).Ready, use);
        Assert.Equal(["beta.tidy"], house.Opened.AddedSince("beta", Ours).Select(u => u.Id));
        house.Agree("beta", Ours);
        Assert.Empty(house.Open().Choices.AddedSince("beta", Ours));
        // One that was agreed to when somebody asked for it, and now runs by itself, is new.
        house.Rows[ModelChoices.RowOf("beta", Ours)] = ModelChoices.Yes(Ours, house.Modules.ModelUses.Where(u => u.Id.StartsWith("beta.", StringComparison.Ordinal)).Select(u => u with { Background = false }));
        Assert.Equal(NoAnswer.NotAgreed, (await house.Open().Models.StateAsync("beta.nightly", Ct)).Why);
        Assert.Equal(["beta.nightly"], house.Opened.AddedSince("beta", Ours).Select(u => u.Id));
    }

    [Fact]
    public async Task Off_for_its_part_or_everywhere_is_off()
    {
        var house = new House();
        house.Agree("beta", Ours);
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
        house.Agree("beta", Ours);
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
        house.Agree("beta", Ours);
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
        house.Agree("beta", Ours);
        house.Agree("beta", Ours);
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
        house.Agree("beta", Ours);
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
    public async Task There_are_only_so_many_a_day_and_one_that_was_never_sent_is_none()
    {
        var house = new House();
        house.Agree("beta", Ours);
        house.Gateway.Does = (_, _) => new(Down: true);
        Assert.Equal((null, NoAnswer.NotAnswering), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        house.Gateway.Does = (_, _) => new("Fine.");
        for (var i = 0; i < 2; i++) Assert.Equal(("Fine.", null), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        Assert.Equal((null, NoAnswer.EnoughToday), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        Assert.Equal(NoAnswer.EnoughToday, (await house.Open().Models.StateAsync("beta.nightly", Ct)).Why);
        house.Said["Lumen:UsesADay:beta.nightly"] = "3";
        Assert.Equal(("Fine.", null), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
    }

    /// <summary>It was sent, and may have been read and paid for, whatever came back.</summary>
    [Fact]
    public async Task One_that_was_sent_and_failed_is_one_of_the_days()
    {
        foreach (var turn in new[] { new Turn(Status: HttpStatusCode.InternalServerError), new Turn(Status: HttpStatusCode.TooManyRequests), new Turn("Half", Ends: "cut"), new Turn("Half", Ends: "error") })
        {
            var house = new House { Gateway = { Does = (_, _) => turn } };
            house.Agree("beta", Ours);
            for (var i = 0; i < 2; i++) Assert.Equal((null, NoAnswer.NotAnswering), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
            Assert.Equal((null, NoAnswer.EnoughToday), Of(await house.Open().Models.AskAsync("beta.nightly", Ask(), Ct)));
        }
    }

    [Fact]
    public async Task What_changes_while_the_gateway_is_asked_counts()
    {
        foreach (var change in new Action<House>[] { h => h.Opened.TakeUp(new Dictionary<string, string>()), h => h.Opened.TakeUp(new Dictionary<string, string>(h.Rows) { [ModelChoices.RowOf("home")] = "far" }), h => h.Parts.On = false })
        {
            var house = new House();
            house.Agree("beta", Ours);
            var models = house.Open().Models;
            house.Gateway.Listing = _ =>
            {
                change(house);
                return Task.CompletedTask;
            };
            Assert.Null((await models.AskAsync("beta.tidy", Ask(), Ct)).Value);
            Assert.Empty(house.Gateway.Asked);
        }
    }

    /// <summary>What was agreed for the old company isn't agreed for the new one by a line left behind.</summary>
    [Fact]
    public async Task The_homes_model_listed_again_for_somebody_else_is_nobodys()
    {
        var house = new House();
        house.Agree("beta", Ours);
        house.Said["Lumen:Models:1:Alias"] = "mock";
        house.Said["Lumen:Models:1:Title"] = "The usual";
        house.Said["Lumen:Models:1:SentTo"] = Ours;
        IConfiguration Said() => new ConfigurationBuilder().AddInMemoryCollection(house.Said).Build();
        Assert.Equal("The usual", house.Open().Choices.Offered.Single(m => m.Alias == "mock").Title);
        Assert.Empty(ModelList.InDoubt(Said()));
        foreach (var other in new[] { Theirs, "Two\nlines" })
        {
            house.Said["Lumen:SentTo"] = other;
            Assert.DoesNotContain(house.Open().Choices.Offered, m => m.Alias == "mock");
            Assert.Equal([("mock", "Lumen:Models and Lumen:SentTo")], ModelList.InDoubt(Said()));
            Assert.Equal((null, NoAnswer.NoModel), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        }

        Assert.Empty(house.Gateway.Asked);
        // Not said there at all, the list says it.
        house.Said["Lumen:SentTo"] = null;
        Assert.Contains(house.Open().Choices.Offered, m => m.Alias == "mock");
        // Two lines of the list that disagree are the list's to put right.
        house.Said["Lumen:Models:2:Alias"] = "far";
        house.Said["Lumen:Models:2:SentTo"] = Ours;
        Assert.Equal([("far", "Lumen:Models")], ModelList.InDoubt(Said()));
        house.Said["Lumen:Models:3:Alias"] = "mock";
        house.Said["Lumen:Models:3:SentTo"] = Theirs;
        house.Said["Lumen:SentTo"] = Ours;
        Assert.Contains(("mock", "Lumen:Models"), ModelList.InDoubt(Said()));
    }

    /// <summary>Foyer's answers in Feeding now, which has a switch over all of it and asks who may receive things.</summary>
    [Fact]
    public async Task Feedings_own_Lumen_doesnt_start_whatever_is_set()
    {
        var all = new[] { "Enabled", "Patterns", "Foods", "Events", "Catalog", "Plan" }.Select(f => KeyValuePair.Create("Feeding:Lumen:" + f, (string?)"true")).Append(new("Lumen:LiteLlm:BaseUrl", "http://gateway.example:4000"));
        var its = new Feeding.Module.LumenSettings(new ConfigurationBuilder().AddInMemoryCollection(all).Build());
        Assert.False(its.On);
        Assert.Contains("Lumen is Foyer's now", its.Off);
        Assert.False(its.Events || its.Food);
        Feeding.Services.FeatureFlags.IChatbotCapabilities may = its;
        foreach (var may1 in new[] { may.IsEnabledAsync(), may.CanChatAsync(), may.CanProactiveFlagsAsync(), may.CanSuggestAsync(), may.CanCreateCatalogAsync(), may.CanCreateEventsAsync(), may.CanCreatePlanAsync() }) Assert.False(await may1);
    }

    [Fact]
    public void Nothing_a_closed_part_has_to_set_is_shown_to_whoever_isnt_in()
    {
        var modules = new ModuleSet([new Alpha(), new Beta { Info = new Beta().Info with { Settings = [Setting.Flag("beta.own", "Beta:Lumen:Own", "Its own", "X", true)] } }], new ConfigurationBuilder().Build());
        var none = new ConfigurationBuilder().Build();
        Assert.Contains("beta.own", SettingsGrpcService.Theirs(modules, new HashSet<string>(), none).Select(s => s.Setting.Id));
        var left = SettingsGrpcService.Theirs(modules, new HashSet<string> { "beta" }, none);
        Assert.DoesNotContain(left, s => s.Part == "beta");
        Assert.Contains(left, s => s.Part == "alpha");
        Assert.Contains(left, s => s.Part == ModuleSet.Home);
    }

    [Fact]
    public void Nor_is_what_it_has_to_turn_off()
    {
        var modules = new ModuleSet([new Alpha(), new Beta { Info = new Beta().Info with { Switches = [new("beta.pump", "The pump", "X")] } }, new Foyer.Chores.ChoresPart()], new ConfigurationBuilder().Build());
        Assert.Contains("beta.pump", FeaturesGrpcService.Theirs(modules, new HashSet<string>()).Select(f => f.Feature.Id));
        var left = FeaturesGrpcService.Theirs(modules, new HashSet<string> { "beta" });
        Assert.DoesNotContain(left, f => f.Part == "beta");
        Assert.Contains(left, f => f.Part == "chores");
    }

    /// <summary>With the database away nothing can be counted, so nothing is sent, and a part's page isn't lost for it.</summary>
    [Fact]
    public async Task What_cant_be_counted_isnt_sent()
    {
        var house = new House { Count = new Away() };
        house.Agree("beta", Ours);
        house.Gateway.Does = (_, _) => new("Fine.");
        Assert.Equal((null, NoAnswer.NotAnswering), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        Assert.Equal(NoAnswer.NotAnswering, (await house.Open().Models.StateAsync("beta.tidy", Ct)).Why);
        Assert.Empty(house.Gateway.Asked);

        // Counted, never sent, and then not to be given back: it's used up, and that's all.
        house.Count = new Away(givingBack: true);
        house.Gateway.Does = (_, _) => new(Down: true);
        Assert.Equal((null, NoAnswer.NotAnswering), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
    }

    /// <summary>As the table counts, without one.</summary>
    private sealed class CountInMemory : IModelCount
    {
        private readonly ConcurrentDictionary<(string Use, DateOnly Day), int> used = new();

        public Task<bool> TakeAsync(string use, DateOnly day, int most, CancellationToken ct)
        {
            foreach (var old in used.Keys.Where(k => k.Day < day.AddDays(-1))) used.TryRemove(old, out _);
            var taken = false;
            used.AddOrUpdate((use, day), _ => (taken = most > 0) ? 1 : 0, (_, n) => (taken = n < most) ? n + 1 : n);
            return Task.FromResult(taken);
        }

        public Task GiveBackAsync(string use, DateOnly day)
        {
            used.AddOrUpdate((use, day), 0, (_, n) => Math.Max(0, n - 1));
            return Task.CompletedTask;
        }

        public Task<int> UsedAsync(string use, DateOnly day, CancellationToken ct) => Task.FromResult(used.GetValueOrDefault((use, day)));
        public Task<int> ForHomeAsync(DateOnly day, CancellationToken ct) => Task.FromResult(used.Where(u => u.Key.Day == day).Sum(u => u.Value));
    }

    private sealed class Away(bool givingBack = false) : IModelCount
    {
        public Task<bool> TakeAsync(string use, DateOnly day, int most, CancellationToken ct) => givingBack ? Task.FromResult(true) : throw new NpgsqlException("away");
        public Task GiveBackAsync(string use, DateOnly day) => throw new NpgsqlException("away");
        public Task<int> UsedAsync(string use, DateOnly day, CancellationToken ct) => throw new NpgsqlException("away");
        public Task<int> ForHomeAsync(DateOnly day, CancellationToken ct) => throw new NpgsqlException("away");
    }

    [Fact]
    public async Task A_page_doesnt_wait_for_a_gateway_that_says_nothing()
    {
        var gateway = new MockGateway { Aliases = ["mock"] };
        var (house, clock) = (new House(), new Clock());
        var asks = new Gateway(new Clients(gateway), new ConfigurationBuilder().AddInMemoryCollection(house.Said).Build(), new Chosen(), clock);
        var first = await asks.GlanceAsync();
        Assert.Equal((true, true), (first.Answering, first.Aliases!.Contains("mock")));
        gateway.Listing = ct => Task.Delay(Timeout.Infinite, ct);
        clock.Now += TimeSpan.FromMinutes(5);
        var began = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++)
        {
            // What it last said, and that it isn't saying it now.
            var then = await asks.GlanceAsync();
            Assert.Equal((false, true), (then.Answering, then.Aliases?.Contains("mock")));
        }

        Assert.InRange(began.Elapsed.TotalSeconds, 0, 3);
    }

    /// <summary>Keeps how long each wait was asked for, and is otherwise the time.</summary>
    private sealed class Waits : TimeProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> All { get; } = new();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            All.Enqueue(dueTime);
            return new Kept(this, base.CreateTimer(callback, state, dueTime, period));
        }

        private sealed class Kept(Waits of, ITimer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                of.All.Enqueue(dueTime);
                return timer.Change(dueTime, period);
            }

            public void Dispose() => timer.Dispose();
            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }

    [Fact]
    [Setting("home.model_answer"), Setting("home.lumen_quiet"), Setting("home.model_letters"), Setting("home.model_tokens")]
    public async Task How_long_and_how_much_is_as_whoever_runs_Foyer_says()
    {
        var (house, waits) = (new House(), new Waits());
        house.Clock = waits;
        house.Agree("beta", Ours);
        var most = Ask() with { Longest = 1_000_000 };
        Assert.Equal(("Hello.", null), Of(await house.Open().Models.AskAsync("beta.tidy", most, Ct)));
        Assert.Equal((true, true), (waits.All.Contains(TimeSpan.FromMinutes(3)), waits.All.Contains(TimeSpan.FromSeconds(90))));
        Assert.Equal(16_000, house.Gateway.Asked.Last()["max_tokens"]!.GetValue<int>());
        var longish = Ask(new string('a', 60_000));
        Assert.Equal(("Hello.", null), Of(await house.Open().Models.AskAsync("beta.tidy", longish, Ct)));

        waits.All.Clear();
        (house.Said["Lumen:ModelAnswer"], house.Said["Lumen:Quiet"], house.Said["Lumen:ModelLetters"], house.Said["Lumen:ModelTokens"]) = ("00:02:01", "00:00:41", "50000", "9000");
        Assert.Equal(("Hello.", null), Of(await house.Open().Models.AskAsync("beta.tidy", most, Ct)));
        Assert.Equal((true, true), (waits.All.Contains(TimeSpan.FromSeconds(121)), waits.All.Contains(TimeSpan.FromSeconds(41))));
        Assert.DoesNotContain(waits.All, w => w == TimeSpan.FromMinutes(3) || w == TimeSpan.FromSeconds(90));
        Assert.Equal(9000, house.Gateway.Asked.Last()["max_tokens"]!.GetValue<int>());
        Assert.Equal((null, NoAnswer.TooLong), Of(await house.Open().Models.AskAsync("beta.tidy", longish, Ct)));
    }

    /// <summary>As it was written before it was a setting.</summary>
    [Theory]
    [InlineData("25", null, "00:00:25", false)]
    [InlineData("25", "00:00:40", "00:00:40", false)]
    [InlineData("2", null, "00:00:05", true)]
    [InlineData("600", null, "00:05:00", true)]
    [InlineData("a while", null, "00:01:30", true)]
    public void What_the_files_said_of_a_quiet_model_still_holds(string files, string? now, string inForce, bool doubt)
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Lumen:LiteLlm:QuietSeconds"] = files, ["Lumen:Quiet"] = now }.Where(s => s.Value is not null));
        LumenOptions.SetUsual(configuration);
        Assert.Equal(doubt, LumenOptions.QuietInDoubt(configuration) is not null);
        var modules = new House().Modules;
        Assert.Equal(TimeSpan.Parse(inForce, System.Globalization.CultureInfo.InvariantCulture), new SettingsReader(modules, HouseholdSettings.InFiles(modules, configuration)).Get(ServerSettings.ModelQuiet));
    }

    [Fact]
    [Setting("home.models_listed")]
    public async Task The_list_of_models_is_asked_for_again_after_as_long_as_was_said()
    {
        var (gateway, clock, settings) = (new MockGateway { Aliases = ["mock"] }, new Clock(), new Chosen().With(ServerSettings.ModelsListed, TimeSpan.FromSeconds(100)));
        var asks = new Gateway(new Clients(gateway), new ConfigurationBuilder().AddInMemoryCollection(new House().Said).Build(), settings, clock);
        Assert.False(await asks.IsGoneAsync("mock", Ct));
        gateway.Aliases = ["far"];
        clock.Now += TimeSpan.FromSeconds(90);
        Assert.False(await asks.IsGoneAsync("mock", Ct));
        clock.Now += TimeSpan.FromSeconds(11);
        Assert.True(await asks.IsGoneAsync("mock", Ct));
    }

    [Fact]
    public async Task A_part_asks_for_its_own_uses_only()
    {
        var house = new House();
        house.Agree("beta", Ours);
        house.Accessor.HttpContext!.Request.Path = "/alpha/plan";
        await Assert.ThrowsAsync<ArgumentException>(() => house.Open().Models.AskAsync("beta.tidy", Ask(), Ct));
        house.Accessor.HttpContext.Request.Path = "/beta/week";
        Assert.Equal(("Hello.", null), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        // Another's, from a container that hasn't it.
        var modules = new ModuleSet([new Alpha(), new Beta()], new ConfigurationBuilder().AddInMemoryCollection([new("Modules", "beta")]).Build());
        await Assert.ThrowsAsync<ArgumentException>(() => new ModelsHere(house.Open().Desk, modules, new HttpContextAccessor { HttpContext = House.Someone(Roles.Adult) }).AskAsync("alpha.tidy", Ask(), Ct));
    }

    [Fact]
    public async Task What_comes_back_has_nothing_in_it_that_cant_be_seen()
    {
        var house = new House { Gateway = { Does = (_, _) => new("Pe\0as \u202Egnp.exe\u202C and\u2066 more\u2069\u0007\u001b[31m\n\tyes") } };
        house.Agree("beta", Ours);
        Assert.Equal(("Peas gnp.exe and more[31m\n\tyes", null), Of(await house.Open().Models.AskAsync("beta.tidy", Ask(), Ct)));
        house.Gateway.Does = (_, _) => new("""{"name":"Pe\u0000as \u202Egnp\u0007","course":"Main","minutes":3}""");
        Assert.Equal("Peas gnp", (await house.Open().Models.AskAsync<Dish>("beta.tidy", Ask(), Ct)).Value?.Name);
    }

    [Fact]
    public async Task An_answer_cut_short_is_none()
    {
        var house = new House { Gateway = { Does = (_, _) => new("Half of", Ends: "length") } };
        house.Agree("beta", Ours);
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
        house.Agree("beta", Ours);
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
        house.Agree("beta", Ours);
        var got = await house.Open().Models.AskAsync<Dish>("beta.tidy", Ask(), Ct);
        Assert.Equal((null, NoAnswer.Unreadable), (got.Value, got.Why));
    }

    [Fact]
    public async Task Json_between_fences_is_still_json()
    {
        var house = new House { Gateway = { Does = (_, _) => new("```json\n{\"name\":\"Peas\",\"course\":\"Main\",\"minutes\":3,\"again\":null}\n```") } };
        house.Agree("beta", Ours);
        Assert.Equal("Peas", (await house.Open().Models.AskAsync<Dish>("beta.tidy", Ask(), Ct)).Value?.Name);
    }

    [Fact]
    public async Task A_name_goes_back_into_json_as_words_whatever_is_in_it()
    {
        const string Name = "Anna \"Annie\" Lee \\";
        var house = new House { Gateway = { Does = (_, _) => new("```json\n{\"name\":\"beta-child-1's roast\",\"course\":\"Main\",\"minutes\":3}\n```") } };
        house.Agree("beta", Ours);
        Assert.Equal(Name + "'s roast", (await house.Open().Models.AskAsync<Dish>("beta.tidy", Ask(hide: Name), Ct)).Value?.Name);
    }

    /// <summary>Two names that become one when they're put back or cleaned: whichever was kept, the other would be lost without a word.</summary>
    [Theory]
    [InlineData("""{"a":"1","a\u0007":"2"}""")]
    [InlineData("""{"in":{"a":"1","a\u0007":"2"}}""")]
    [InlineData("""{"in":{"deep":{"a":"1","a\u0007":"2"}},"b":"3"}""")]
    [InlineData("""{"in":[{"b":"1"},{"a":"1","a\u0007":"2"}]}""")]
    [InlineData("""[[{"in":{"a":"1","a\u0007":"2"}}],"b"]""")]
    [InlineData("""{"in":{"Robin":"1","beta-child-1":"2"}}""")]
    public void Two_names_that_become_one_are_no_answer(string said) =>
        Assert.Null(StrictJson.Each(said, t => LumenText.Clean(t).Replace("beta-child-1", "Robin", StringComparison.Ordinal)));

    public sealed record Garden(string Rose, Dictionary<string, int> Beds);

    [Fact]
    public async Task A_child_called_what_a_part_calls_something_doesnt_change_the_schema()
    {
        var house = new House { Gateway = { Does = (_, _) => new("""{"rose":"beta-child-1's","beds":{"beta-child-1":2}}""") } };
        house.Agree("beta", Ours);
        var got = await house.Open().Models.AskAsync<Garden>("beta.tidy", new("Rose is a child.", "Rose dug", new("child", ["Rose"])), Ct);
        Assert.Equal(("Rose's", 2), (got.Value?.Rose, got.Value?.Beds["Rose"]));
        var system = (string)house.Gateway.Asked.Single()["messages"]![0]!["content"]!;
        Assert.StartsWith("beta-child-1 is a child.", system);
        Assert.Contains("\"rose\":", system);
    }

    public sealed record Box<T>(T Inside);
    public sealed record Holds(Box<string?> Box);
    public sealed class Names : List<string>;
    public sealed record Named(Names Names);
    public sealed record Anything(object What);
    public sealed record AnyJson(JsonElement What);

    /// <summary>Said when it's written, whether or not there's a model: it's the code that's wrong.</summary>
    [Fact]
    public async Task What_cant_be_checked_cant_be_asked_for()
    {
        var models = new House().Open().Models;
        async Task RefusedAsync<T>() where T : class => Assert.Contains(typeof(T).Name.Split('`')[0], (await Assert.ThrowsAsync<ArgumentException>(() => models.AskAsync<T>("beta.tidy", Ask(), Ct))).Message);
        await RefusedAsync<string>();
        await RefusedAsync<List<string>>();
        await RefusedAsync<string[]>();
        await RefusedAsync<Dictionary<string, string>>();
        await RefusedAsync<Box<string>>();
        await RefusedAsync<Holds>();
        await RefusedAsync<Named>();
        await RefusedAsync<Anything>();
        await RefusedAsync<AnyJson>();
        await RefusedAsync<object>();
        Assert.Equal(NoAnswer.Off, (await models.AskAsync<Lots>("beta.tidy", Ask(), Ct)).Why);
        Assert.Equal(NoAnswer.Off, (await models.AskAsync<Dish>("beta.tidy", Ask(), Ct)).Why);
    }

    [Fact]
    public void One_without_a_title_goes_by_its_company()
    {
        static string[] Titles(params (string Key, string Value)[] said) => [.. ModelList.Offered(new ConfigurationBuilder().AddInMemoryCollection(said.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build()).Select(m => m.Title)];
        Assert.Equal(["DeepSeek"], Titles(("Lumen:LiteLlm:DefaultModel", "deepseek"), ("Lumen:SentTo", "DeepSeek, in China")));
        Assert.Equal(["Quick"], Titles(("Lumen:Models:0:Alias", "fast"), ("Lumen:Models:0:Title", "Quick"), ("Lumen:Models:0:SentTo", "Nobody, nowhere")));
        // Two of one company's would be told apart by nothing.
        Assert.Equal(["fast", "slow"], Titles(("Lumen:Models:0:Alias", "fast"), ("Lumen:Models:0:SentTo", "Nobody, nowhere"), ("Lumen:Models:1:Alias", "slow"), ("Lumen:Models:1:SentTo", "Nobody, nowhere")).Order());
    }

    /// <summary>What's agreed to is all of it, by name. A chat may still go to them from a part this adult isn't told of, so it's never said that nothing does.</summary>
    [Fact]
    public void What_a_yes_covers_is_said_by_name()
    {
        var part = new Foyer.Contracts.Home.V1.PartModels { Id = "alpha", Name = "Alpha", Uses = { new Foyer.Contracts.Home.V1.ModelUse { Id = "alpha.chat", Title = "Lumen" }, new Foyer.Contracts.Home.V1.ModelUse { Id = "alpha.tidy", Title = "Tidying" }, new Foyer.Contracts.Home.V1.ModelUse { Id = "alpha.nightly", Title = "Nightly look", Background = true } } };
        Assert.Equal("Lumen, and tidying and nightly look (by itself, with nobody asking)", Foyer.Host.Components.AppAi.Does([.. part.Uses]));

        string New(params string[] added) => Foyer.Host.Components.ModelSettings.New(part, new() { SentTo = Ours, Agreed = true, Added = { added } });
        Assert.Equal("Added since this was agreed: Tidying, which it covers.", New("alpha.tidy"));
        Assert.Equal("Added since this was agreed: Nightly look, which runs by itself and waits until you agree again.", New("alpha.nightly"));
        Assert.Equal("Added since this was agreed: Tidying, which it covers, and Nightly look, which runs by itself and waits until you agree again.", New("alpha.tidy", "alpha.nightly"));
    }

    public sealed record Lots(IReadOnlyList<string> Names, Dictionary<string, string> By, double Weight, float Small, IReadOnlyList<string?>? Maybe = null, IReadOnlyList<int?>? Counts = null, string[][]? Rows = null, Dictionary<string, List<Dish>>? Days = null);

    [Theory]
    [InlineData("""{"names":["a"],"by":{"a":"b"},"weight":1.5,"small":2,"maybe":["a",null],"counts":[1,null],"rows":[["a"]],"days":{"x":[{"name":"Peas","course":"Main","minutes":3}]}}""", true)]
    [InlineData("""{"names":["a",null],"by":{},"weight":1,"small":2}""", false)]
    [InlineData("""{"names":[],"by":{"a":null},"weight":1,"small":2}""", false)]
    [InlineData("""{"names":[],"by":{},"weight":1,"small":2,"rows":[null]}""", false)]
    [InlineData("""{"names":[],"by":{},"weight":1,"small":2,"rows":[["a",null]]}""", false)]
    [InlineData("""{"names":[],"by":{},"weight":1,"small":2,"days":{"x":[null]}}""", false)]
    [InlineData("""{"names":[],"by":{},"weight":1e999,"small":2}""", false)]
    [InlineData("""{"names":[],"by":{},"weight":-1e999,"small":2}""", false)]
    [InlineData("""{"names":[],"by":{},"weight":1,"small":1e39}""", false)]
    [InlineData("""{"names":[],"by":{},"weight":"NaN","small":2}""", false)]
    public async Task Json_holds_no_null_and_no_number_that_it_cant(string said, bool good)
    {
        var house = new House { Gateway = { Does = (_, _) => new(said) } };
        house.Agree("beta", Ours);
        var got = await house.Open().Models.AskAsync<Lots>("beta.tidy", Ask(), Ct);
        Assert.Equal((good, good ? null : NoAnswer.Unreadable), (got.Value is not null, got.Why));
    }

    [Fact]
    public async Task A_proof_is_for_one_question_once_and_not_for_long()
    {
        var (keys, clock) = (new EphemeralDataProtectionProvider(), new Clock());
        var used = new UsedHere();
        var (part, front) = (new ModelProof(keys, used, clock), new ModelProof(keys, used, clock));
        using var home = CurrentHome.Be(Guid.NewGuid());
        var (tidy, nightly) = (Encoding.UTF8.GetBytes("""{"use":"beta.tidy"}"""), Encoding.UTF8.GetBytes("""{"use":"beta.nightly"}"""));

        var proof = part.Make("/a", tidy);
        Assert.True(front.IsOne(proof));
        Assert.False(await front.TakeAsync(proof, "/a", nightly, Ct));
        Assert.False(await front.TakeAsync(proof, "/b", tidy, Ct));
        Assert.True(await front.TakeAsync(proof, "/a", tidy, Ct));
        Assert.False(await front.TakeAsync(proof, "/a", tidy, Ct));

        var late = part.Make("/a", tidy);
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.False(front.IsOne(late));
        Assert.False(await front.TakeAsync(late, "/a", tidy, Ct));
        // Used once and forgotten isn't good again.
        Assert.False(await front.TakeAsync(proof, "/a", tidy, Ct));

        foreach (var forged in new[] { null, "", "x", new ModelProof(new EphemeralDataProtectionProvider(), used, clock).Make("/a", tidy), keys.CreateProtector("foyer.assistant-call.v1").Protect(JsonSerializer.Serialize(new { Until = clock.Now.AddDays(1) })) })
        {
            Assert.False(front.IsOne(forged));
            Assert.False(await front.TakeAsync(forged, "/a", tidy, Ct));
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    [Fact]
    public async Task What_was_said_to_one_recipient_isnt_sent_to_another()
    {
        var gamma = new Gamma();
        Task<Outgoing> To(string who) => Outgoing.OpenAsync(new("any", "Any", who), [gamma.Info], _ => gamma, null!, TimeSpan.FromSeconds(10), TimeProvider.System, Ct);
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
