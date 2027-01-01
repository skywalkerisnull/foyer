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

    [Fact]
    [Setting("tablinum.visit_notice")]
    [Setting("tablinum.visit_notice_at")]
    public async Task A_booked_visit_is_said_when_the_home_chose()
    {
        await using var foyer = await WithAsync(false, "VisitNotice=3", "VisitNoticeAt=08:30");
        using var adult = await foyer.ApiAsync("parent");
        await adult.MeAsync();
        await FoyerTests.SignUpAsync(adult);
        await adult.PostItAsync("jobs", new { name = "Pest control", schedule = new { once = new { } }, booking = new { on = House.In(5), from = "09:00" } });
        var at = new DateTimeOffset(House.Today.AddDays(2).ToDateTime(new TimeOnly(8, 30)), TimeSpan.FromHours(10)).ToUniversalTime();
        Assert.Equal(0, await FoyerTests.RoundAsync(foyer, at.AddMinutes(-1)));
        Assert.Equal(1, await FoyerTests.RoundAsync(foyer, at));
    }

    [Fact]
    [Setting("tablinum.spare_battery")]
    [Setting("tablinum.done_shows")]
    public async Task No_spare_battery_and_less_of_what_was_done()
    {
        foreach (var off in new[] { false, true })
        {
            await using var foyer = await WithAsync(false, off ? ["SpareBattery=false", "DoneShows=2"] : []);
            using var adult = await foyer.ApiAsync("parent");
            var thing = await adult.ThingAsync("Sensors");
            await adult.PostItAsync($"things/{thing}/rooms", new { names = new[] { "Study", "Hallway" }, batteryName = "AAA battery", batteryCount = 2 });
            Assert.Equal(off ? [] : ["2"], (await adult.GetItAsync("overview")).All("toBuy").Select(b => b.Say("shortBy")));
            for (var i = 0; i < 7; i++) await adult.PostItAsync("work", new { what = $"Wiped {i}", doneOn = House.In(-i) });
            using var alex = await foyer.SignInAsync("alex");
            Assert.Equal(off ? 2 : 5, (await alex.GetStringAsync("/tablinum/upkeep", Ct)).Split("<strong>Wiped ").Length - 1);
            Assert.Equal(7, (await alex.GetStringAsync("/tablinum/upkeep/done", Ct)).Split("<strong>Wiped ").Length - 1);
        }
    }
}
