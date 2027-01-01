using System.Security.Claims;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Calendar;

/// <summary>
/// What each person has chosen to see on their calendar (ADR-0010): a switch for every part with dates, made from what it says of them (<see cref="OnCalendar"/>), and one for each kind it names. It's the
/// calendar's alone: nothing else that asks for the same dates goes by it.
/// </summary>
internal static class CalendarShown
{
    public const string Page = "/calendar/shows", Ends = ".on_calendar";

    /// <summary>A move is Foyer's own and no part's, so it says so itself. An adult's alone, as the move is (ADR-0027).</summary>
    public static readonly ModuleInfo Moving = ShellData.HomeArea with { Name = "Moving home", Calendar = new("The day you move, and the jobs for it", [new(HomeSettings.MovingJobsOnCalendar, "Jobs for the move")]) };
    public static readonly Setting<bool> MovingSetting = SettingOf(Moving) with { Children = false, Guests = false };

    /// <summary>The whole part's, and nobody's but each person's own.</summary>
    public static Setting<bool> SettingOf(ModuleInfo part) => Setting.Flag(part.Id + Ends, null, $"{part.Name} on your calendar", part.Calendar!.Says + ".", on: true)
        with { Highest = SettingLevel.Person, Lowest = SettingLevel.Person, Children = true, Guests = true, Group = "Calendar" };

    public static bool Shows(ModuleInfo part, ISettings settings, ClaimsPrincipal user) => part.Calendar is null || settings.Get(SettingOf(part), Whom.Person(user));

    /// <summary>The kinds they've turned off, by id.</summary>
    public static IEnumerable<string> Without(ModuleInfo part, ISettings settings, ClaimsPrincipal user) =>
        (part.Calendar?.Kinds ?? []).Where(k => !settings.Get(k.Shown, Whom.Person(user))).Select(k => k.Shown.Id);

    /// <summary>Every switch there is, by id.</summary>
    private static IEnumerable<string> All(IEnumerable<ModuleInfo> parts) => parts.Where(p => p.Calendar is not null).SelectMany(p => (p.Calendar!.Kinds ?? []).Select(k => k.Shown.Id).Prepend(p.Id + Ends));

    /// <summary>The page's own post. Sent by htmx as a switch is pressed, it answers with what to say; else it comes back to the page.</summary>
    public static void MapCalendarShown(this WebApplication app) =>
        app.MapPost(Page, async Task<IResult> (HttpContext http, [FromForm] IFormCollection form, HomeClient api, Parts.ModuleSet modules, CancellationToken ct) =>
        {
            var (on, listed) = (form["on"].ToHashSet(StringComparer.Ordinal), form["listed"].ToHashSet(StringComparer.Ordinal));
            string? problem = null;
            try
            {
                var now = (await api.YourSettingsAsync(ct)).Settings.ToDictionary(s => s.Id, s => s.Value == "true", StringComparer.Ordinal);
                foreach (var id in All(modules.Known.Append(Moving)).Where(id => listed.Contains(id) && now.TryGetValue(id, out var was) && was != on.Contains(id))) await api.ChooseYourSettingAsync(id, on.Contains(id) ? "true" : "false", ct);
            }
            catch (ApiValidationException ex)
            {
                problem = ex.Message;
            }

            return http.Request.Headers.ContainsKey("HX-Request") ? Results.Text(problem ?? "Saved.", "text/plain") : Results.LocalRedirect(Page + (problem is null ? "?saved=true" : "?error=" + Uri.EscapeDataString(problem)));
        });
}
