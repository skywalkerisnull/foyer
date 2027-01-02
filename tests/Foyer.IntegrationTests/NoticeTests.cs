using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Data;
using Foyer.Host.Notifications;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>What a part tells people is on their list whether or not they have a phone, and the part hears what they did with it.</summary>
public sealed class NoticeTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);
    private static readonly Notice Dose = new("Amoxicillin is due", "5 mL at 2 pm.", "/alpha/plan", "dose-1", "dose:1", "2 pm");

    private Task<Arrangement> StartAsync(bool split, Delta.Board board, params string[] extra) => Arrangement.StartAsync(services, split, ["alpha", "delta"], () => [new Alpha(), new Delta(board)], null, extra);

    /// <summary>Signing in is what makes somebody one of the household, and only they are told. A token alone, or asking <c>/v1/me</c>, doesn't; this does.</summary>
    private static async Task ComeInAsync(HttpClient who) => await who.GetStringAsync("/v1/assistants", Ct);

    private static async Task<int> TellAsync(Arrangement foyer, Notice notice, string about, NotificationKind? kind = null)
    {
        await using var scope = foyer.Of("delta").Services.CreateAsyncScope();
        var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
        var told = 0;
        foreach (var to in await notifier.ListenersAsync("delta", kind ?? Delta.Due, Ct)) if (await notifier.SendOnceAsync("delta", kind ?? Delta.Due, to.Subject, about, DateTimeOffset.UtcNow.Date, notice, Ct)) told++;
        return told;
    }

    private static async Task WithdrawAsync(Arrangement foyer, string about, string? occasion = null)
    {
        await using var scope = foyer.Of("delta").Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<INotifier>().WithdrawAsync("delta", about, occasion, Ct);
    }

    private static async Task<(string Title, string Key)[]> ListAsync(HttpClient who, string list = "items") =>
        [.. (await who.GetFromJsonAsync<JsonElement>("/v1/attention", Ct)).GetProperty(list).EnumerateArray().Select(i => (i.GetProperty("title").GetString()!, i.GetProperty("key").GetString()!))];

    private static async Task<JsonElement> PostAsync(HttpClient who, string verb, object body)
    {
        using var answer = await who.PostAsJsonAsync("/v1/attention:" + verb, body, Ct);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
        return await answer.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<string> SqlAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
    }

    private static async Task<HeardBack[]> HeardAsync(Delta.Board board, int count, int seconds = 15)
    {
        for (var i = 0; i < seconds * 10 && board.Heard.Count < count; i++) await Task.Delay(100, Ct);
        Assert.Equal(count, board.Heard.Count);
        return [.. board.Heard];
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Told_its_on_the_list_with_no_phone_until_its_opened(bool split)
    {
        var board = new Delta.Board();
        await using var foyer = await StartAsync(split, board);
        using var alex = await foyer.ApiAsync("parent");
        using var sam = await foyer.ApiAsync("child");
        await ComeInAsync(alex);
        await ComeInAsync(sam);
        Assert.Equal(2, await TellAsync(foyer, Dose, "one"));
        Assert.Equal(0, await TellAsync(foyer, Dose, "one"));
        // What's only news goes to phones alone, and there are none.
        Assert.Equal(0, await TellAsync(foyer, Dose with { Title = "News" }, "news", Delta.News));

        var (title, key) = Assert.Single(await ListAsync(alex));
        Assert.Equal(Dose.Title, title);
        // Its words are in no table as they are.
        Assert.DoesNotContain("moxicillin", await SqlAsync(foyer, "SELECT string_agg(n::text, ' ') FROM home.notices n"), StringComparison.Ordinal);

        Assert.Equal("/alpha/plan", (await PostAsync(alex, "open", new { key })).GetProperty("path").GetString());
        Assert.Empty(await ListAsync(alex));
        Assert.Equal("", (await PostAsync(alex, "open", new { key })).TryGetProperty("path", out var path) ? path.GetString() : "");
        Assert.Single(await ListAsync(sam));
        var heard = Assert.Single(await HeardAsync(board, 1));
        Assert.Equal(("test-parent", Did.Opened, "due", "dose:1", "2 pm"), (heard.Subject, heard.What, heard.Kind, heard.About, heard.Occasion));

        // The next with its tag takes its place, as on a phone.
        await TellAsync(foyer, Dose with { Title = "Amoxicillin was due", Occasion = "6 pm" }, "two");
        Assert.Equal("Amoxicillin was due", Assert.Single(await ListAsync(sam)).Title);
        // Done by anyone, it's off everyone's list; another time of it isn't.
        await WithdrawAsync(foyer, "dose:1", "2 pm");
        Assert.Single(await ListAsync(sam));
        await WithdrawAsync(foyer, "dose:1");
        Assert.Empty(await ListAsync(sam));
        Assert.Empty(await ListAsync(alex));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task The_same_thing_is_there_once_and_the_part_hears_what_was_done(bool split)
    {
        var board = new Delta.Board { Waiting = [new("Amoxicillin, 5 mL", "Due at 2 pm", "/alpha/plan", "Give", "2 pm", "dose:1"), new("Fix the tap", "It drips", "/alpha/plan")] };
        await using var foyer = await StartAsync(split, board);
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        await TellAsync(foyer, Dose, "one");
        var all = await ListAsync(alex);
        Assert.Equal(["Amoxicillin, 5 mL", "Fix the tap"], all.Select(a => a.Title));

        // Cleared on its own, both are; and put back, both are.
        await PostAsync(alex, "clear", new { keys = new[] { all[0].Key } });
        Assert.Equal(["Fix the tap"], (await ListAsync(alex)).Select(a => a.Title));
        board.Waiting = [];
        Assert.Equal([Dose.Title], (await ListAsync(alex, "cleared")).Select(a => a.Title));
        await PostAsync(alex, "putBack", new { keys = new[] { all[0].Key } });
        Assert.Equal([Dose.Title], (await ListAsync(alex)).Select(a => a.Title));
        await PostAsync(alex, "clear", new { keys = all.Select(a => a.Key), all = true });
        // The tap has no name of the part's own, so nothing is said of it.
        Assert.Equal([Did.Cleared, Did.PutBack, Did.ClearedWithAll], (await HeardAsync(board, 3)).Select(h => h.What));
        Assert.All(board.Heard, h => Assert.Equal(("dose:1", "2 pm", "due"), (h.About, h.Occasion, h.Kind)));
        Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.heard_back"));
    }

    /// <summary>As when two containers run the part for a moment: each thing is told by one of them, and what was done to one thing in the order it was done.</summary>
    [Fact]
    public async Task Many_readers_tell_the_part_each_thing_once_and_in_order()
    {
        var board = new Delta.Board();
        await using var foyer = await StartAsync(split: false, board);
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        for (var i = 0; i < 6; i++) await TellAsync(foyer, Dose with { Tag = $"dose-{i}", About = $"dose:{i}" }, $"n{i}");
        var keys = (await ListAsync(alex)).Select(a => a.Key).ToArray();
        Assert.Equal(6, keys.Length);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var readers = Enumerable.Range(0, 4).Select(_ => ActivatorUtilities.CreateInstance<HeardBackReader>(foyer.Front.Services)).Select(r => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested) if (!await r.NextAsync("delta", Ct)) await Task.Delay(5, Ct);
        }, Ct)).ToList();
        foreach (var verb in new[] { "clear", "putBack", "clear", "putBack" }) await PostAsync(alex, verb, new { keys });
        await HeardAsync(board, 24);
        await Task.Delay(300, Ct);
        await stop.CancelAsync();
        await Task.WhenAll(readers);
        Assert.Equal(24, board.Heard.Count);
        Assert.All(board.Heard.GroupBy(h => h.About), of => Assert.Equal([Did.Cleared, Did.PutBack, Did.Cleared, Did.PutBack], of.Select(h => h.What)));
        Assert.All(board.Heard, h => Assert.Equal("due", h.Kind));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_that_fails_hears_it_later_and_in_order_and_the_press_is_done_at_once(bool split)
    {
        var board = new Delta.Board { Waiting = [new("Amoxicillin, 5 mL", "Due at 2 pm", "/alpha/plan", "Give", "2 pm", "dose:1")], Fails = 1 };
        await using var foyer = await StartAsync(split, board);
        using var alex = await foyer.ApiAsync("parent");
        var key = Assert.Single(await ListAsync(alex)).Key;
        await PostAsync(alex, "clear", new { keys = new[] { key } });
        await PostAsync(alex, "putBack", new { keys = new[] { key } });
        Assert.Single(await ListAsync(alex));
        Assert.Equal([Did.Cleared, Did.PutBack], (await HeardAsync(board, 2, 30)).Select(h => h.What));
    }

    [Theory, InlineData("01:00:00", false), InlineData("1.00:00:00", true)]
    [Setting("home.heard_back")]
    public async Task What_a_part_couldnt_hear_is_told_for_as_long_as_was_said(string said, bool heard)
    {
        var board = new Delta.Board { Waiting = [new("Amoxicillin, 5 mL", "Due at 2 pm", "/alpha/plan", "Give", "2 pm", "dose:1")], Fails = 1 };
        await using var foyer = await StartAsync(false, board, "--Home:HeardBack=" + said);
        using var alex = await foyer.ApiAsync("parent");
        await PostAsync(alex, "clear", new { keys = new[] { Assert.Single(await ListAsync(alex)).Key } });
        for (var i = 0; i < 100 && await SqlAsync(foyer, "SELECT count(*) FROM home.heard_back WHERE tries = 1") != "1"; i++) await Task.Delay(50, Ct);
        // It was two hours ago, and is due to be tried again.
        await SqlAsync(foyer, "UPDATE home.heard_back SET at = now() - interval '2 hours', next_at = now()");
        for (var i = 0; i < 200 && await SqlAsync(foyer, "SELECT count(*) FROM home.heard_back") != "0"; i++) await Task.Delay(100, Ct);
        Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.heard_back"));
        Assert.Equal(heard ? 1 : 0, board.Heard.Count);
    }

    [Fact]
    public async Task While_the_part_is_down_clearing_works_and_it_hears_when_its_back()
    {
        var board = new Delta.Board();
        await using var foyer = await StartAsync(true, board);
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        await TellAsync(foyer, Dose, "one");
        var key = Assert.Single(await ListAsync(alex)).Key;
        await foyer.StopOneAsync("delta");
        // What it told people is still theirs to clear.
        Assert.Equal(key, Assert.Single(await ListAsync(alex)).Key);
        await PostAsync(alex, "clear", new { keys = new[] { key } });
        Assert.Empty(await ListAsync(alex));
        Assert.Empty(board.Heard);
        await foyer.StartOneAsync("delta");
        Assert.Equal(Did.Cleared, Assert.Single(await HeardAsync(board, 1)).What);
    }

    [Fact]
    public async Task Without_the_keys_the_notice_goes_quietly_and_the_rest_is_whole()
    {
        var board = new Delta.Board { Waiting = [new("Fix the tap", "It drips", "/alpha/plan")] };
        await using var foyer = await StartAsync(false, board);
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        await TellAsync(foyer, Dose, "one");
        Assert.Equal(2, (await ListAsync(alex)).Length);
        await SqlAsync(foyer, "UPDATE home.notices SET words = 'CfDJ8' || md5(words)");
        Assert.Equal("Fix the tap", Assert.Single(await ListAsync(alex)).Title);
        Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.notices"));
    }

    [Fact]
    public async Task Closed_to_someone_the_part_says_nothing_more_to_them_and_nothing_is_kept()
    {
        var board = new Delta.Board();
        await using var foyer = await StartAsync(false, board);
        using var alex = await foyer.ApiAsync("parent");
        using var sam = await foyer.ApiAsync("child");
        await ComeInAsync(alex);
        await ComeInAsync(sam);
        await TellAsync(foyer, Dose, "one");
        Assert.Single(await ListAsync(sam));
        (await alex.PutAsJsonAsync("/v1/parts/delta", new { adultsOnly = true }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Empty(await ListAsync(sam));
        Assert.Equal("1", await SqlAsync(foyer, "SELECT count(*) FROM home.notices"));
        Assert.Equal(1, await TellAsync(foyer, Dose with { Occasion = "6 pm" }, "two"));
        Assert.Empty(await ListAsync(sam));
        // Nor is the part told of them.
        await PostAsync(sam, "clear", new { keys = new[] { Host.Home.AttentionKey.Of("delta", new("", "", "", Occasion: "2 pm", About: "dose:1")).ToString() } });
        for (var i = 0; i < 100 && await SqlAsync(foyer, "SELECT count(*) FROM home.heard_back") != "0"; i++) await Task.Delay(100, Ct);
        Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.heard_back"));
        Assert.Empty(board.Heard);
    }

    [Fact]
    public async Task An_assistant_isnt_given_what_its_person_was_told_and_no_part_hears_of_what_it_clears()
    {
        var board = new Delta.Board();
        await using var foyer = await StartAsync(false, board);
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        await SqlAsync(foyer, "INSERT INTO home.assistant_grants (person_id, assistant, part, may_change, until, given_at) SELECT id, 'helper', p, true, now() + interval '1 day', now() FROM home.people, unnest(ARRAY['home', 'delta']) p");
        await TellAsync(foyer, Dose, "one");
        var key = Assert.Single(await ListAsync(alex)).Key;
        await using var helper = await AssistantTests.ConnectAsync(foyer, "parent");
        var looked = await helper.CallToolAsync("needs_a_look", cancellationToken: Ct);
        Assert.DoesNotContain("moxicillin", JsonSerializer.Serialize(looked.Content), StringComparison.Ordinal);
        await helper.CallToolAsync("clear_needs_a_look", new Dictionary<string, object?> { ["keys"] = new[] { key } }, cancellationToken: Ct);
        Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.heard_back"));
        Assert.Empty(board.Heard);
    }

    /// <summary>A container with no part that hears back doesn't look for anything.</summary>
    [Fact]
    public async Task Only_a_container_whose_part_hears_back_looks()
    {
        await using var foyer = await StartAsync(true, new Delta.Board());
        static IDueWork[] Work(IHost of)
        {
            using var scope = of.Services.CreateScope();
            return [.. scope.ServiceProvider.GetServices<IDueWork>()];
        }

        static bool Looks(IHost of) => Work(of).OfType<HeardBackWork>().Any();
        Assert.Equal((false, false, true), (Looks(foyer.Front), Looks(foyer.Of("alpha")), Looks(foyer.Of("delta"))));
        // Each deletes what's past its time: words don't stay because the front is down.
        Assert.All((IHost[])[foyer.Front, foyer.Of("alpha"), foyer.Of("delta")], h => Assert.Single(Work(h).OfType<NoticesTidy>()));
    }

    /// <summary>What another container is at is left to it, so neither waits for the other.</summary>
    [Fact]
    public async Task Whats_past_its_time_is_deleted_but_not_what_another_is_at()
    {
        await using var foyer = await StartAsync(false, new Delta.Board());
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        await TellAsync(foyer, Dose, "one");
        await TellAsync(foyer, Dose with { Tag = "dose-2", About = "dose:2" }, "two");
        await using var scope = foyer.Of("delta").Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        async Task TidyAsync(int hours) => await NoticesTidy.TidyAsync(db, DateTimeOffset.UtcNow.AddHours(hours), TimeSpan.FromDays(1), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await TidyAsync(1);
        Assert.Equal("2", await SqlAsync(foyer, "SELECT count(*) FROM home.notices"));

        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using (var held = await data.OpenConnectionAsync(Ct))
        await using (await held.BeginTransactionAsync(Ct))
        {
            await using var hold = new NpgsqlCommand("SELECT id FROM home.notices WHERE about = 'dose:1' FOR UPDATE", held);
            await hold.ExecuteScalarAsync(Ct);
            await TidyAsync(3);
            Assert.Equal("dose:1", await SqlAsync(foyer, "SELECT string_agg(about, ' ') FROM home.notices"));
        }

        await TidyAsync(3);
        Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.notices"));
    }

    /// <summary>A change takes back what people were told with itself: not when it's given up, at once when it's saved, and in a moment when Foyer stopped just then.</summary>
    [Fact]
    public async Task What_a_change_takes_back_goes_with_it_and_a_stop_loses_nothing()
    {
        var board = new Delta.Board();
        await using var foyer = await StartAsync(split: false, board);
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        async Task<string> ToldAsync() => await SqlAsync(foyer, "SELECT string_agg(about, ' ' ORDER BY about) FROM home.notices");
        foreach (var n in new[] { 1, 2, 3 }) await TellAsync(foyer, Dose with { Tag = "dose-" + n, About = "dose:" + n }, "dose" + n);
        await using var scope = foyer.Of("delta").Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();

        await using (await db.Database.BeginTransactionAsync(Ct)) await db.TakeBackAsync("delta", "dose:1", Ct);
        Assert.Equal("dose:1 dose:2 dose:3", await ToldAsync());

        await using (var change = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.TakeBackAsync("delta", "dose:2", Ct);
            Assert.Equal("dose:1 dose:2 dose:3", await ToldAsync());
            await change.CommitAsync(Ct);
        }

        // And nothing of the one given up before.
        Assert.Equal("dose:1 dose:3", await ToldAsync());

        // Saved by itself, it's the same.
        db.TakeBack("delta", "dose:3", "another day");
        await db.SaveChangesAsync(Ct);
        Assert.Equal("dose:1 dose:3", await ToldAsync());
        db.TakeBack("delta", "dose:3");
        await db.SaveChangesAsync(Ct);
        Assert.Equal(("dose:1", "0"), (await ToldAsync(), await SqlAsync(foyer, "SELECT count(*) FROM home.taken_back")));

        // Stopped between the two: the change is there, and what it took back still to do. What was told since is another matter.
        async Task LeftAsync(string when)
        {
            await SqlAsync(foyer, $"INSERT INTO home.taken_back (id, household_id, part, about, at) SELECT gen_random_uuid(), id, 'delta', 'dose:1', now() {when} FROM home.households");
            await scope.ServiceProvider.GetServices<IDueWork>().Single(w => w is { Part: "delta", Name: "taken-back" }).RunAsync(new(DateTimeOffset.UtcNow), Ct);
            Assert.Equal("0", await SqlAsync(foyer, "SELECT count(*) FROM home.taken_back"));
        }

        await LeftAsync("- interval '1 hour'");
        Assert.Equal("dose:1", await ToldAsync());
        await LeftAsync("+ interval '1 second'");
        Assert.Equal("", await ToldAsync());
    }

    /// <summary>In one container, a part that takes its time keeps the other's news from nobody.</summary>
    [Fact]
    public async Task A_slow_part_holds_up_no_other()
    {
        static AttentionItem Item(string about) => new(about, "Now", "/alpha/plan", Occasion: "2 pm", About: about);
        var slowly = new TaskCompletionSource();
        var (slow, quick) = (new Delta.Board { Waiting = [Item("slow:1")], Held = slowly.Task }, new Delta.Board { Waiting = [Item("quick:1")] });
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "delta", "epsilon"], () => [new Alpha(), new Delta(slow), new Delta(quick, "epsilon")], null);
        using var alex = await foyer.ApiAsync("parent");
        foreach (var title in (string[])["slow:1", "quick:1"]) await PostAsync(alex, "clear", new { keys = new[] { (await ListAsync(alex)).Single(i => i.Title == title).Key } });
        Assert.Equal("quick:1", Assert.Single(await HeardAsync(quick, 1, 10)).About);
        Assert.Empty(slow.Heard);
        slowly.SetResult();
        Assert.Equal("slow:1", Assert.Single(await HeardAsync(slow, 1)).About);
    }

    /// <summary>With <c>Push:Enabled=false</c> it's on the list all the same.</summary>
    [Fact]
    public async Task With_push_off_its_still_listed()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "delta"], () => [new Alpha(), new Delta(new())], null, "--Push:Enabled=false");
        using var alex = await foyer.ApiAsync("parent");
        await ComeInAsync(alex);
        Assert.Equal(1, await TellAsync(foyer, Dose, "one"));
        Assert.Equal(Dose.Title, Assert.Single(await ListAsync(alex)).Title);
        Assert.Empty(foyer.Pushes.Sent);
    }

    [Fact]
    public async Task A_tap_on_the_phone_is_told_by_the_worker_and_its_page_says_what_is_still_listed()
    {
        await using var foyer = await StartAsync(false, new Delta.Board());
        using var alex = await foyer.SignInAsync("alex");
        await TellAsync(foyer, Dose, "one");
        var key = Assert.Single((await alex.GetFromJsonAsync<string[]>("/attention/listed", Ct))!);
        // Only as JSON, which another site can't send without asking. It's 404 and not 415 because gRPC's address for a method that isn't there is any two pieces, and matches first.
        Assert.Equal(HttpStatusCode.NotFound, (await alex.PostAsync("/attention/opened", new FormUrlEncodedContent([new("key", key)]), Ct)).StatusCode);
        Assert.Single((await alex.GetFromJsonAsync<string[]>("/attention/listed", Ct))!);
        Assert.Equal(HttpStatusCode.NoContent, (await alex.PostAsJsonAsync("/attention/opened", new { key }, Ct)).StatusCode);
        Assert.Empty((await alex.GetFromJsonAsync<string[]>("/attention/listed", Ct))!);
    }
}
