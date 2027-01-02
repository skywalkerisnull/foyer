using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Data;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>Two containers of Foyer in front of one database: each request may go to the other one, and one may be gone half way (docs/design/homes-apart.md, step 13).</summary>
public class SeveralContainersTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<T> OfHomeAsync<T>(Arrangement foyer, Func<HomeDbContext, Task<T>> ask)
    {
        using var home = foyer.InItsHome();
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }

    private static async Task UntilAsync(Func<Task<bool>> so, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await so())
        {
            Assert.True(DateTime.UtcNow < until, "It didn't happen in time.");
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task A_proof_used_in_one_container_is_no_good_in_another()
    {
        await using var one = await Arrangement.StartAsync(services, split: false);
        await using var other = await one.BesideAsync();
        using var home = one.InItsHome();
        foreach (var of in new Func<Arrangement, Foyer.Host.Infrastructure.ProofOnce>[] { a => a.Front.Services.GetRequiredService<FrontProof>(), a => a.Front.Services.GetRequiredService<ModelProof>() })
        {
            var (here, there) = (of(one), of(other));
            var proof = here.Make("/a", [1]);
            Assert.False(await there.TakeAsync(proof, "/a", [2], Ct));
            Assert.True(await there.TakeAsync(proof, "/a", [1], Ct));
            Assert.False(await here.TakeAsync(proof, "/a", [1], Ct));
            // Both at once: one of them.
            proof = here.Make("/a", [1]);
            Assert.Single(await Task.WhenAll(here.TakeAsync(proof, "/a", [1], Ct), there.TakeAsync(proof, "/a", [1], Ct)), taken => taken);
        }

        // They don't pile up.
        Assert.Equal(4, await OfHomeAsync(one, db => db.UsedProofs.CountAsync(Ct)));
        await OfHomeAsync(one, db => db.UsedProofs.ExecuteUpdateAsync(p => p.SetProperty(x => x.Until, DateTimeOffset.UtcNow.AddMinutes(-6)), Ct));
        var last = one.Front.Services.GetRequiredService<FrontProof>();
        Assert.True(await last.TakeAsync(last.Make("/a", []), "/a", [], Ct));
        Assert.Equal(1, await OfHomeAsync(one, db => db.UsedProofs.CountAsync(Ct)));
    }

    private static async Task<JsonElement> TalkAsync(HttpClient api, string id) => await api.GetFromJsonAsync<JsonElement>("/v1/lumen/conversations/" + id, Ct);
    private static string StateOf(JsonElement talk) => talk.GetProperty("state").GetString()!["LUMEN_STATE_".Length..];
    private static Task<HttpResponseMessage> AgainAsync(HttpClient api, string id) => api.PostAsJsonAsync("/v1/lumen/questions", new { conversationId = id, again = true }, Ct);

    private static async Task<string> AskAsync(HttpClient api)
    {
        using var asked = await api.PostAsJsonAsync("/v1/lumen/questions", new { text = "What's for tea?", part = "alpha" }, Ct);
        Assert.True(asked.IsSuccessStatusCode, await asked.Content.ReadAsStringAsync(Ct));
        return (await asked.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("conversationId").GetString()!;
    }

    /// <summary>Lumen's answer is written by one container, and a page asks the other how far it is: the same words, one answer, and it can be stopped from there.</summary>
    [Fact]
    public async Task An_answer_written_in_one_is_followed_and_stopped_from_the_other()
    {
        await using var one = await Arrangement.StartAsync(services, split: false, null, Arrangement.WithLumen);
        await using var other = await one.BesideAsync();
        using var here = await one.ApiAsync("parent");
        using var there = await other.ApiAsync("parent");
        (await here.PostAsJsonAsync("/v1/model-parts/alpha:agree", new { sentTo = "Nobody Pty Ltd", agreed = true }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        var wait = new TaskCompletionSource();
        one.Gateway.Does = (_, _) => new("Pasta, as ever.", Until: wait.Task);
        var id = await AskAsync(here);
        await UntilAsync(async () => (await TalkAsync(there, id)).GetProperty("soFar").GetString() is { Length: > 0 });
        Assert.Equal("ANSWERING", StateOf(await TalkAsync(there, id)));
        using (var busy = await AgainAsync(there, id)) Assert.Equal(HttpStatusCode.BadRequest, busy.StatusCode);
        wait.SetResult();
        await UntilAsync(async () => StateOf(await TalkAsync(there, id)) == "ANSWERED");
        Assert.Equal("Pasta, as ever.", (await TalkAsync(there, id)).GetProperty("messages")[1].GetProperty("text").GetString());
        await UntilAsync(() => OfHomeAsync(one, async db => !await db.LumenAnswering.AnyAsync(Ct)));

        // Deleted in the other while it's written in this one: it's stopped, though the model never says another word.
        one.Gateway.Does = (_, _) => new("Pasta, as ever.", Until: new TaskCompletionSource().Task);
        id = await AskAsync(here);
        (await there.DeleteAsync("/v1/lumen/conversations/" + id, Ct)).EnsureSuccessStatusCode();
        var answers = one.Front.Services.GetRequiredService<Foyer.Host.Lumen.Answers>();
        using var home = one.InItsHome();
        await UntilAsync(async () => await answers.OfAsync(Guid.Parse(id), Ct) is null);
    }

    /// <summary>The container that was writing an answer dies. The question is there, and after a while it can be asked again, of whichever container is left.</summary>
    [Fact]
    public async Task An_answer_whose_container_died_can_be_asked_for_again()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, Arrangement.WithLumen);
        using var api = await foyer.ApiAsync("parent");
        (await api.PostAsJsonAsync("/v1/model-parts/alpha:agree", new { sentTo = "Nobody Pty Ltd", agreed = true }, Ct)).EnsureSuccessStatusCode();
        foyer.Gateway.Does = (_, _) => new(Down: true);
        var id = await AskAsync(api);
        await UntilAsync(async () => StateOf(await TalkAsync(api, id)) == "UNFINISHED");
        // As it leaves things: a row, and nobody who moves it on.
        foyer.Gateway.Does = (_, _) => new("Pasta.");
        await OfHomeAsync(foyer, db => db.InsertMissingAsync(new LumenAnsweringEntity { ConversationId = Guid.Parse(id), Holder = Guid.NewGuid(), Text = "Pas", SaidAt = DateTimeOffset.UtcNow.AddSeconds(-5) }, Ct));
        Assert.Equal(("ANSWERING", "Pas"), (StateOf(await TalkAsync(api, id)), (await TalkAsync(api, id)).GetProperty("soFar").GetString()));
        using (var busy = await AgainAsync(api, id)) Assert.Equal(HttpStatusCode.BadRequest, busy.StatusCode);
        await OfHomeAsync(foyer, db => db.LumenAnswering.ExecuteUpdateAsync(a => a.SetProperty(x => x.SaidAt, DateTimeOffset.UtcNow - Foyer.Host.Lumen.Answers.Gone), Ct));
        Assert.Equal("UNFINISHED", StateOf(await TalkAsync(api, id)));
        (await AgainAsync(api, id)).EnsureSuccessStatusCode();
        await UntilAsync(async () => StateOf(await TalkAsync(api, id)) == "ANSWERED");
    }

    private static Task<DateTimeOffset?> SeenAsync(Arrangement foyer) => OfHomeAsync(foyer, db => db.Parts.Where(p => p.Id == "alpha").Select(p => p.SeenAt).SingleAsync(Ct));

    /// <summary>One of two stops, as in every deploy, and the part is never taken for stopped: the other says at once that it's there.</summary>
    [Fact]
    public async Task A_part_goes_on_when_one_of_its_containers_stops()
    {
        // So seldom that nothing but hearing of it can be what does it.
        await using var one = await Arrangement.StartAsync(services, split: false, null, "--Home:PartsBeat=30", "--Home:PartsSilence=60");
        await UntilAsync(() => Task.FromResult(one.Front.Services.GetRequiredService<Foyer.Host.Remembering.MemorySignal>().IsListening));
        await using (await one.BesideAsync()) Assert.NotNull(await SeenAsync(one));
        await UntilAsync(async () => await SeenAsync(one) is not null, 3);
    }

    /// <summary>The newer of two dies without a word. The older takes the part over before anyone would think it had stopped.</summary>
    [Fact]
    public async Task A_part_goes_on_when_its_newest_container_dies()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Home:PartsBeat=2", "--Home:PartsSilence=8");
        // A store that says it's there once, and never again.
        using var home = foyer.InItsHome();
        var died = ActivatorUtilities.CreateInstance<PartsStore>(foyer.Front.Services);
        await died.BeatAsync(Ct);
        var (last, longest) = (await SeenAsync(foyer), TimeSpan.Zero);
        for (var until = DateTime.UtcNow.AddSeconds(12); DateTime.UtcNow < until; await Task.Delay(200, Ct))
        {
            var quiet = DateTimeOffset.UtcNow - (await SeenAsync(foyer))!.Value;
            if (quiet > longest) longest = quiet;
        }

        Assert.True(await SeenAsync(foyer) > last);
        Assert.True(longest < TimeSpan.FromSeconds(8), $"It said nothing for {longest}.");
    }
}
