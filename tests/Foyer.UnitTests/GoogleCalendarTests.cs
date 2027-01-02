using System.Text.Json;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.StandIns;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>What's made of Google's answers, what it's asked for, and how long it's left when it says to wait. Nothing here asks Google.</summary>
public sealed class GoogleCalendarTests
{
    private static readonly CalendarEntity Full = Calendar(CalendarEntity.Full), Busy = Calendar(CalendarEntity.Busy);
    private static CalendarEntity Calendar(short sharing) => new() { Id = Guid.CreateVersion7(), SourceId = "google:alex@example.com", Name = "Calendar", Sharing = sharing };

    private static CalendarEventEntity? Read(string json, CalendarEntity calendar)
    {
        using var e = JsonDocument.Parse(json);
        return GoogleLink.Read(e.RootElement, calendar);
    }

    private static string Event(string more = "") => $$"""{"summary":"Swimming","location":"Pool","start":{"dateTime":"2027-03-01T09:00:00+10:00"},"end":{"dateTime":"2027-03-01T10:00:00+10:00"}{{more}}}""";

    [Fact]
    public void A_time_is_kept_in_utc_with_only_whats_shared()
    {
        var full = Read(Event(), Full)!;
        Assert.Equal((new DateTimeOffset(2027, 2, 28, 23, 0, 0, TimeSpan.Zero), "Swimming", "Pool", false), (full.StartsAt, full.Title, full.Place, full.AllDay));
        var busy = Read(Event(), Busy)!;
        Assert.Equal((null, null), (busy.Title, busy.Place));
    }

    [Fact]
    public void All_day_is_midnight_utc_to_the_day_after()
    {
        var read = Read("""{"summary":"Camping","start":{"date":"2027-03-06"},"end":{"date":"2027-03-08"}}""", Full)!;
        Assert.Equal((new DateTimeOffset(2027, 3, 6, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 3, 8, 0, 0, 0, TimeSpan.Zero), true), (read.StartsAt, read.EndsAt, read.AllDay));
    }

    [Theory]
    [InlineData(",\"status\":\"cancelled\"")]
    [InlineData(",\"attendees\":[{\"self\":true,\"responseStatus\":\"declined\"}]")]
    public void Cancelled_and_declined_are_left_out(string more) => Assert.Null(Read(Event(more), Full));

    [Theory]
    [InlineData(",\"visibility\":\"private\"")]
    [InlineData(",\"visibility\":\"confidential\"")]
    [InlineData(",\"visibility\":\"something new\"")]
    public void Private_is_only_busy(string more) => Assert.Null(Read(Event(more), Full)!.Title);

