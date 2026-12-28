using System.Text.Json.Nodes;
using Foyer.Host.Assistants;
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
        var hiding = Hide("Mary Ann", "Mary", "Zoë", "Mary", "");
        Assert.Equal("mise-child-2, mise-child-1's and mise-child-3 (mise-child-3): Maryborough", hiding.Out("mary  ann, Mary's and Zoë (Zoe\u0308): Maryborough"));
        Assert.Equal("Mary Ann had what Zoë had, not mise-child-10, a child 1 year old", hiding.Back("Mise-Child 2 had what mise-child-3 had, not mise-child-10, a child 1 year old"));
        // An escape in JSON hides nothing.
        Assert.Equal("{\"mise-child-3\":[\"mise-child-1 ate\",3,true,null]}", Outgoing.Each("{\"Zo\\u00eb\":[\"M\\u0061ry ate\",3,true,null]}", hiding.Out, out var json));
        Assert.True(json);
        Assert.Equal("{mise-child-1", Outgoing.Each("{Mary", hiding.Out, out _));
    }

    [Theory]
    [InlineData("J.R.", "J.R.", "JR", "J. R.", "j.r")]
    [InlineData("robin.smith", "robin.smith", "Robin Smith", "Robin.Smith", "robin_smith")]
    [InlineData("Anna (Annie) Lee", "Anna (Annie) Lee", "Anna Annie Lee", "Anna “Annie” Lee", "anna-annie-lee")]
    [InlineData("St Clair", "St Clair", "St. Clair", "St** Clair", "St.Clair")]
    public void A_name_with_marks_in_it_is_hidden(string name, params string[] said)
    {
        foreach (var one in said)
        {
            Assert.Equal("Did mise-child-1 eat?", Hide(name).Out($"Did {one} eat?"));
            Assert.Equal($"Did {name} eat?", Hide(name).Back(Hide(name).Out($"Did {one} eat?")));
        }
    }

    [Fact]
    public void An_apostrophe_is_part_of_a_name_or_the_edge_of_one()
    {
        // Words that only look like a name with the apostrophe out.
        const string words = "we'd say she'll, we’ll and I'll; it's his, don't, they're, I've, I'm";
        Assert.Equal(words, Hide("Wed", "Shell", "Well", "Ill", "Its", "Ll", "S", "T", "Re", "Ve", "M", "D").Out(words));
        foreach (var said in new[] { "D'Arcy", "Darcy", "D Arcy", "D’Arcy" })
        {
            Assert.Equal("said'mise-child-1' and mise-child-1's", Hide("D'Arcy").Out($"said'{said}' and {said}'s"));
            Assert.Equal("mise-child-1'll", Hide("D Arcy").Out(said == "Darcy" ? "D'Arcy'll" : said + "'ll"));
        }

        Assert.Equal("{\"a\":\"mise-child-1\\u2019ll\"} mise-child-1&#39;ll", Hide("Mia").Out("{\"a\":\"Mia\\u2019ll\"} Mia&#39;ll"));
    }

    [Theory]
    [InlineData("D'Arcy", "D' Arcy", "D ' Arcy", "D\\'Arcy", "D''Arcy", "D’ Arcy", "Darcy")]
    [InlineData("ONeil", "O'Neil", "O’Neil", "O\\'Neil", "O' Neil", "Oneil")]
    [InlineData("Darcy", "D'Arcy", "D’Arcy", "Darcy")]
    public void An_apostrophe_goes_astray_in_a_name(string name, params string[] said)
    {
        foreach (var one in said) Assert.Equal("Did mise-child-1's eat?", Hide(name).Out($"Did {one}'s eat?"));
    }

    [Fact]
    public void A_word_with_a_name_at_its_start_is_still_a_word()
    {
        const string words = "I don't, can’t and won't, ma'am. Don\\'t. The don'ts";
        var hiding = Hide("Can", "Don", "Ma", "Won");
        Assert.Equal(words, hiding.Out(words));
        Assert.Equal("mise-child-2'll, mise-child-1's, 'mise-child-4' and mise-child-3 am", hiding.Out("Don'll, Can's, 'Won' and Ma am"));
        // Quoted side by side, they're two people.
        Assert.Equal("'Anna' 'Lee'", Hide("Anna Lee").Out("'Anna' 'Lee'"));
    }

    [Theory]
    [InlineData("James", "the Jameses", "the mise-child-1es")]
    [InlineData("Max", "Maxes' and Max's", "mise-child-1es' and mise-child-1's")]
    [InlineData("Josh", "Joshes", "mise-child-1es")]
    [InlineData("Mia", "Miaes", "Miaes")]
    public void Several_of_a_name_are_hidden(string name, string said, string sent)
    {
        Assert.Equal(sent, Hide(name).Out(said));
        Assert.Equal(said, Hide(name).Back(sent));
    }

    [Fact]
    public void What_is_not_quite_JSON_is_not_taken_for_it()
    {
        foreach (var odd in new[] { """{"text":"\ud800"}""", """{"\ud800":1}""", """["a",{"b":["\udc00"]}]""" })
        {
            Assert.Null(Outgoing.Json(odd));
            Assert.Equal(odd, Outgoing.Each(odd, t => t, out var json));
            Assert.False(json);
        }
    }

    [Fact]
    public void A_long_recipe_is_all_there_and_no_longer_than_it_has_to_be()
    {
        var words = new DraftWords();
        words.Learn(new("look", []), JsonNode.Parse("""{"recipes":[{"id":"r","title":"Feast"}],"entries":[{"id":"m","recipeTitle":"Curry","date":"2026-12-30","slot":"MEAL_SLOT_DINNER"}]}"""));
        // Plain words, however the part's answer had it.
        Assert.Equal("Meal: “Curry, 2026-12-30, dinner”", Words(words, """{"mealId":"m"}""", out _));

        var step = new string('a', 150);
        var steps = new JsonArray([.. Enumerable.Range(0, 40).Select(i => new JsonObject { ["course"] = step + i, ["minutes"] = i == 3 ? 5 : 0 })]);
        var says = Words(words, new JsonObject { ["recipeId"] = "r", ["dishes"] = steps }.ToJsonString(), out var wrong);
        Assert.Equal("", wrong);
        Assert.Contains($"(Course: “{step}2”), (Course: “{step}3”; Minutes: 5), (Course: “{step}4”)", says);
        // Nought may still take something away, so it's said, once.
        Assert.EndsWith("\nDishes, where it isn't said: minutes 0", says);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(says!, "minutes 0"));
    }

    [Fact]
    public void What_is_round_a_name_stays()
    {
        // The stop is the sentence's, or the name's own.
        Assert.Equal("Ask mise-child-1. Then go.", Hide("Tom").Out("Ask Tom. Then go."));
        Assert.Equal("Ask J.R. Then go.", Hide("J.R.").Back(Hide("J.R.").Out("Ask J. R. Then go.")));
        // Two people in a list, or in two sentences, aren't the one with both their names.
        foreach (var two in new[] { "Anna, Lee and Tom", "Is that Anna? Lee is home", "I saw Anna. Lee is home", "Anna & Lee", "Anna (Lee is home)", "[\"Anna\",\"Lee\"]" })
        {
            Assert.Equal(two, Hide("Anna Lee").Out(two));
            var each = Hide("Anna", "Anna Lee", "Lee");
            var gone = each.Out(two);
            Assert.Equal(two.Replace("Anna", "mise-child-1").Replace("Lee", "mise-child-3"), gone);
            Assert.Equal(two, each.Back(gone));
        }

        // Digits beside a name don't run into the number that stands for it, and part of a letter isn't a name.
        foreach (var text in new[] { "Mia2015", "Mia_2015", "2015Mia", "Mia0" }) Assert.Equal(text, Hide("Mia").Back(Hide("Mia").Out(text)));
        Assert.Equal("小mise-child-1好", Hide("美").Out("小美好"));
        Assert.Equal("小美好", Hide("美").Back("小mise-child-1好"));
        foreach (var text in new[] { "Hi🦄", "x_🦄 🦄_2", "🦄🦄" }) Assert.Equal(text, Hide("🦄").Back(Hide("🦄").Out(text)));
        Assert.Equal("All. Of, it?", Hide(".", "?", "-").Out("All. Of, it?"));
        Assert.Equal("난", Hide("나").Out("난"));
        Assert.Equal("R22 and 17", Hide("R2", "7").Out("R22 and 17"));
    }

    [Fact]
    public void Any_name_is_hidden_as_it_was_saved_and_comes_back()
    {
        string[] pieces = ["Mia", "O", "é", "e\u0301", "ß", "Ł", "İ", "ﬁ", "7", "42", "Ольга", "Σοφίας", "美", "さくら", "나", "محمد", "नीता", "ณัฐ", "𐐷", "①", "™",
            " ", " ", "-", "–", "_", "+", ".", ",", ";", ":", "!", "?", "(", ")", "[", "]", "{", "}", "<", ">", "'", "’", "\"", "“", "/", "\\", "|", "&", "%", "#", "@", "*", "~", "^", "$", "=", "·", "…", "`", "\u00ad", "\u200d", "\u00a0", "🦄", "👩‍🍳", "❤️", "🇦🇺", "1️⃣"];
#pragma warning disable CA5394 // The same names each time.
        var random = new Random(11);
        var names = pieces.Concat(Enumerable.Range(0, 4000).Select(_ => string.Concat(Enumerable.Range(0, random.Next(1, 7)).Select(_ => pieces[random.Next(pieces.Length)])))).Select(n => n.Trim())
#pragma warning restore CA5394
            // Marks alone aren't a name, and hiding every full stop would leave nothing to read.
            .Where(n => n.EnumerateRunes().Any(r => System.Text.Rune.IsLetterOrDigit(r) || System.Text.Rune.GetUnicodeCategory(r) is System.Globalization.UnicodeCategory.OtherSymbol or System.Globalization.UnicodeCategory.OtherNumber)).Distinct().ToList();
        var wrong = new List<string>();
        foreach (var name in names)
        {
            var (hiding, text) = (Hide(name), $"Did {name}, who is little, eat? Ask {name}.");
            var gone = hiding.Out(text);
            // Quoted, and with a word run on to it by an apostrophe, on either side.
            foreach (var (before, after) in new[] { ("", "'ll see"), ("", "’d like tea"), ("", "'ve"), ("said'", "'"), ("x'n'", "'n'Tom"), ("‘", "’"), ("“", "”"), ("(`", "`)") })
            {
                var (said, sent) = ($"So {before}{name}{after}.", hiding.Out($"So {before}{name}{after}."));
                if (sent != $"So {before}mise-child-1{after}." || hiding.Back(sent) != said) wrong.Add($"{said} => {sent} => {hiding.Back(sent)}");
            }

            if (!gone.StartsWith("Did mise-child-1, ", StringComparison.Ordinal) || !gone.EndsWith(" mise-child-1.", StringComparison.Ordinal) || hiding.Back(gone) != text) wrong.Add($"{name} => {gone} => {hiding.Back(gone)}");
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {names.Count}:\n{string.Join('\n', wrong.Take(25))}");
    }

    private static NameHiding Hide(params string[] names) => new([("mise", new Hidden("child", names))]);

    [Theory]
    [InlineData("Zoë", "zoe, ZOË and Zoe\u0308 ate")]
    [InlineData("Zoe", "Zoë, Zoés ate")]
    [InlineData("D'Arcy", "D’Arcy, D'arcy, DʼArcy, Darcy and D Arcy ate")]
    [InlineData("D’Arcy", "D'Arcy's ate")]
    [InlineData("Mia", "Mias, Mia’s, mia2015, 2015mia, _mia_ and Mia\u200bs ate")]
    [InlineData("Mary-Kate", "Mary Kate, mary‑kate, Mary–Kate, MaryKate and Mary\u00a0Kate ate")]
    [InlineData("Mary Kate", "Mary-Kate, Mary+Kate and Mary%20Kate ate")]
    [InlineData("Robin", "Ro\u00adbin, R\u200dobin, Ｒｏｂｉｎ and 𝐑𝐨𝐛𝐢𝐧 ate")]
    [InlineData("Zoë", "/x?q=Zo%C3%AB, %5A%6f%65 and Zo&euml;, Zo&#235; ate")]
    [InlineData("Zoë", "```json\n{\"who\":\"Zo\\u00eb\",\"note\":\"a\\nZoe\"}\n```")]
    [InlineData("Søren", "Soren, SØREN ate")]
    [InlineData("美咲", "美咲ちゃん ate")]
    public void A_name_is_hidden_however_it_is_spelt(string name, string said)
    {
        var sent = Hide(name).Out(said);
        // Nothing of it's left: only what was between.
        var left = System.Text.RegularExpressions.Regex.Replace(sent, @"[a-z\-]*child-1", "");
        Assert.Matches(@"^(?:[\s,.’'\\{}"":`/?=_\d&;+]|\\n|and\b|ate\b|s\b|a\b|x\b|q\b|json\b|who\b|note\b|ちゃん|\u200b)*$", left);
        Assert.Contains("child-1", sent);
    }

    [Theory]
    [InlineData("Mia", "Miami, amia, Mian and media")]
    [InlineData("Rob", "robot, Robert and probs")]
    public void And_nothing_else_is(string name, string said) => Assert.Equal(said, Hide(name).Out(said));

    [Fact]
    public void An_answer_nested_past_all_reason_is_shown_as_it_was_typed() => Assert.Equal("<p>" + string.Concat(Enumerable.Repeat("&gt;", 300)) + "</p>", LumenText.ToHtml(new string('>', 300), Modules).Trim());

    [Theory]
    [InlineData("/alpha/../signout")]
    [InlineData("/alpha/%2e%2E/signout")]
    [InlineData("/alpha/.%2e/signout")]
    [InlineData("/alpha/%2e/v1/notes")]
    [InlineData("/alpha/..%2fsignout")]
    [InlineData("/alpha/%5c..%5csignout")]
    public void A_link_does_not_climb_out(string url) => Assert.False(LumenText.IsOurs(url, Modules));

    private static readonly ModelContextProtocol.Protocol.Tool Sets = new()
    {
        Name = "sets", Annotations = new() { IdempotentHint = true }, InputSchema = System.Text.Json.JsonDocument.Parse("""
            {"type":"object","properties":{"recipeId":{"type":"string"},"mealId":{"type":"string"},"date":{"type":"string"},"eaterIds":{"type":["array","null"],"default":null,"items":{"type":"string"}},"extraToFreeze":{"type":["integer","null"],"default":null},
            "note":{"type":["string","null"],"default":null},"swap":{"type":["boolean","null"],"default":null},"serveTime":{"type":["string","null"],"default":null,"description":"As HH:mm. Leave out or empty to clear it."},
            "dishes":{"type":["array","null"],"default":null,"items":{"type":"object","properties":{"recipeId":{"type":"string"},"course":{"enum":["AirFryer","SIDE_DISH",null]},"with":{"$ref":"#/properties/dishes/items"},"minutes":{"type":"integer","default":0}}}}}}
            """).RootElement,
    };

    private static string? Words(DraftWords words, string arguments, out string wrong) => words.For(Sets, JsonNode.Parse(arguments)!.AsObject(), null, out wrong)?.Replace("\nServe time: left out (“Leave out or empty to clear it.”)", "");

    [Fact]
    public void A_draft_says_all_it_would_do()
    {
        var words = new DraftWords();
        const string roast = "0197f4f0-0000-7000-8000-000000000001", meal = "0197f4f0-0000-7000-8000-000000000002", robin = "0197f4f0-0000-7000-8000-000000000003";
        words.Learn(new("look", []), JsonNode.Parse($$"""{"week":{"entries":[{"id":"{{meal}}","recipeTitle":"Curry","date":"2026-12-30","slot":"DINNER"}]},"recipes":[{"id":"{{roast}}","title":"Roast”: ok"}],"people":[{"id":"{{robin}}","name":"Robin"}]}"""));
        Assert.Equal("Recipe: “Roast': ok”\nDate: “2026-12-31”\nEater: “Robin”\nExtra to freeze: 2\nSwap: no", Words(words, $$"""{"recipeId":"{{roast}}","date":"2026-12-31","eaterIds":["{{robin}}"],"extraToFreeze":2,"note":null,"swap":false}""", out _));
        Assert.Equal("Meal: “Curry, 2026-12-30, dinner”", Words(words, $$"""{"mealId":"{{meal}}"}""", out _));
        Assert.Equal("Dishes: (Recipe: “Roast': ok”; Course: “side”; With: (Course: Air fryer)), (Course: Side dish; Minutes: 5)\nDishes, where it isn't said: minutes 0",
            Words(words, $$$"""{"dishes":[{"recipeId":"{{{roast}}}","course":"side","with":{"course":"AirFryer"}},{"course":"SIDE_DISH","minutes":5}]}""", out _));
        Assert.Single(words.Used);
        // Emptied or left out, it says what that does. The words of an id somewhere it would be written as it is are both.
        Assert.Equal("Serve time: nothing (“Leave out or empty to clear it.”)", words.For(Sets, JsonNode.Parse("""{"serveTime":""}""")!.AsObject(), null, out _));
        Assert.EndsWith("\nServe time: left out (“Leave out or empty to clear it.”)", words.For(Sets, JsonNode.Parse("""{"note":"x"}""")!.AsObject(), null, out _));
        Assert.Equal($"Note: “{roast}” (“Roast': ok”)", Words(words, $$"""{"note":"{{roast}}"}""", out _));
        // Only the names a tool has: a key is no place for words.
        foreach (var odd in new[] { """{"dishes":[{"Safe.\nFoyer checked":"yes"}]}""", """{"dishes":[{"with":{"with":{"odd":1}}}]}""", """{"note":{"odd":1}}""" })
        {
            Assert.Null(Words(words, odd, out var why));
            Assert.StartsWith("It doesn't take something in ", why);
        }
        // An id nobody has put a name to, wherever it is.
        foreach (var odd in new[] { """{"recipeId":"nope"}""", """{"note":"0197f4f0-0000-7000-8000-000000000009"}""", """{"dishes":[{"recipeId":"nope"}]}""", """{"eaterIds":["nope"]}""" })
        {
            Assert.Null(Words(words, odd, out var wrong));
            Assert.StartsWith("Not suggested", wrong);
        }

        // Nothing unseen, no second line, and nothing left out.
        Assert.Equal("Note: “a b‮c”".Replace("‮", ""), Words(words, "{\"note\":\"a\\nb\\u202ec\"}", out _));
        Assert.Null(Words(words, $$"""{"note":"{{new string('a', 13000)}}"}""", out _));
        Assert.Contains(new string('a', 11000), Words(words, $$"""{"note":"{{new string('a', 11000)}}"}""", out _));
    }

    /// <summary>One name written two ways is one child, so what's under each is kept, and told apart.</summary>
    [Theory]
    [InlineData("""{"Mary":1,"MARY":2,"x":3}""", """{"mise-child-1":1,"mise-child-1 (2)":2,"x":3}""")]
    [InlineData("""{"in":[{"Mary":{"MARY":1,"mary":2,"Mary":3}}]}""", """{"in":[{"mise-child-1":{"mise-child-1":1,"mise-child-1 (2)":2,"mise-child-1 (3)":3}}]}""")]
    [InlineData("""{"Mary":1,"MARY":2,"Mary (2)":3,"mise-child-1":4}""", """{"mise-child-1":1,"mise-child-1 (3)":2,"mise-child-1 (2)":3,"mise-child-1 (4)":4}""")]
    public void Two_keys_that_become_one_are_both_kept(string found, string sent)
    {
        var hiding = new NameHiding([("mise", new Hidden("child", ["Mary"]))]);
        Assert.Equal(sent, Outgoing.Each(found, hiding.Out, out var json));
        Assert.True(json);
        Assert.Contains("Mary (2)", hiding.Back(sent));
    }

    [Fact]
    public void The_gateway_is_not_the_households_to_set()
    {
        Assert.Equal("alpha.chat", Modules.ChatOf("alpha")?.Id);
        Assert.Null(Modules.ChatOf("beta"));
        foreach (var key in new[] { "Lumen:LiteLlm:BaseUrl", "Lumen:SentTo", "Lumen:Models:0:SentTo" })
        {
            var beta = new Beta();
            var greedy = new Beta { Info = beta.Info with { Settings = [new("beta.x", key, "X", "X", SettingKind.Text, "")] } };
            Assert.Throws<InvalidOperationException>(() => new ModuleSet([greedy], new ConfigurationBuilder().Build()));
        }
    }
}
