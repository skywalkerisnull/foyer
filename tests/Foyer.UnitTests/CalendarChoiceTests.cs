using System.Net;
using System.Security.Claims;
using Foyer.Contracts.Home.V1;
using Foyer.Host;
using Foyer.Host.Calendar;
using Foyer.Host.Components;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>What a calendar starts as, and why one of someone's own says only "Busy".</summary>
public sealed class CalendarChoiceTests
{
    [Fact, Foyer.Tests.Setting("home.calendar_sharing")]
    public void A_new_calendar_starts_as_its_owner_has_chosen_and_nobody_chooses_for_everyone()
    {
        var reader = new SettingsReader(new ModuleSet([], new ConfigurationBuilder().Build()));
        var id = Guid.CreateVersion7();
        var setting = HomeSettings.NewCalendarSharing;
        void Say(string? home, string? own) => reader.TakeUp(new([new(setting.Id, From.Household, null, "", new(home)), new(setting.Id, From.Person, id, "", new(own))], new Dictionary<string, Guid> { ["robin"] = id }));

        Assert.Equal(CalendarEntity.Busy, CalendarReader.SharingOf(reader, "robin"));
        foreach (var (value, sharing) in new[] { ("everything", CalendarEntity.Full), ("busy", CalendarEntity.Busy), ("nothing", CalendarEntity.NotShared) })
        {
            Say(null, value);
            Assert.Equal((sharing, CalendarEntity.Busy, CalendarEntity.Busy), (CalendarReader.SharingOf(reader, "robin"), CalendarReader.SharingOf(reader, "juno"), CalendarReader.SharingOf(reader, null)));
        }

        // What's said for the home doesn't count.
        Say("everything", null);
        Assert.Equal(CalendarEntity.Busy, CalendarReader.SharingOf(reader, "robin"));
        Assert.Equal(["Everything", "Only when I'm busy", "Nothing"], setting.Choices!.Select(c => c.Name));
    }

    [Fact]
    public void Why_is_known_from_what_was_shared_and_read()
    {
        var read = DateTimeOffset.UtcNow;
        Assert.Equal(CalendarHidden.ByChoice, CalendarGrpcService.Hidden(CalendarEntity.Busy, read, null));
        Assert.Equal(CalendarHidden.Private, CalendarGrpcService.Hidden(CalendarEntity.Full, read, null));
        // Just changed to everything: what's kept is from before.
        Assert.Equal(CalendarHidden.Unspecified, CalendarGrpcService.Hidden(CalendarEntity.Full, null, null));
        Assert.Equal(CalendarHidden.Unspecified, CalendarGrpcService.Hidden(CalendarEntity.Full, read, "Swimming"));
    }

    private static async Task<string> DrawAsync(CalendarEntry entry)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => WebUtility.HtmlDecode((await renderer.RenderComponentAsync<CalendarWhy>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Of"] = entry }))).ToHtmlString()));
    }

    [Fact]
    public async Task Its_owner_is_told_why_with_the_way_to_change_it()
    {
        var chosen = await DrawAsync(new() { Hidden = CalendarHidden.ByChoice, CalendarId = "abc" });
        Assert.Contains("href=\"/calendar/calendars?choose=abc#s-abc\"", chosen);
        Assert.Contains("Only you can change this: show what's on", chosen);
        Assert.Contains("Marked private in Google", await DrawAsync(new() { Hidden = CalendarHidden.Private, PrivateIn = "Google" }));
        Assert.Contains("Marked private in Outlook", await DrawAsync(new() { Hidden = CalendarHidden.Private, PrivateIn = "Outlook" }));
        Assert.Contains("Marked private in its calendar", await DrawAsync(new() { Hidden = CalendarHidden.Private }));
        // Someone else's says nothing of why.
        Assert.Equal("", (await DrawAsync(new())).Trim());
    }
}
