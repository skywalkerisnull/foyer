using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

public class NappiesTests(Containers containers)
{
    [Fact]
    public async Task Recorded_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new Nappy { Time = Rest.Ago(2), Wet = NappySize.Small, Dirty = NappySize.Large, Bowels = Bowels.Dry, Colour = NappyColour.GreenishBrown, Notes = "Mucusy", ClientId = Rest.NewId() };
        var made = await api.PostAsync<Nappy>("nappies", sent);
        Assert.Equal(made.Id, (await api.PostAsync<Nappy>("nappies", sent)).Id);
        Assert.Equal(made, Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies));
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        var stale = made.Clone();
        (made.Dirty, made.Bowels, made.Colour) = (NappySize.Unspecified, Bowels.Unspecified, NappyColour.Unspecified);
        var changed = await api.PutAsync<Nappy>($"nappies/{made.Id}", made);
        Assert.Equal((NappySize.Small, NappySize.Unspecified, NappyColour.Unspecified), (changed.Wet, changed.Dirty, changed.Colour));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"nappies/{made.Id}", stale));
        await api.SendAsync<DeleteNappyResponse>(HttpMethod.Delete, $"nappies/{made.Id}");
        Assert.Empty((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies);
        Assert.Equal(made.Id, (await api.PostAsync<Nappy>($"nappies/{made.Id}:restore")).Id);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["wet"], (await api.RefusedAsync(HttpMethod.Post, "nappies", new Nappy())).Keys);
        Assert.Equal(["bowels", "colour"], (await api.RefusedAsync(HttpMethod.Post, "nappies", new Nappy { Wet = NappySize.Small, Bowels = Bowels.Wet, Colour = NappyColour.Pale })).Keys.Order());
    }
}
