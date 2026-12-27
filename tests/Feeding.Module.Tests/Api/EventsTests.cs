using System.Net;
using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

public class EventsTests(Containers containers)
{
    [Fact]
    public async Task Recorded_once_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new Event { Time = Rest.Ago(2), Category = EventCategory.Health, Title = "First tooth", Notes = "Lower left", ClientId = Rest.NewId() };
        var made = await api.PostAsync<Event>("events", sent);
        Assert.Equal(made.Id, (await api.PostAsync<Event>("events", sent)).Id);
        Assert.Equal(made, Assert.Single((await api.GetAsync<ListEventsResponse>("events")).Events));
        var stale = made.Clone();
        (made.Category, made.Title) = (EventCategory.Milestone, "First two teeth");
        var changed = await api.PutAsync<Event>($"events/{made.Id}", made);
        Assert.Equal((EventCategory.Milestone, "First two teeth", "Lower left"), (changed.Category, changed.Title, changed.Notes));
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"events/{made.Id}", stale));
        await api.SendAsync<DeleteEventResponse>(HttpMethod.Delete, $"events/{made.Id}");
        Assert.Empty((await api.GetAsync<ListEventsResponse>("events")).Events);
        Assert.Equal(made.Id, (await api.PostAsync<Event>($"events/{made.Id}:restore")).Id);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["category", "title"], (await api.RefusedAsync(HttpMethod.Post, "events", new Event { Title = " " })).Keys.Order());
        Assert.Equal(["title"], (await api.RefusedAsync(HttpMethod.Post, "events", new Event { Category = EventCategory.Other, Title = new('x', 161) })).Keys);
    }
}
