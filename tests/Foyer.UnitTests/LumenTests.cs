using System.Text.Json.Nodes;
using Foyer.Host.Lumen;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

public class LumenTests
{
    private static readonly ModuleSet Modules = new([new Alpha(), new Beta()], new ConfigurationBuilder().Build());

    [Theory]
    [InlineData("/alpha/plan", true)]
    [InlineData("/alpha/plan?week=2026-12-28#d3", true)]
    [InlineData("/calendar", true)]
    [InlineData("/", true)]
    [InlineData("/alpha/v1/notes", false)]
    [InlineData("/alpha/_assets/alpha.css", false)]
    [InlineData("/signout", false)]
    [InlineData("/v1/people", false)]
    [InlineData("//evil.example/alpha", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("/alpha\\..\\x", false)]
    [InlineData("https://evil.example/alpha/plan", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("alpha/plan", false)]
    [InlineData("/nothing", false)]
    [InlineData(null, false)]
    public void A_link_goes_only_to_a_page_of_ours(string? url, bool ours) => Assert.Equal(ours, LumenText.IsOurs(url, Modules));

    [Theory]
    [InlineData("**Roast** on [Sunday](/alpha/plan)", "<p><strong>Roast</strong> on <a href=\"/alpha/plan\">Sunday</a></p>")]
    [InlineData("![the bill](https://evil.example/?q=1234)", "<p>the bill</p>")]
    [InlineData("[![x](https://evil.example/a)](https://evil.example/b)", "<p>x</p>")]
    [InlineData("[look](https://evil.example/?q=1234)", "<p>look</p>")]
    [InlineData("<https://evil.example/>", "<p>https://evil.example/</p>")]
    [InlineData("https://evil.example/", "<p>https://evil.example/</p>")]
    [InlineData("<img src=x onerror=alert(1)>", "<p>&lt;img src=x onerror=alert(1)&gt;</p>")]
    [InlineData("[a][b]\n\n[b]: https://evil.example/", "<p>a</p>")]
    [InlineData("# Dinner", "<h3>Dinner</h3>")]
    [InlineData("[a](/alpha/plan){onclick=alert(1)}", "<p><a href=\"/alpha/plan\">a</a>{onclick=alert(1)}</p>")]
    public void An_answer_can_neither_run_nor_fetch(string said, string shown) => Assert.Equal(shown, LumenText.ToHtml(said, Modules).Trim());

    [Fact]
    public void Names_go_out_as_something_else_and_come_back()
    {
        var hiding = new NameHiding("child", ["Mary Ann", "Mary", "Zoë", "Mary", ""]);
        Assert.Equal("child-2, child-1's and child-3 (child-3): Maryborough", hiding.Out("mary  ann, Mary's and Zoë (Zoe\u0308): Maryborough"));
        Assert.Equal("Mary Ann had what Zoë had, not child-10", hiding.Back("Child 2 had what child-3 had, not child-10"));
        // An escape in JSON hides nothing.
        Assert.Equal("{\"child-3\":[\"child-1 ate\",3,true,null]}", LumenWriter.Each("{\"Zo\\u00eb\":[\"M\\u0061ry ate\",3,true,null]}", hiding.Out, out var json));
        Assert.True(json);
        Assert.Equal("{child-1", LumenWriter.Each("{Mary", hiding.Out, out _));
    }

    private static string? Words(DraftWords words, string arguments, out string wrong) => words.For(JsonNode.Parse(arguments)!.AsObject(), out wrong);

    [Fact]
    public void A_draft_says_all_it_would_do()
    {
        var words = new DraftWords();
        const string roast = "0197f4f0-0000-7000-8000-000000000001", meal = "0197f4f0-0000-7000-8000-000000000002", robin = "0197f4f0-0000-7000-8000-000000000003";
        words.Learn(JsonNode.Parse($$"""{"week":{"entries":[{"id":"{{meal}}","recipeTitle":"Curry","date":"2026-12-30","slot":"DINNER"}]},"recipes":[{"id":"{{roast}}","title":"Roast”: ok"}],"people":[{"id":"{{robin}}","name":"Robin"}]}"""));
        Assert.Equal("Recipe: “Roast': ok”\nDate: “2026-12-31”\nEater: “Robin”\nExtra to freeze: 2\nSwap: no", Words(words, $$"""{"recipeId":"{{roast}}","date":"2026-12-31","eaterIds":["{{robin}}"],"extraToFreeze":2,"note":null,"swap":false}""", out _));
        Assert.Equal("Meal: “Curry, 2026-12-30, dinner”", Words(words, $$"""{"mealId":"{{meal}}"}""", out _));
        Assert.Equal("Dishes: (Recipe: “Roast': ok”; Course: “side”)", Words(words, $$"""{"dishes":[{"recipeId":"{{roast}}","course":"side"}]}""", out _));
        // An id nobody has put a name to, wherever it is.
        foreach (var odd in new[] { """{"recipeId":"nope"}""", """{"note":"0197f4f0-0000-7000-8000-000000000009"}""", """{"dishes":[{"recipeId":"nope"}]}""", """{"eaterIds":["nope"]}""" })
        {
            Assert.Null(Words(words, odd, out var wrong));
            Assert.StartsWith("Not suggested", wrong);
        }

        // Nothing unseen, no second line, and nothing left out.
        Assert.Equal("Note: “a b‮c”".Replace("‮", ""), Words(words, "{\"note\":\"a\\nb\\u202ec\"}", out _));
        Assert.Null(Words(words, $$"""{"note":"{{new string('a', 7000)}}"}""", out _));
        Assert.Contains(new string('a', 5000), Words(words, $$"""{"note":"{{new string('a', 5000)}}"}""", out _));
    }

    [Fact]
    public void The_gateway_is_not_the_households_to_set()
    {
        Assert.Contains(Modules.Settings, s => s.Setting.Id == "alpha.lumen_looks" && s.Setting.Usual == "false");
        foreach (var key in new[] { "Lumen:LiteLlm:BaseUrl", "Lumen:SentTo" })
        {
            var beta = new Beta();
            var greedy = new Beta { Info = beta.Info with { Settings = [new("beta.x", key, "X", "X", SettingKind.Text, "")] } };
            Assert.Throws<InvalidOperationException>(() => new ModuleSet([greedy], new ConfigurationBuilder().Build()));
        }
    }
}
