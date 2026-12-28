using System.ComponentModel;
using System.Text.Json.Nodes;
using Foyer.Host.Assistants;
using Foyer.StandIns;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Foyer.UnitTests;

/// <summary>Drafts of a part whose ids are numbers, that logs things as they happen. Its answers and tools are shaped as Feeding's are.</summary>
public class DraftWordsTests
{
    public sealed record InMeal(int FoodId, string? Amount = null);

    [McpServerToolType]
    public sealed class Ward
    {
        [McpServerTool(Name = "list_all", ReadOnly = true)]
        public string All() => "";

        [McpServerTool(Name = "get_food", ReadOnly = true)]
        public string One([IdOf("food")] int id) => "";

        [McpServerTool(Name = "log_dose")]
        public string Dose(int medicineId, int amountMl = 0, string? notes = null, [Description("Leave out for now."), NowIfLeftOut] string? time = null, string? clientId = null) => "";

        [McpServerTool(Name = "plan")]
        public string Plan(int[] foodIds, InMeal[]? inside = null, [IdOf("food")] int[]? madeFrom = null) => "";

        [McpServerTool(Name = "change_thing")]
        public string Change(int id) => "";

        [McpServerTool(Name = "change_food")]
        public string ChangeFood([IdOf("food")] int id) => "";
    }

