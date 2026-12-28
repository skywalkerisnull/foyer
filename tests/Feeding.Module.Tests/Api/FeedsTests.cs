using System.Net;
using Feeding.Contracts.V1;
using Npgsql;

namespace Feeding.Module.Tests.Api;

public class FeedsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SqlAsync(FeedingApp app, string sql)
    {
        await using var data = NpgsqlDataSource.Create(app.Tables);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_feed_comes_back_as_it_was_sent()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new Feed { Time = Rest.Ago(3), Breast = true, BreastMinutes = 15, Attachment = "A", Ebm = true, EbmMl = 60, Formula = true, FormulaMl = 110, VitaminD = true, Notes = "Settled", ClientId = Rest.NewId() };
        var made = await api.PostAsync<Feed>("feeds", sent);
        Assert.True(made.Id > 0);
        Assert.NotNull(made.UpdateTime);
        Assert.Equal(made, await api.GetAsync<Feed>($"feeds/{made.Id}"));
        Assert.Equal(made, Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds));
        (made.Id, made.UpdateTime) = (0, null);
        Assert.Equal(sent, made);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Contains("breast", await api.RefusedAsync(HttpMethod.Post, "feeds", new Feed()));
        var wrong = await api.RefusedAsync(HttpMethod.Post, "feeds", new Feed { Time = Rest.Ago(-1), Ebm = true, EbmMl = 0, FormulaMl = 50, Attachment = "Z", BreastMinutes = 5, ClientId = "x" });
        Assert.Equal(["attachment", "breast_minutes", "client_id", "ebm_ml", "formula_ml", "time"], wrong.Keys.Order());
    }

    [Fact]
    public async Task Sent_twice_its_one_feed_even_after_a_restart()
    {
        var feed = new Feed { Time = Rest.Ago(1), Formula = true, FormulaMl = 90, ClientId = Rest.NewId() };
        string database;
        int first;
        await using (var app = await FeedingApp.StartAsync(containers))
        {
            database = app.Database;
            using var api = await app.ApiAsync();
            // Twice at once, as a double tap is.
            var both = await Task.WhenAll(api.PostAsync<Feed>("feeds", feed), api.PostAsync<Feed>("feeds", feed));
            Assert.Equal(both[0], both[1]);
            first = both[0].Id;
        }

        await using var again = await FeedingApp.StartAsync(containers, database);
        using var later = await again.ApiAsync();
        Assert.Equal(first, (await later.PostAsync<Feed>("feeds", feed)).Id);
        Assert.Single((await later.GetAsync<ListFeedsResponse>("feeds")).Feeds);
    }

    [Fact]
    public async Task A_change_made_on_an_old_copy_is_refused()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var read = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90 });
        var one = read.Clone();
        one.FormulaMl = 100;
        var other = read.Clone();
        other.Notes = "Sleepy";
        // Both at once: exactly one wins, and the other is told.
        var answers = await Task.WhenAll(api.StatusAsync(HttpMethod.Put, $"feeds/{read.Id}", one), api.StatusAsync(HttpMethod.Put, $"feeds/{read.Id}", other));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Order());
        var now = await api.GetAsync<Feed>($"feeds/{read.Id}");
        now.Notes = "Both seen";
        Assert.Equal("Both seen", (await api.PutAsync<Feed>($"feeds/{read.Id}", now)).Notes);
        now.UpdateTime = null;
        Assert.Contains("update_time", await api.RefusedAsync(HttpMethod.Put, $"feeds/{read.Id}", now));
    }

    [Fact]
    public async Task Deleted_then_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{feed.Id}");
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"feeds/{feed.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Put, $"feeds/{feed.Id}", feed));
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds?latest=1")).Feeds);
        Assert.True(Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?show_deleted=true")).Feeds).Deleted);
        Assert.False((await api.PostAsync<Feed>($"feeds/{feed.Id}:restore")).Deleted);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Delete, "feeds/999"));
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Post, "feeds/999:restore"));
    }

    [Fact]
    public async Task Older_amounts_are_never_lost()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await SqlAsync(app, """
            INSERT INTO "FeedingEntries" ("BabyId","DateTime","IsBF","IsEBM","IsIF","AmountEBM","AmountFormula","VitaminDAdministered","CreatedAt","IsDeleted")
            VALUES (1,now(),false,true,true,' 90.0','about 60',false,now(),false)
            """);
        var feed = Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        Assert.Equal((90, "", false, "about 60"), (feed.EbmMl, feed.EbmNote, feed.HasFormulaMl, feed.FormulaNote));
        feed.Notes = "Changed";
        feed = await api.PutAsync<Feed>($"feeds/{feed.Id}", feed);
        Assert.Equal("about 60", feed.FormulaNote);
        feed.FormulaMl = 60;
        feed = await api.PutAsync<Feed>($"feeds/{feed.Id}", feed);
        Assert.Equal((60, ""), (feed.FormulaMl, feed.FormulaNote));
    }

    [Fact]
    public async Task A_nappy_on_the_same_entry_is_said_and_left_alone()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await SqlAsync(app, """
            INSERT INTO "FeedingEntries" ("BabyId","DateTime","IsBF","IsEBM","IsIF","WetNappies","VitaminDAdministered","CreatedAt","IsDeleted")
            VALUES (1,now(),true,false,false,'L',false,now(),false)
            """);
        var feed = Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        Assert.True(feed.WithNappy);
        feed.BreastMinutes = 9;
        await api.PutAsync<Feed>($"feeds/{feed.Id}", feed);
        var nappy = Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies);
        Assert.Equal((feed.Id, NappySize.Large, true), (nappy.Id, nappy.Wet, nappy.WithFeed));
    }

    [Fact]
    public async Task A_feed_now_ends_a_sleep_and_one_from_earlier_doesnt()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(2) });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1) });
        Assert.Null((await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime);
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        Assert.NotNull((await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime);
    }

    /// <summary>The last feed is over every page, so it's asked for by itself.</summary>
    [Fact]
    public async Task The_latest_are_found_however_long_ago_they_were()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        foreach (var (hours, ml) in ((int, int)[])[(24 * 200, 60), (24 * 100, 70), (24 * 150, 80)])
            await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = ml, Time = Rest.Ago(hours) });
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        Assert.Equal([70], (await api.GetAsync<ListFeedsResponse>("feeds?latest=1")).Feeds.Select(f => f.FormulaMl));
        Assert.Equal([70, 80], (await api.GetAsync<ListFeedsResponse>("feeds?latest=2")).Feeds.Select(f => f.FormulaMl));
        using var wrong = await api.GetAsync("/feeding/v1/feeds?latest=-1", TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, wrong.StatusCode);
    }
}
