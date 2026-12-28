using System.Xml.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Potager.Contracts.Garden.V1;
using Potager.Web.Parts;

namespace Potager.UnitTests;

/// <summary>What the server draws, before any script. The garden is invented.</summary>
public sealed class MapDrawingTests
{
    private static async Task<XElement> DrawAsync(bool edit, string? chosen, params Bed[] beds)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<GardenMap>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(GardenMap.Area)] = new Area { Id = "a", Name = "Patio", WidthCm = 900, LengthCm = 700, NorthDeg = 90 }, [nameof(GardenMap.Beds)] = beds, [nameof(GardenMap.Edit)] = edit, [nameof(GardenMap.Chosen)] = chosen,
        }))).ToHtmlString());
        return XElement.Parse(html.Replace(" hidden", " hidden=\"\"", StringComparison.Ordinal));
    }

    private static Bed Bed(string id, BedKind kind, params Mark[] marks) => new()
    {
        Id = id, Name = "Bed " + id, Kind = kind, Shape = kind == BedKind.Tree ? BedShape.Round : BedShape.Rectangle, WidthCm = 200, LengthCm = kind == BedKind.Tree ? 200 : 100, Placement = new() { XCm = 300, YCm = 200, TurnDeg = 45 },
        Growing = { new Growing { PlantName = "Basil" } }, Marks = { marks },
    };

    [Fact]
    public async Task Every_bed_is_drawn_to_scale_with_its_name_and_marks()
    {
        var map = await DrawAsync(false, null, Bed("1", BedKind.Raised, Mark.NeedsWater, Mark.Ready), Bed("2", BedKind.Tree));
        XElement[] beds = [.. map.Descendants("a").Where(a => ((string?)a.Attribute("class"))?.StartsWith("b ", StringComparison.Ordinal) == true)];
        Assert.Equal(["b raised", "b tree"], beds.Select(b => ((string)b.Attribute("class")!).Trim()));
        Assert.Equal("translate(300 200) rotate(45)", (string)beds[0].Descendants("g").First(g => (string?)g.Attribute("class") == "body").Attribute("transform")!);
        Assert.Equal(["Bed 1", "Basil"], beds[0].Descendants("text").Select(t => t.Value));
        Assert.Equal(["#i-drop", "#i-check"], beds[0].Descendants("use").Select(u => (string)u.Attribute("href")!));
        Assert.Equal(("0", "100"), ((string)beds[0].Descendants("rect").Single().Attribute("rx")!, (string)beds[1].Descendants("rect").Single().Attribute("rx")!));
        Assert.DoesNotContain(map.Descendants(), e => e.Attribute("data-grip") is not null);
    }

    [Fact]
    public async Task Only_what_is_chosen_can_be_held()
    {
        Assert.DoesNotContain((await DrawAsync(true, null, Bed("1", BedKind.Bed))).Descendants(), e => e.Attribute("data-grip") is not null);
        var map = await DrawAsync(true, "1", Bed("1", BedKind.Bed), Bed("2", BedKind.Pot));
        Assert.Equal(["turn", "size"], map.Descendants().Select(e => (string?)e.Attribute("data-grip")).OfType<string>());
        Assert.Equal("b soil chosen", (string)Assert.Single(map.Descendants("a"), a => a.Attribute("aria-current") is not null).Attribute("class")!);
    }
}
