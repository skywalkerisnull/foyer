using System.Net;
using System.Text;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;
using Google.Protobuf;

namespace Feeding.Module.Tests;

/// <summary>Nappies logged in full, only wet or poo, or not any more (feeding.nappy_logging), for the home and for one child.</summary>
public class NappyLoggingTests(Containers containers)
{
    private const string Setting = "feeding.nappy_logging";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_with_no_size_counts_as_one_and_is_never_a_size()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var made = await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.Ago(0.1), Wet = NappySize.NotSaid, Dirty = NappySize.NotSaid, ClientId = Rest.NewId() });
        Assert.Equal((NappySize.NotSaid, NappySize.NotSaid), (made.Wet, made.Dirty));
        Assert.Equal(made, Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies));
        var today = await api.GetAsync<GetTodayResponse>("today?time_zone=UTC");
        Assert.Equal((1, 1, 1), (today.Nappies, today.Wet, today.Dirty));
        var day = $"{made.Time.ToDateTime():yyyy-MM-dd}";
        Assert.Contains((await api.GetAsync<ListDaysResponse>($"charts/days?first={day}&last={day}&time_zone=UTC")).Days, d => d is { Wet: 1, Dirty: 1 });
        var browser = await app.SignInAsync("sam");
        var words = Browsing.Words(Browsing.Inside(await browser.PageAsync("/feeding/today")));
        Assert.Contains("Wet, Dirty", words, StringComparison.Ordinal);
        Assert.DoesNotContain("Wet L", words, StringComparison.Ordinal);
        Assert.DoesNotContain("Wet 3", Browsing.Words(Browsing.Inside(await browser.PageAsync("/feeding/timeline?view=list"))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_taken_out_and_brought_in_again_keep_no_size()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-12-20T15:00Z"), Wet = NappySize.NotSaid });
        foreach (var kind in (FileKind[])[FileKind.Nappies, FileKind.Workbook, FileKind.Everything])
        {
            var file = await api.GetByteArrayAsync($"/feeding/v1/files/export?kind={(int)kind}&time_zone=UTC", Ct);
            if (kind == FileKind.Nappies) Assert.Contains(",Yes,,", Encoding.UTF8.GetString(file), StringComparison.Ordinal);
            // Here already, and new somewhere else.
            Assert.All((await BringAsync(api, file)).Kinds, k => Assert.Equal(0, k.Added));
            await using var other = await FeedingApp.StartAsync(containers);
            using var there = await other.ApiAsync();
            await BringAsync(there, file);
            var nappy = Assert.Single((await there.GetAsync<ListNappiesResponse>("nappies?from=2026-12-20T00:00:00Z&to=2026-12-21T00:00:00Z")).Nappies);
            Assert.Equal((NappySize.NotSaid, NappySize.Unspecified), (nappy.Wet, nappy.Dirty));
        }

        static async Task<ImportRecordsResponse> BringAsync(HttpClient to, byte[] file)
        {
            using var content = new ByteArrayContent(file) { Headers = { ContentType = new("application/octet-stream") } };
            using var answer = await to.PostAsync("/feeding/v1/files:import?save=true&time_zone=UTC", content, Ct);
            var text = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, text);
            return JsonParser.Default.Parse<ImportRecordsResponse>(text);
        }
    }

    [Fact]
    public async Task Not_logged_any_more_refuses_a_new_one_and_keeps_the_rest()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new Nappy { Time = Rest.Ago(2), Wet = NappySize.Small, ClientId = Rest.NewId() };
        var made = await api.PostAsync<Nappy>("nappies", sent);
        await app.SetAsync(Setting, "none");
        using (var refused = await api.PostAsync("/feeding/v1/nappies", new StringContent("{\"wet\":\"NAPPY_SIZE_SMALL\"}", Encoding.UTF8, "application/json"), Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("aren't logged any more", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        // The same one sent again is the one that's there, and everything past is as it was.
        Assert.Equal(made.Id, (await api.PostAsync<Nappy>("nappies", sent)).Id);
        made.Notes = "Corrected";
        Assert.Equal("Corrected", (await api.PutAsync<Nappy>($"nappies/{made.Id}", made)).Notes);
        await api.SendAsync<DeleteNappyResponse>(HttpMethod.Delete, $"nappies/{made.Id}");
        Assert.Equal(made.Id, (await api.PostAsync<Nappy>($"nappies/{made.Id}:restore")).Id);
        Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies);
    }

    [Theory, InlineData("basic"), InlineData("none")]
    public async Task One_child_may_differ(string theirs)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        await app.SetAsync(Setting, theirs, second);
        var browser = await app.SignInAsync("sam");
        Assert.Contains("name=\"wet\"", await browser.PageAsync("/feeding/log/nappy?baby=1"), StringComparison.Ordinal);
        var page = Browsing.Inside(await browser.PageAsync($"/feeding/log/nappy?baby={second}"));
        Assert.DoesNotContain("name=\"wet\"", page, StringComparison.Ordinal);
        Assert.Equal(theirs == "basic", page.Contains("name=\"had_wet\"", StringComparison.Ordinal));
        var today = Browsing.Inside(await browser.PageAsync($"/feeding/today?baby={second}"));
        Assert.Equal(theirs == "basic", today.Contains("/feeding/log/nappy", StringComparison.Ordinal));
        Assert.Equal(theirs == "basic", today.Contains("Last nappy", StringComparison.Ordinal));
        Assert.Contains("Last nappy", await browser.PageAsync("/feeding/today?baby=1"), StringComparison.Ordinal);
        await api.PostAsync<Nappy>("nappies?baby_id=1", new Nappy { Wet = NappySize.Small });
    }

    [Fact]
    public async Task The_basic_form_saves_ticks_with_no_size()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.SetAsync(Setting, "basic");
        var browser = await app.SignInAsync("sam");
        var form = await browser.PageAsync("/feeding/log/nappy");
        foreach (var box in (string[])["name=\"wet\"", "name=\"bowels\"", "name=\"colour\""]) Assert.DoesNotContain(box, form, StringComparison.Ordinal);
        using (var neither = await browser.SubmitAsync(form, "log-nappy")) Assert.Contains("Choose wet, poo or both.", await neither.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using (var saved = await browser.SubmitAsync(form, "log-nappy", ("had_dirty", "true"))) Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var nappy = Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies);
        Assert.Equal((NappySize.Unspecified, NappySize.NotSaid, Bowels.Unspecified, NappyColour.Unspecified), (nappy.Wet, nappy.Dirty, nappy.Bowels, nappy.Colour));
    }

    [Fact]
    public async Task A_full_one_changed_while_basic_keeps_what_the_ticks_dont_show()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var made = await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Dirty = NappySize.Large, Bowels = Bowels.Dry, Colour = NappyColour.Blood });
        await app.SetAsync(Setting, "basic");
        var browser = await app.SignInAsync("sam");
        var address = $"/feeding/timeline/nappy/{made.Id}";
        var page = await browser.PageAsync(address);
        var words = Browsing.Words(page);
        // Blood is said all the same.
        foreach (var said in (string[])["wet small", "poo large", "bowels dry", "colour blood"]) Assert.Contains(said, words, StringComparison.Ordinal);
        using (var saved = await browser.SubmitAsync(page, "log-nappy", ("notes", "Checked"))) Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var kept = await api.GetAsync<Nappy>($"nappies/{made.Id}");
        Assert.Equal((NappySize.Small, NappySize.Large, Bowels.Dry, NappyColour.Blood, "Checked"), (kept.Wet, kept.Dirty, kept.Bowels, kept.Colour, kept.Notes));
        using (var unticked = await browser.SubmitAsync(await browser.PageAsync(address), "log-nappy", ("had_dirty", null))) Assert.Equal(HttpStatusCode.Redirect, unticked.StatusCode);
        var less = await api.GetAsync<Nappy>($"nappies/{made.Id}");
        Assert.Equal((NappySize.Small, NappySize.Unspecified, Bowels.Unspecified, NappyColour.Unspecified), (less.Wet, less.Dirty, less.Bowels, less.Colour));
    }

    [Theory, InlineData("full"), InlineData("none")]
    public async Task A_basic_one_is_changed_in_the_full_form_with_no_size_chosen(string now)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var made = await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.NotSaid });
        await app.SetAsync(Setting, now);
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync($"/feeding/timeline/nappy/{made.Id}");
        Assert.DoesNotMatch("name=\"wet\" value=\"[0-3]\" checked", page);
        using (var saved = await browser.SubmitAsync(page, "log-nappy", ("notes", "Seen"))) Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var kept = await api.GetAsync<Nappy>($"nappies/{made.Id}");
        Assert.Equal((NappySize.NotSaid, "Seen"), (kept.Wet, kept.Notes));
    }

    /// <summary>A phone's queue: a full one kept from before is taken as it is by Basic, and once they're not logged it's kept on the phone and said why.</summary>
    [Theory, InlineData("basic"), InlineData("none")]
    public async Task One_kept_on_a_phone_from_before_is_never_lost(string now)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/log/nappy"), "log-nappy", ("wet", "3"));
        await app.SetAsync(Setting, now);
        using var answer = await browser.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        var to = Uri.UnescapeDataString(answer.Headers.Location!.ToString());
        var nappies = (await api.GetAsync<ListNappiesResponse>("nappies")).Nappies;
        if (now == "basic") Assert.Equal(NappySize.Large, Assert.Single(nappies).Wet);
        else
        {
            Assert.Empty(nappies);
            Assert.Contains("keep=1", to, StringComparison.Ordinal);
            Assert.Contains("aren't logged any more", to.Replace('+', ' '), StringComparison.Ordinal);
        }
    }

    /// <summary>A form left open when they stopped being logged says so, and holds on to what was typed.</summary>
    [Fact]
    public async Task A_form_open_when_they_stopped_keeps_what_was_typed()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        var form = await browser.PageAsync("/feeding/log/nappy");
        await app.SetAsync(Setting, "none");
        using var answer = await browser.SubmitAsync(form, "log-nappy", ("wet", "1"), ("notes", "Typed already"));
        var page = await answer.Content.ReadAsStringAsync(Ct);
        Assert.Contains("aren&#x27;t logged any more", page, StringComparison.Ordinal);
        Assert.Contains("Typed already", page, StringComparison.Ordinal);
    }
}