    private sealed class Module(string id, Type tools) : IModule
    {
        public ModuleInfo Info { get; } = new Beta().Info with { Id = id };
        public System.Reflection.Assembly Pages => typeof(DraftWordsTests).Assembly;
        public IReadOnlyList<Type> Tools => [tools];
        public void AddServices(IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration) { }
        public void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routes) { }
    }

    private static readonly ToolSet Tools = new([new Module("ward", typeof(Ward))]);
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 4, 31, 42, TimeSpan.Zero);
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    private static Tool Of(string name) => McpServerTool.Create(typeof(Ward).GetMethods().First(m => m.GetCustomAttributes(typeof(McpServerToolAttribute), false) is [McpServerToolAttribute t] && t.Name == name), new Ward()).ProtocolTool;

    private static DraftWords Known(string found = """{"medicines":[{"id":3,"name":"Panadol"}],"foods":[{"id":3,"name":"Peanut"},{"id":12,"name":"Egg"},{"id":14,"name":"Oats"}]}""")
    {
        var words = new DraftWords();
        words.Learn(new("list_all", []), JsonNode.Parse(found), Tools.Find("list_all"));
        return words;
    }

    private static string? Say(DraftWords words, string tool, string arguments, out string wrong) => words.For(Of(tool), JsonNode.Parse(arguments)!.AsObject(), null, out wrong, Tools.Find(tool));

    [Fact]
    public void Numbers_that_are_ids_are_shown_by_name_and_by_what_they_are()
    {
        var words = Known();
        Assert.Equal("Medicine: “Panadol”\nAmount ml: 3", Say(words, "log_dose", """{"medicineId":3,"amountMl":3}""", out _));
        // Looked up again before it's done, like any other.
        Assert.Single(words.Used);
        Assert.Equal("Food: “Peanut”, “Egg”\nInside: (Food: “Oats”; Amount: “3”)\nMade from: “Peanut”", Say(words, "plan", """{"foodIds":[3,12],"inside":[{"foodId":14,"amount":"3"}],"madeFrom":[3]}""", out _));
        Assert.Equal("It: “Egg”", Say(words, "change_food", """{"id":12}""", out _));
    }

    [Theory]
    // Nothing of that kind is known by it, though something else is.
    [InlineData("log_dose", """{"medicineId":12}""")]
    [InlineData("log_dose", """{"medicineId":"12"}""")]
    [InlineData("log_dose", """{"medicineId":3.5}""")]
    [InlineData("plan", """{"foodIds":[3,99]}""")]
    // It doesn't say what it's the id of.
    [InlineData("change_thing", """{"id":3}""")]
    public void A_number_nobody_can_name_is_not_suggested(string tool, string arguments)
    {
        Assert.Null(Say(Known(), tool, arguments, out var wrong));
        Assert.StartsWith("Not suggested", wrong);
        Assert.Contains("Look it up", wrong);
    }

    [Fact]
    public void An_assistants_call_shows_a_number_for_what_it_is()
    {
        var words = new DraftWords(unnamed: true);
        Assert.Equal("Medicine: 3 (an id)\nAmount ml: 3", Say(words, "log_dose", """{"medicineId":3,"amountMl":3}""", out _));
        Assert.Equal("It: 3 (an id)", Say(words, "change_thing", """{"id":3}""", out _));
    }

    [Fact]
    public void One_thing_found_by_its_id_is_known_for_what_was_asked_for()
    {
        var words = new DraftWords();
        words.Learn(new("get_food", new() { ["id"] = 12 }), JsonNode.Parse("""{"id":12,"name":"Egg","kinds":[{"id":3,"name":"Allergens"}]}"""), Tools.Find("get_food"));
        Assert.Equal("Food: “Egg”", Say(words, "plan", """{"foodIds":[12]}""", out _));
        Assert.Null(Say(words, "plan", """{"foodIds":[3]}""", out _));
    }

    [Fact]
    public void A_name_beside_another_things_id_is_that_things()
    {
        var words = Known("""{"entries":[{"id":7,"medicineId":3,"medicineName":"Panadol","title":"Fever"}]}""");
        Assert.Equal("Medicine: “Panadol”", Say(words, "log_dose", """{"medicineId":3}""", out _));
        Assert.Null(Say(words, "log_dose", """{"medicineId":7}""", out _));
    }

    [Fact]
    public void Two_names_for_one_number_are_none()
    {
        // Two lists that call what's in them the same and mean different things.
        var words = Known("""{"morning":{"foods":[{"id":3,"name":"Peanut"}]},"shop":{"foods":[{"id":3,"name":"Bread"}]}}""");
        Assert.Null(Say(words, "plan", """{"foodIds":[3]}""", out _));
    }

    [Fact]
    public void Another_parts_numbers_are_its_own()
    {
        var words = new DraftWords();
        words.Learn(new("theirs", []), JsonNode.Parse("""{"foods":[{"id":3,"name":"Cat food"}]}"""), Tools.Find("list_all")! with { Part = "shop" });
        Assert.Null(Say(words, "plan", """{"foodIds":[3]}""", out _));
    }

    [Fact]
    public void An_id_for_doing_it_once_is_Foyers_to_make_and_not_shown()
    {
        var (tool, facts, theirs) = (Of("log_dose"), Tools.Find("log_dose")!, Guid.NewGuid().ToString());
        foreach (var given in new[] { "", "\"clientId\":\"again\",", $"\"clientId\":\"{theirs}\"," })
        {
            var arguments = JsonNode.Parse($"{{{given}\"medicineId\":3}}")!.AsObject();
            var filled = facts.Filled(tool, arguments, Now, Brisbane, ownId: true);
            Assert.True(Guid.TryParse(filled["clientId"]!.GetValue<string>(), out _));
            Assert.NotEqual(theirs, filled["clientId"]!.GetValue<string>());
            // What the model asked for is left as it was, to tell the same draft twice.
            Assert.Equal(given.Length > 0, arguments.ContainsKey("clientId"));
            Assert.Equal("Medicine: “Panadol”\nTime: 28 December 2026, 2:31 pm (UTC+10:00)", Known().For(tool, filled, null, out _, facts));
        }

        // An assistant sends the same one again when no answer came.
        Assert.Equal(theirs, facts.Filled(tool, new() { ["clientId"] = theirs }, Now, Brisbane, ownId: false)["clientId"]!.GetValue<string>());
        // One that takes none is given none.
        Assert.Equal("""{"foodIds":[3]}""", Tools.Find("plan")!.Filled(Of("plan"), new() { ["foodIds"] = new JsonArray(3) }, Now, Brisbane, ownId: true).ToJsonString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"time":null}""")]
    [InlineData("""{"time":" "}""")]
    public void A_time_left_out_is_when_it_was_suggested(string given)
    {
        var facts = Tools.Find("log_dose")!;
        Assert.Equal("2026-12-28T14:31:00+10:00", facts.Filled(Of("log_dose"), JsonNode.Parse(given)!.AsObject(), Now, Brisbane, ownId: true)["time"]!.GetValue<string>());
        Assert.Equal("2026-12-28 09:00", facts.Filled(Of("log_dose"), new() { ["time"] = "2026-12-28 09:00" }, Now, Brisbane, ownId: true)["time"]!.GetValue<string>());
    }
}
