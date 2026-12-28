using Foyer.Tests;

namespace Tablinum.IntegrationTests;

/// <summary>Tablinum heeds its settings (ADR-0019), said in the server's files here.</summary>
public class SettingsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<Arrangement> WithAsync(bool split, params string[] files) => Arrangement.StartAsync(services, split, ["tablinum"], () => [new TablinumModule()], null, [.. files.Select(f => "--Tablinum:" + f)]);

    [Theory]
    [Setting("tablinum.paper_size")]
    [Setting("tablinum.papers_each")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Papers_are_as_big_and_as_many_as_was_chosen(bool split)
    {
        await using var foyer = await WithAsync(split, "PaperSize=12582912", "PapersEach=10");
        using var adult = await foyer.ApiAsync("parent");
        var thing = await adult.ThingAsync();
        var big = new byte[12 * 1024 * 1024];
        House.Pdf.CopyTo(big, 0);
        await adult.PaperAsync(thing, content: big);
        var refused = await adult.PostItAsync($"things/{thing}/papers", new { kind = "PAPER_KIND_MANUAL", content = (byte[])[.. big, 0] }, 400);
        Assert.Equal("That file is bigger than 12 MB.", refused.Wrong("content"));
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("up to 12 MB", await alex.GetStringAsync($"/tablinum/things/{thing}", Ct));

        for (var i = 1; i < 10; i++) await adult.PaperAsync(thing, name: $"Paper {i}");
        Assert.Equal("This already has 10 papers. Remove one first.", (await adult.PostItAsync($"things/{thing}/papers", new { kind = "PAPER_KIND_MANUAL", content = House.Pdf }, 400)).Wrong("content"));
    }

    [Fact]
    [Setting("tablinum.warranty_notice")]
    [Setting("tablinum.buy_notice")]
    [Setting("tablinum.card_shows")]
    [Setting("tablinum.search_shows")]
    [Setting("tablinum.new_job_every")]
    [Setting("tablinum.work_page")]
    public async Task The_house_is_shown_as_the_home_chose()
    {
        await using var foyer = await WithAsync(false, "WarrantyNotice=60", "BuyNotice=30", "CardShows=1", "SearchShows=2", "NewJobEvery=6", "WorkPage=10");
        using var adult = await foyer.ApiAsync("parent");
        var thing = await adult.ThingAsync(warranty: House.In(50));
        var filter = (await adult.PostItAsync("consumables", new { name = "Filter" })).Id();
        await adult.JobAsync(thing, "Change it", 25, uses: [new { consumableId = filter, amount = 1 }]);
        for (var i = 0; i < 3; i++) await adult.JobAsync(thing, $"Wipe {i}");
        var now = await adult.GetItAsync("overview");
        Assert.Single(now.All("warrantiesEnding"));
        Assert.Single(now.All("toBuy"));

        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("and 2 more", await alex.GetStringAsync("/", Ct));
        var form = await alex.FormAsync($"/tablinum/upkeep/new?for={thing}", f => f.QuerySelector("[name='Form.Count']") is not null);
        Assert.Equal("6", form["Form.Count"]);

        var trade = (await adult.PostItAsync("trades", new { name = "Pip's" })).Id();
        for (var i = 0; i < 12; i++) await adult.PostItAsync("work", new { thingId = thing, what = $"Wiped {i}", doneOn = House.In(0), tradeId = trade });
        Assert.Equal(10, (await adult.GetItAsync("work")).All("work").Length);
        Assert.Equal(12, (await adult.GetItAsync("work?limit=200")).All("work").Length);
        // A page says how many it wants, so nothing is left off it unsaid.
        var theirs = await alex.GetStringAsync($"/tablinum/trades/{trade}", Ct);
        Assert.All(Enumerable.Range(0, 12), i => Assert.Contains($"Wiped {i}<", theirs));
        var found = await (await alex.SendFormAsync("/search", "/search", ("_handler", "search"), ("q", "wipe"))).Content.ReadAsStringAsync(Ct);
        Assert.Equal(2, found.Split("/tablinum/upkeep/").Length - 1);
    }
}
