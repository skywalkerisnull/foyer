using System.Xml.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Potager.Contracts.Garden.V1;
using Potager.Rules;
using Potager.Web.Parts;

namespace Potager.UnitTests;

/// <summary>What the server draws, before any script. The garden is invented.</summary>
public sealed class MapDrawingTests
{
    private static Task<XElement> DrawAsync(bool edit, string? chosen, params Bed[] beds) => DrawAsync(edit, chosen, false, beds);

    private static async Task<XElement> DrawAsync(bool edit, string? chosen, bool mayPlant, Bed[] beds, Bed? adding = null, Dictionary<string, object?>? also = null)
    {
        await using var services = new ServiceCollection().AddSingleton<ISettings>(new Chosen()).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<GardenMap>(ParameterView.FromDictionary(new Dictionary<string, object?>(also ?? [])
        {
            [nameof(GardenMap.Area)] = new Area { Id = "a", Name = "Patio", WidthCm = 900, LengthCm = 700, NorthDeg = 90 }, [nameof(GardenMap.Beds)] = beds, [nameof(GardenMap.Edit)] = edit, [nameof(GardenMap.Chosen)] = chosen, [nameof(GardenMap.MayPlant)] = mayPlant, [nameof(GardenMap.New)] = adding,
        }))).ToHtmlString());
        return XElement.Parse(html.Replace(" hidden", " hidden=\"\"", StringComparison.Ordinal).Replace(" data-drawn", " data-drawn=\"\"", StringComparison.Ordinal));
    }

    private static bool Names(XElement e) => ((string?)e.Attribute("class"))?.StartsWith("names", StringComparison.Ordinal) == true;

    private static Bed Bed(string id, BedKind kind, params Mark[] marks) => new()
    {
        Id = id, Name = "Bed " + id, Kind = kind, Shape = kind == BedKind.Tree ? BedShape.Round : BedShape.Rectangle, WidthCm = 200, LengthCm = kind == BedKind.Tree ? 200 : 100, Placement = new() { XCm = 300, YCm = 200, TurnDeg = 45 },
        Growing = { new Growing { PlantName = "Basil" } }, Marks = { marks },
    };

    [Fact]
    public async Task Every_bed_is_drawn_to_scale_with_its_name_and_marks()
    {
        var map = await DrawAsync(false, null, Bed("1", BedKind.Raised, Mark.NeedsWater, Mark.Ready), Bed("2", BedKind.Tree));
        XElement[] beds = [.. map.Descendants("g").Where(a => ((string?)a.Attribute("class"))?.StartsWith("b ", StringComparison.Ordinal) == true)];
        Assert.Equal(["b raised", "b tree"], beds.Select(b => ((string)b.Attribute("class")!).Trim()));
        Assert.Equal("translate(300 200) rotate(45)", (string)beds[0].Descendants("g").First(g => (string?)g.Attribute("class") == "body").Attribute("transform")!);
        // Its number is there for when the name doesn't fit.
        Assert.Equal(["Bed 1", "Basil", "1"], map.Descendants("g").First(Names).Descendants("text").Select(t => t.Value));
        Assert.Equal(["#i-drop", "#i-check"], map.Descendants("g").First(Names).Descendants("use").Select(u => (string)u.Attribute("href")!));
        Assert.Equal(("0", "100"), ((string)beds[0].Descendants("rect").Single().Attribute("rx")!, (string)beds[1].Descendants("rect").Single().Attribute("rx")!));
        Assert.DoesNotContain(map.Descendants(), e => e.Attribute("data-grip") is not null);
    }

    [Fact]
    public async Task The_compass_has_its_n_at_the_arrows_head()
    {
        var turned = (await DrawAsync(false, null, Bed("1", BedKind.Bed))).Descendants("span").Single(s => (string?)s.Attribute("class") == "north").Descendants("g").First();
        // Up is less: the letter is past the point, on its far side from the tail.
        Assert.Equal(("M0 -6L6 7H-6z", "translate(0 -13) rotate(90)"), ((string)turned.Elements("path").First().Attribute("d")!, (string)turned.Element("g")!.Attribute("transform")!));
    }

    /// <summary>A fence across a bed, or a shadow over one, never hides which bed it is.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Names_and_marks_are_over_what_stands_across_a_bed(bool edit, bool drawing)
    {
        var map = await DrawAsync(edit, null, false, [Bed("1", BedKind.Raised, Mark.NeedsWater)], also: new()
        {
            [nameof(GardenMap.Supports)] = new[] { new Support { Id = "fence", AreaId = "a", X1Cm = 200, Y1Cm = 200, X2Cm = 400, Y2Cm = 200 } },
            [nameof(GardenMap.Shadows)] = edit || drawing ? [] : new[] { new SupportShadow { SupportId = "fence", DownCm = 100 } },
            [nameof(GardenMap.Draw)] = drawing ? new Line(200, 200, 400, 200) : null,
        });
        XElement[] all = [.. map.Descendants()];
        int At(Func<XElement, bool> which) => Array.FindLastIndex(all, e => which(e));
        var names = all.Single(Names);
        // Once, and really there: a copy made with "use" isn't styled by the map's rules.
        Assert.Equal((1, edit || drawing ? 0 : 1), (map.Descendants("text").Count(t => t.Value == "Bed 1"), names.Descendants("use").Count()));
        Assert.DoesNotContain(map.Descendants("use"), u => !((string)u.Attribute("href")!).StartsWith("#i-", StringComparison.Ordinal));
        Assert.True(At(Names) > At(e => ((string?)e.Attribute("class"))?.StartsWith("support", StringComparison.Ordinal) == true || e.Name == "polygon"));
    }

    [Fact]
    public async Task What_is_planted_is_drawn_in_its_place_and_goes_to_itself()
    {
        var bed = Bed("1", BedKind.Bed);
        bed.Growing[0].PlantingId = "basil";
        bed.Growing[0].Patch = new() { XCm = 100, YCm = 0, WidthCm = 100, LengthCm = 100 };
        bed.Placement.TurnDeg = 90;
        string[] Links(XElement map) => [.. map.Descendants("g").Where(g => Names(g) || ((string?)g.Attribute("class"))?.StartsWith("b ", StringComparison.Ordinal) == true).SelectMany(g => g.Descendants("a")).Select(a => (string)a.Attribute("href")!)];

        var map = await DrawAsync(false, null, mayPlant: true, [bed]);
        Assert.Equal(["/potager/plantings/new?bed=1", "/potager/plantings/basil", "/potager/beds/1"], Links(map));
        var plots = map.Descendants("g").Single(g => (string?)g.Attribute("class") == "plots");
        Assert.Equal(("translate(-100 -50)", "100", "0"), ((string)plots.Attribute("transform")!, (string)plots.Descendants("rect").Single().Attribute("x")!, (string)plots.Descendants("rect").Single().Attribute("y")!));
        // A quarter turn clockwise: its right half is the lower half on the map.
        Assert.Contains("translate(300px,250px)", (string)map.Descendants("g").Single(g => (string?)g.Attribute("class") == "at of").Attribute("style")!, StringComparison.Ordinal);

        // Someone who may not plant is offered nothing of the kind, and nothing's a link of its own while the garden's being changed.
        Assert.Equal(["/potager/beds/1", "/potager/plantings/basil", "/potager/beds/1"], Links(await DrawAsync(false, null, bed)));
        Assert.DoesNotContain((await DrawAsync(true, "1", bed)).Descendants("a"), a => ((string)a.Attribute("href")!).Contains("/plantings/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_pot_with_one_thing_in_it_is_that_thing()
    {
        var pot = Bed("1", BedKind.Pot);
        (pot.Shape, pot.LengthCm, pot.Growing[0].PlantingId) = (BedShape.Round, 200, "basil");
        async Task<string> GroundAsync() => (string)(await DrawAsync(false, null, mayPlant: true, [pot])).Descendants("g").First(g => (string?)g.Attribute("class") == "body").Element("a")!.Attribute("href")!;
        Assert.Equal("/potager/plantings/basil", await GroundAsync());
        pot.Growing.Clear();
        Assert.Equal("/potager/plantings/new?bed=1", await GroundAsync());
    }

    [Fact]
    public async Task Only_what_is_chosen_can_be_held()
    {
        Assert.DoesNotContain((await DrawAsync(true, null, Bed("1", BedKind.Bed))).Descendants(), e => e.Attribute("data-grip") is not null);
        var map = await DrawAsync(true, "1", Bed("1", BedKind.Bed), Bed("2", BedKind.Pot));
        Assert.Equal(["turn", "size"], map.Descendants().Select(e => (string?)e.Attribute("data-grip")).OfType<string>());
        Assert.Equal("b soil chosen", (string)Assert.Single(map.Descendants("a"), a => a.Attribute("aria-current") is not null).Attribute("class")!);
    }

    [Fact]
    public async Task A_new_one_is_drawn_turned_and_held_once_its_size_is_known()
    {
        async Task<XElement[]> NewAsync(Bed bed) => [.. (await DrawAsync(true, null, false, [Bed("1", BedKind.Bed)], bed)).Descendants("g").Where(g => (string?)g.Attribute("class") is "ghost chosen" or "hold" or "hold round")];
        var box = Bed("", BedKind.Raised);
        var drawn = await NewAsync(box);
        Assert.Equal(["ghost chosen", "hold"], drawn.Select(g => (string)g.Attribute("class")!));
        Assert.Equal("translate(300 200) rotate(45)", (string)drawn[1].Attribute("transform")!);
        Assert.All(drawn, g => Assert.Null(g.Attribute("hidden")));
        (box.WidthCm, box.LengthCm) = (0, 0);
        Assert.All(await NewAsync(box), g => Assert.NotNull(g.Attribute("hidden")));
        Assert.Equal("hold round", (string)(await NewAsync(Bed("", BedKind.Tree)))[1].Attribute("class")!);
    }
}