    [Fact]
    public void Someone_elses_no_is_not_theirs_and_free_says_nothing_when_all_it_can_say_is_busy()
    {
        Assert.NotNull(Read(Event(",\"attendees\":[{\"responseStatus\":\"declined\"}]"), Full));
        Assert.Null(Read(Event(",\"transparency\":\"transparent\""), Busy));
        Assert.NotNull(Read(Event(",\"transparency\":\"transparent\""), Full));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"start":{"date":"2027-03-06"},"end":{"dateTime":"2027-03-07T10:00:00Z"}}""")]
    [InlineData("""{"start":{"dateTime":"2027-03-07T10:00:00Z"},"end":{"dateTime":"2027-03-07T09:00:00Z"}}""")]
    public void What_cant_be_understood_is_left_out(string odd) => Assert.Null(Read(odd, Full));

    [Fact]
    public void Only_their_own_are_theirs()
    {
        using var listed = JsonDocument.Parse("""
            [{"id":"alex@example.com","summary":"alex@example.com","primary":true,"accessRole":"owner"},
             {"id":"a@group.calendar.google.com","summary":"Club","accessRole":"owner","dataOwner":"ALEX@example.com"},
             {"id":"b@group.calendar.google.com","summary":"Unsaid","accessRole":"owner"},
             {"id":"c@group.calendar.google.com","summary":"Blair's","accessRole":"owner","dataOwner":"blair@example.com"},
             {"id":"blair@example.com","summary":"Blair","accessRole":"owner"},
             {"id":"d@group.calendar.google.com","summary":"Read","accessRole":"writer"},
             {"id":"holidays@group.v.calendar.google.com","summary":"Holidays","accessRole":"reader"}]
            """);
        var theirs = GoogleLink.Theirs([.. listed.RootElement.EnumerateArray()])!;
        Assert.Equal(["Calendar:True:True", "Club:False:True", "Unsaid:False:False"], theirs.Select(c => $"{c.Name}:{c.Main}:{c.Theirs}"));
        // Without a main one it isn't an answer.
        Assert.Null(GoogleLink.Theirs([]));
    }

    [Fact]
    public void Its_left_longer_each_time_never_less_than_said_and_never_for_long()
    {
        Assert.Equal([1, 2, 4, 120], new[] { 1, 2, 3, 40 }.Select(n => (int)AccessTokens.For(n, null).TotalMinutes));
        Assert.Equal(10, AccessTokens.For(1, TimeSpan.FromMinutes(10)).TotalMinutes);
        Assert.Equal(120, AccessTokens.For(1, TimeSpan.FromDays(1)).TotalMinutes);
    }

    private static Microsoft.AspNetCore.Builder.WebApplication App(params string[] with) =>
        Host.FoyerApp.Create(["--environment=Testing", "--Auth:Authority=http://localhost:1/foyer", "--ConnectionStrings:foyer=Host=unused", "--Logging:LogLevel:Default=None", .. with], [new Alpha()]);

    [Theory]
    [InlineData(true, "--Google:ClientId=made-up", "--Google:ClientSecret=made-up")]
    [InlineData(false, "--Google:ClientId=made-up")]
    [InlineData(false, "--Google:ClientSecret=made-up")]
    public async Task The_files_offer_it_only_with_both_the_id_and_the_secret(bool offered, params string[] with)
    {
        await using var app = App(with);
        await using var scope = app.Services.CreateAsyncScope();
        Assert.Equal(offered, await scope.ServiceProvider.GetRequiredService<GoogleLink>().IsOfferedAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Google_is_asked_to_read_with_pkce_and_to_let_foyer_stay_connected()
    {
        await using var app = App("--Google:ClientId=made-up", "--Google:ClientSecret=made-up-secret");
        await using var scope = app.Services.CreateAsyncScope();
        var (address, handshake) = await scope.ServiceProvider.GetRequiredService<GoogleLink>().BeginAsync(Guid.CreateVersion7(), "https://foyer.example/connections/google/callback", TestContext.Current.CancellationToken);
        var asked = QueryHelpers.ParseQuery(new Uri(address).Query);
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", address);
        Assert.Equal(("code", "offline", "consent select_account", "S256", $"{GoogleLink.ListScope} {GoogleLink.EventsScope}"),
            (asked["response_type"].ToString(), asked["access_type"].ToString(), asked["prompt"].ToString(), asked["code_challenge_method"].ToString(), asked["scope"].ToString()));
        Assert.NotEmpty(asked["state"].ToString());
        Assert.DoesNotContain("made-up-secret", address + handshake);
    }

    /// <summary>The way back from Google brings what was sealed as it began: who it was, and in which home. An account that's in two homes is the same in both.</summary>
    [Fact]
    public async Task What_was_begun_in_one_home_cant_be_finished_in_another()
    {
        await using var app = App("--Google:ClientId=made-up", "--Google:ClientSecret=made-up-secret");
        await using var scope = app.Services.CreateAsyncScope();
        var (google, person, ct) = (scope.ServiceProvider.GetRequiredService<GoogleLink>(), Guid.CreateVersion7(), TestContext.Current.CancellationToken);
        var (address, handshake) = await google.BeginAsync(person, "https://foyer.example/connections/google/callback", ct);
        var state = QueryHelpers.ParseQuery(new Uri(address).Query)["state"].ToString();
        // Nothing of the home is in what Google sees.
        Assert.DoesNotContain(CurrentHome.Id.ToString("N"), address.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        using (CurrentHome.Be(Guid.NewGuid()))
            Assert.Contains("begun somewhere else", (await Assert.ThrowsAsync<ConnectionException>(() => google.FinishAsync(person, "sam", handshake, state, "code", ct))).Message, StringComparison.Ordinal);
    }

    /// <summary>The two services' calendars are told apart in the database, so the questions have to be ones it can be asked.</summary>
    [Fact]
    public void Each_services_calendars_are_asked_for_by_themselves()
    {
        using var db = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql("Host=unused").Options);
        Assert.Contains("google:", db.Calendars.ComingFrom(ConnectionStore.Google).ToQueryString());
        Assert.Contains("NOT", db.Calendars.ComingFrom(ConnectionStore.Microsoft365).ToQueryString());
        Assert.Contains("CASE", db.Reachable().ToQueryString());
    }
}
