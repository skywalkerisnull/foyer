using Foyer.Contracts.Home.V1;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Home;

/// <summary>The setup pages' forms. Each goes through the same API as the page it's otherwise changed on, then says the step is right.</summary>
internal static class SetupEndpoints
{
    public static void MapSetupEndpoints(this WebApplication app)
    {
        // The form says which apps were on as it was drawn, so only what they moved is changed: not another adult's change since.
        app.MapPost("/setup/apps", ([FromForm] string[]? shown, [FromForm] string[]? was, [FromForm] string[]? on, HomeClient api, CancellationToken ct) => AnswerAsync(SetupRules.Apps, api, async () =>
        {
            if (on is not { Length: > 0 }) throw new ApiValidationException("Tick at least one, or come back to this later.", new Dictionary<string, string>());
            foreach (var app in (shown ?? []).Distinct().Where(a => (was?.Contains(a) == true) != on.Contains(a))) await api.SetPartAsync(app, on.Contains(app), null, null, ct);
        }, ct)).RequireAuthorization(Policies.Adult);

        app.MapPost("/setup/people", ([FromForm] IFormCollection _, HomeClient api, CancellationToken ct) => AnswerAsync(SetupRules.People, api, () => Task.CompletedTask, ct)).RequireAuthorization(Policies.Adult);

        app.MapPost("/setup/place", ([FromForm] string? zone, [FromForm] string? zoneWas, [FromForm] string? emergency, [FromForm] string? emergencyWas, HomeClient api, CancellationToken ct) => AnswerAsync(SetupRules.Place, api, async () =>
        {
            // One that whoever runs Foyer has settled isn't on the form.
            if (zone is not null && zone != zoneWas) await api.ChooseSettingAsync(HomeSettings.TimeZone.Id, zone, null, ct);
            if (emergency is not null && emergency != emergencyWas) await api.ChooseSettingAsync(HouseSettings.Emergency.Id, emergency, null, ct);
        }, ct)).RequireAuthorization(Policies.Adult);

        // The phone's zone in place of the home's, by a press that says so. The rest of the page is still to be answered.
        app.MapPost("/setup/place/zone", async ([FromForm] string zone, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.ChooseSettingAsync(HomeSettings.TimeZone.Id, zone, null, ct);
                return Results.LocalRedirect("/setup/place?saved=zone");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect("/setup/place?error=" + Uri.EscapeDataString(ex.Message));
            }
        }).RequireAuthorization(Policies.Adult);

        // Theirs alone, and for a child too. The theme chosen on this phone goes, or what's just been chosen wouldn't be seen on it.
        app.MapPost("/setup/look", async ([FromForm] string clock, [FromForm] string theme, HttpContext http, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.ChooseYourSettingAsync(HouseSettings.Clock.Id, clock, ct);
                await api.ChooseYourSettingAsync(HouseSettings.Theme.Id, theme, ct);
                http.Response.Cookies.Delete(HouseSettings.Theme.Cookie!);
                return Results.LocalRedirect("/setup/look?saved=1");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect("/setup/look?error=" + Uri.EscapeDataString(ex.Message));
            }
        }).RequireAuthorization(Policies.Member);

        // What's said of a step. A part's own page posts here too: "set:mise.coles" is a setting its answer changes, saved first, and "back" is the page to go back to.
        app.MapPost("/setup/step", async ([FromForm] string id, [FromForm] SetupState state, [FromForm] string? back, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) =>
        {
            var page = SetupRules.BackTo(back, id);
            try
            {
                // A box left empty says nothing.
                foreach (var (key, value) in form.Where(f => f.Key.StartsWith("set:", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(f.Value[^1]))) await api.ChooseSettingAsync(key["set:".Length..], value[^1] ?? "", null, ct);
                await api.SaySetupStepAsync(id, state, ct);
                return Results.LocalRedirect(page == SetupRules.Page ? page : page + "?saved=" + Uri.EscapeDataString(id));
            }
            catch (Exception ex) when (ex is ApiValidationException or ApiNotFoundException)
            {
                return Results.LocalRedirect(page + "?error=" + Uri.EscapeDataString(ex is ApiNotFoundException ? "That isn't asked any more." : ex.Message));
            }
        }).RequireAuthorization(Policies.Adult);

        // From Home, or from setup itself, where it can be put back.
        app.MapPost("/setup/shown", async ([FromForm] bool on, HomeClient api, CancellationToken ct) =>
        {
            await api.ChooseSettingAsync(HomeSettings.SetupShown.Id, on ? "true" : "false", null, ct);
            return Results.LocalRedirect(on ? SetupRules.Page : "/");
        }).RequireAuthorization(Policies.Adult);
    }

    /// <summary>Saves, says the step is right, and goes to the next of Foyer's own questions, or to all of setup when there's none. What's refused is said on the page it's from.</summary>
    private static async Task<IResult> AnswerAsync(string step, HomeClient api, Func<Task> save, CancellationToken ct)
    {
        try
        {
            await save();
            await api.SaySetupStepAsync(step, SetupState.Done, ct);
        }
        catch (ApiValidationException ex)
        {
            return Results.LocalRedirect($"{SetupRules.Page}/{step[(Parts.ModuleSet.Home.Length + 1)..]}?error={Uri.EscapeDataString(ex.Message)}");
        }

        var next = (await api.SetupAsync(ct)).Areas.FirstOrDefault(a => a.Group == SetupGroup.Basics && a.ToGo > 0);
        return Results.LocalRedirect(next?.Path ?? SetupRules.Page);
    }
}
