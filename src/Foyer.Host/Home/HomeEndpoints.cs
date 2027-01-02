using Foyer.Contracts.Home.V1;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Foyer.Host.Auth;
using Foyer.Host.Calendar;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Foyer.Host.Components;

namespace Foyer.Host.Home;

/// <summary>Foyer's own small form posts: each saves, then goes to a page. A person's form is its page's own (PersonEdit).</summary>
internal static class HomeEndpoints
{
    private static async Task SignOutAsync(HttpContext http)
    {
        http.RequestServices.GetRequiredService<Lumen.Answers>().StopAll(PeopleRules.Read(http.User)?.Subject);
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/" });
    }

    public static void MapHomeEndpoints(this WebApplication app)
    {
        // Someone with no part in the household yet still has a theme, and a way out.
        var anyone = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        app.MapPost("/people/remove", async ([FromForm] string id, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.RemoveAsync(id, ct);
                return Results.LocalRedirect("/people");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect($"/people/{Uri.EscapeDataString(id)}?kept={Uri.EscapeDataString(ex.Message)}#remove");
            }
        }).RequireAuthorization(Policies.Adult);
        app.MapPost("/people/merge", ([FromForm] string? keep, [FromForm] string? other, HomeClient api, CancellationToken ct) =>
            SameAsync(keep, other, async () => (await api.MergeAsync(keep!, other!, ct)).Waits ? "waits" : "merged")).RequireAuthorization(Policies.Adult);
        app.MapPost("/people/merge/approve", ([FromForm] string id, [FromForm] string? from, HomeClient api, CancellationToken ct) => AnswerAsync(from ?? "attention", () => api.ApproveMergeAsync(id, ct))).RequireAuthorization(Policies.Adult);
        app.MapPost("/people/merge/drop", ([FromForm] string id, [FromForm] string? from, HomeClient api, CancellationToken ct) => AnswerAsync(from, () => api.DropMergeAsync(id, ct))).RequireAuthorization(Policies.Adult);
        app.MapPost("/people/link", ([FromForm] string part, [FromForm] string id, [FromForm] string? person, HomeClient api, CancellationToken ct) =>
            SameAsync(id, person, async () =>
            {
                await api.LinkPersonAsync(part, id, person!, ct);
                return "linked";
            })).RequireAuthorization(Policies.Adult);

        // The form says which switches it showed and which were on, so only those moved are changed: not another adult's change since.
        app.MapPost("/people/access", async ([FromForm] string id, [FromForm] string[]? shown, [FromForm] string[]? was, [FromForm] string[]? on, HomeClient api, CancellationToken ct) =>
        {
            var said = "saved=1";
            try
            {
                await api.SetAccessAsync(id, (shown ?? []).Distinct().Where(s => (was?.Contains(s) == true) != (on?.Contains(s) == true)).ToDictionary(s => s, s => on?.Contains(s) == true), ct);
            }
            catch (ApiValidationException ex)
            {
                said = "changed=" + Uri.EscapeDataString(ex.Message);
            }

            return Results.LocalRedirect($"/people/{Uri.EscapeDataString(id)}?{said}#access");
        }).RequireAuthorization(Policies.Adult);

        // Someone whose sign-in isn't known says who they are (WhoGate).
        app.MapPost(WhoGate.Page, async ([FromForm] string? person, [FromForm] string? to, HomeClient api, CancellationToken ct) =>
        {
            var next = to is not null && ComeBack.IsOurs(to) ? to : "/";
            try
            {
                await api.ChooseAsync(person ?? "", ct);
                return Results.LocalRedirect(next);
            }
            catch (ApiValidationException)
            {
                // Somebody else is them by now, or they've chosen already. The page knows which.
                return Results.LocalRedirect(QueryHelpers.AddQueryString(WhoGate.Page, new Dictionary<string, string?> { ["to"] = next, ["again"] = "1" }));
            }
        }).RequireAuthorization(Policies.Member).WithMetadata(new BeforeSayingWhoAttribute());

        app.MapPost("/people/sign-in/confirm", async ([FromForm] string id, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.ConfirmSignInAsync(id, ct);
                return Results.LocalRedirect("/attention");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect("/attention?error=" + Uri.EscapeDataString(ex.Message));
            }
        }).RequireAuthorization(Policies.Adult);

        app.MapPost("/people/sign-in/move", async ([FromForm] string id, [FromForm] string? to, [FromForm] string? from, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                // "new", so a form sent without a choice isn't one for a new person.
                if (string.IsNullOrEmpty(to)) throw new ApiValidationException("Choose who it belongs to.", new Dictionary<string, string>());
                var now = await api.MoveSignInAsync(id, to == "new" ? "" : to, ct);
                return Results.LocalRedirect(from == "people" ? "/people" : "/people/" + Uri.EscapeDataString(now.Id));
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect((from is "attention" or "people" ? "/" + from : "/people/" + Uri.EscapeDataString(id)) + "?error=" + Uri.EscapeDataString(ex.Message));
            }
        }).RequireAuthorization(Policies.Member);

        app.MapPost("/time-zone", async ([FromForm] string? zone, HomeClient api, CancellationToken ct) =>
        {
            await api.SetTimeZoneAsync(new() { Chosen = zone ?? "" }, ct);
            return Results.LocalRedirect("/time-zone?saved=1");
        }).RequireAuthorization(Policies.Member);

        app.MapPost("/weather/place/town", async ([FromForm] string? town, [FromForm] bool? setup, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.SetWeatherPlaceAsync(new() { TownId = town ?? "" }, ct);
                return Results.LocalRedirect(PlacePage("saved=1", setup));
            }
            catch (ApiValidationException)
            {
                return Results.LocalRedirect(PlacePage("error=" + Uri.EscapeDataString("Choose one of the towns."), setup));
            }
        }).RequireAuthorization(Policies.Adult);

        // Where Home Assistant has home, rounded by the API before it's seen here. It's asked again: nothing rougher or finer can be put in its place by a form.
        app.MapPost("/weather/place/house", async ([FromForm] bool? setup, HomeClient api, CancellationToken ct) =>
        {
            if ((await api.HouseWeatherAsync(ct)) is not { Place: { } home } said) return Results.LocalRedirect(PlacePage("error=" + Uri.EscapeDataString("Home Assistant couldn't say where home is."), setup));
            await api.SetWeatherPlaceAsync(new() { Town = home.Name, Latitude = home.Latitude, Longitude = home.Longitude, ElevationM = home.ElevationM }, ct);
            return Results.LocalRedirect(PlacePage("saved=1", setup));
        }).RequireAuthorization(Policies.Adult);

        app.MapPost("/weather/place/stop", async ([FromForm] bool? setup, HomeClient api, CancellationToken ct) =>
        {
            await api.ClearWeatherPlaceAsync(ct);
            return Results.LocalRedirect(PlacePage("", setup));
        }).RequireAuthorization(Policies.Adult);

        // js/foyer.js says when the device is somewhere new. Answers with what to tell them, if what they see changes.
        app.MapPost("/time-zone/device", async ([FromForm] string zone, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                var before = (await api.TimeZoneAsync(ct)).InUse;
                var now = await api.SetTimeZoneAsync(new() { Device = zone }, ct);
                return Results.Text(Zones.Find(before) is { } was && Zones.Find(now.InUse) is { } used && Zones.Differs(used, was, TimeProvider.System.GetUtcNow()) is null ? "" : $"Your times are now {Zones.Place(now.InUse)}'s. Your menu has more.");
            }
            catch (ApiValidationException)
            {
                return Results.Text("");
            }
        }).RequireAuthorization(Policies.Member);

        // Where a setting is, for every link to one: from the parts, notices and the documents, and from an address kept before Settings was several pages. What isn't theirs to see is called what isn't there.
        app.MapGet("/settings/at/{id}", async (string id, HttpContext http, HomeClient api, ModuleSet modules, IConfiguration configuration, LettingIn letting, CancellationToken ct) =>
        {
            var on = (await api.PartsAsync(ct)).Where(p => p.On).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            on.ExceptWith(await letting.ClosedToAsync(http.User, ct));
            var closed = modules.Known.Select(m => m.Id).Where(m => !on.Contains(m)).ToHashSet(StringComparer.Ordinal);
            return Results.LocalRedirect(SettingsPlace.Of(id, modules, http.User.IsAdult(), ServersOwn.Names(configuration, RunsFoyer.Key, http.User), closed) is not { } there ? SettingsPlace.At(SettingsPlace.Yours, id)
                : there.Id.Length == 0 ? there.Page : SettingsPlace.At(there.Page, there.Id));
        }).RequireAuthorization(Policies.Member);

        app.MapPost("/settings/part", ([FromForm] string id, [FromForm] bool? on, [FromForm] string? who, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => SavedAsync(form, "part-" + id, () =>
            api.SetPartAsync(id, on ?? false, who switch { "adults" => true, "everyone" => false, _ => null }, who switch { "let-in" => true, "adults" or "everyone" => false, _ => null }, ct), SettingsPlace.Apps)).RequireAuthorization(Policies.Adult);

        app.MapPost("/settings/value", ([FromForm] string id, [FromForm] int? deletes, [FromForm] IFormCollection form, HomeClient api, ModuleSet modules, CancellationToken ct) =>
            AskedAsync(id, SettingsLook.Posted(form), form, deletes ?? 0, api, modules, () => api.ChooseSettingAsync(id, SettingsLook.Posted(form), SubjectOf(form), ct, deletes ?? 0), ct)).RequireAuthorization(Policies.Adult);
        app.MapPost("/settings/reset", ([FromForm] string id, [FromForm] IFormCollection form, HomeClient api, ModuleSet modules, CancellationToken ct) =>
            AskedAsync(id, null, form, 0, api, modules, () => api.ResetSettingAsync(id, form.TryGetValue("seen", out var seen) ? seen.ToString() : null, SubjectOf(form), ct), ct)).RequireAuthorization(Policies.Adult);

        // Where a change does more than it says, a page asks first (SettingDeletes.razor). What it told them comes back with the form, so that they're asked again only if it's something else by then.
        static async Task<IResult> AskedAsync(string id, string? value, IFormCollection form, int deletes, HomeClient api, ModuleSet modules, Func<Task> act, CancellationToken ct)
        {
            var (subject, asks) = (SubjectOf(form), false);
            var saved = await SavedAsync(form, SettingsLook.IdOf(id, subject), async () =>
            {
                if (modules.Settings.Any(s => s.Setting.Id == id && s.Setting.AsksFirst))
                {
                    var effect = await api.SettingEffectAsync(id, value, subject, ct);
                    asks = effect.Deletes > deletes || SettingEffect.Asks(effect.Says, effect.Unchecked, form.TryGetValue("told", out var told) ? told.ToString() : null);
                }

                if (!asks) await act();
            }, PageOf(id, modules), typed: value is not null);
            if (!asks) return saved;
            var query = new List<string> { "id=" + Uri.EscapeDataString(id), value is null ? "back=true" : "value=" + Uri.EscapeDataString(value) };
            if (subject is not null) query.Add("subject=" + Uri.EscapeDataString(subject));
            if (value is null && form.TryGetValue("seen", out var seen)) query.Add("seen=" + Uri.EscapeDataString(seen.ToString()));
            return Results.LocalRedirect("/settings/deletes?" + string.Join('&', query));
        }

        app.MapPost("/settings/yours", ([FromForm] string id, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => SavedAsync(form, Components.YourSettingRow.IdOf(id), () => api.ChooseYourSettingAsync(id, SettingsLook.Posted(form), ct), SettingsPlace.Yours)).RequireAuthorization(Policies.Member);
        app.MapPost("/settings/yours/reset", ([FromForm] string id, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => SavedAsync(form, Components.YourSettingRow.IdOf(id), () => api.ChooseYourSettingAsync(id, null, ct), SettingsPlace.Yours, typed: false)).RequireAuthorization(Policies.Member);

        // From a page opened before features were among the settings. For one release.
        app.MapPost("/settings/feature", ([FromForm] string id, [FromForm] IFormCollection form, HomeClient api, ModuleSet modules, CancellationToken ct) => SavedAsync(form, SettingsLook.IdOf(id, SubjectOf(form)), () => api.ChooseSettingAsync(id, form["on"].LastOrDefault() == "true" ? "true" : "false", SubjectOf(form), ct), PageOf(id, modules))).RequireAuthorization(Policies.Adult);

        // Sent with no subject in it, it's the household's. An empty one is a mistake, and the API says so.
        static string? SubjectOf(IFormCollection form) => form.TryGetValue("subject", out var subject) ? subject.ToString() : null;

        // An app's go to its page, whatever they are and whether or not they are: being refused doesn't say which.
        static string PageOf(string setting, ModuleSet modules) => SettingsPlace.Of(setting, modules, adult: true, runs: false, closed: modules.Known.Select(m => m.Id).ToHashSet(StringComparer.Ordinal))?.Page ?? SettingsPlace.Shared;

        // Back to where it was in the list it was changed in, or to the top with why it wasn't.
        app.MapPost("/running/say", ([FromForm] string id, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => SavedAsync(form, id, () => api.SayRunningAsync(id, RunningLook.Posted(form), RunningLook.Seen(form["seen"]), ct), RunningLook.Page)).RequireAuthorization(Policies.RunsFoyer);
        app.MapPost("/running/back", ([FromForm] string id, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => SavedAsync(form, id, () => api.SayRunningAsync(id, new(), RunningLook.Seen(form["seen"]), ct), RunningLook.Page, typed: false)).RequireAuthorization(Policies.RunsFoyer);
        // Google's client, on its own page. The secret goes to the API and nowhere else: what's refused comes back without it.
        app.MapPost("/running/google", async ([FromForm] string? client, [FromForm] string? secret, HomeClient api, CancellationToken ct) =>
            await GoogleAsync(() => api.SaveGoogleClientAsync(client ?? "", secret ?? "", ct), "saved", client)).RequireAuthorization(Policies.RunsFoyer);
        app.MapPost("/running/google/remove", async ([FromForm] IFormCollection _, HomeClient api, CancellationToken ct) =>
            await GoogleAsync(() => api.RemoveGoogleClientAsync(ct), "removed")).RequireAuthorization(Policies.RunsFoyer);

        static async Task<IResult> GoogleAsync(Func<Task> act, string done, string? typed = null)
        {
            const string Page = "/running/google";
            try
            {
                await act();
                return Results.LocalRedirect($"{Page}?done={done}");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect($"{Page}?error={Uri.EscapeDataString(ex.Message)}{(typed is { Length: > 0 and <= 200 } ? "&client=" + Uri.EscapeDataString(typed) : "")}");
            }
        }

        // The other services, each on its page. A secret goes to the API and nowhere else: what's refused comes back without it.
        app.MapPost("/running/services/{id}", async (string id, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) =>
        {
            var given = new UpdateServiceRequest { Id = id };
            foreach (var name in new[] { "address", "key", "user", "password", "channel", "partner" })
            {
                if (form.ContainsKey(name)) given.Values[name] = form[name].ToString();
            }

            var (aliases, sent, titles) = (form["alias"], form["sent"], form["title"]);
            for (var i = 0; i < aliases.Count; i++)
            {
                var model = new ServiceModel { Alias = aliases[i] ?? "", SentTo = i < sent.Count ? sent[i] ?? "" : "", Title = i < titles.Count ? titles[i] ?? "" : "" };
                if ((model.Alias + model.SentTo + model.Title).Trim().Length > 0) given.Models.Add(model);
            }

            // Never an address, which people paste with the password in it: what's in a page's address is kept by browsers and proxies.
            var typed = string.Concat(new[] { "user", "channel", "partner" }.Where(n => form.ContainsKey(n) && !form[n].ToString().Contains("://", StringComparison.Ordinal)).Select(n => $"&{n}={Uri.EscapeDataString(form[n].ToString())}"))
                + string.Concat(given.Models.Take(25).Select(m => $"&alias={Uri.EscapeDataString(m.Alias)}&sent={Uri.EscapeDataString(m.SentTo)}&title={Uri.EscapeDataString(m.Title)}"));
            return await ServiceAsync(id, () => api.SaveServiceAsync(given, ct), "saved", typed.Length > 6000 ? "" : typed);
        }).RequireAuthorization(Policies.RunsFoyer);
        app.MapPost("/running/services/{id}/remove", async (string id, [FromForm] IFormCollection _, HomeClient api, CancellationToken ct) =>
            await ServiceAsync(id, () => api.RemoveServiceAsync(id, ct), "removed")).RequireAuthorization(Policies.RunsFoyer);
        app.MapPost("/running/services/{id}/keep", async (string id, [FromForm] IFormCollection _, HomeClient api, CancellationToken ct) =>
            await ServiceAsync(id, () => api.KeepServiceAsync(id, ct), "kept")).RequireAuthorization(Policies.RunsFoyer);
        app.MapPost("/running/services/{id}/try", async (string id, [FromForm] IFormCollection _, HomeClient api, CancellationToken ct) =>
        {
            var tried = await api.TryServiceAsync(id, ct);
            return Results.LocalRedirect($"{ServicePage(id)}?done=tried&ok={(tried.Answered ? "true" : "false")}&tried={Uri.EscapeDataString(tried.Says)}");
        }).RequireAuthorization(Policies.RunsFoyer);

        static string ServicePage(string id) => id == "google" ? "/running/google" : "/running/services/" + Uri.EscapeDataString(id);

        static async Task<IResult> ServiceAsync(string id, Func<Task> act, string done, string typed = "")
        {
            try
            {
                await act();
                return Results.LocalRedirect($"{ServicePage(id)}?done={done}");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect($"{ServicePage(id)}?error={Uri.EscapeDataString(ex.Message)}{typed}");
            }
        }

        app.MapPost("/running/keep", ([FromForm] string id, [FromForm] string trial, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => SavedAsync(form, id, () => api.KeepRunningAsync(id, trial, ct), RunningLook.Page)).RequireAuthorization(Policies.RunsFoyer);

        static async Task<IResult> SavedAsync(IFormCollection form, string saved, Func<Task> act, string page, string? row = null, bool typed = true)
        {
            // On Settings what was found is only led to, so there's no list to go back to but Running Foyer's.
            var view = (page == RunningLook.Page ? SettingsView.Of(form["q"], form["show"]) : SettingsView.All) with { Page = page };
            // Either says it in the row, and opens what that's folded under.
            var refused = page == RunningLook.Page ? saved : null;
            var stays = page == RunningLook.Page ? view : view with { At = row ?? saved };
            try
            {
                await act();
                return Results.LocalRedirect(view.Address(saved: saved));
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect((stays with { Typed = typed ? TypedSetting.Of(form) : null }).Address(ex.Message, refused: refused));
            }
            catch (ApiForbiddenException)
            {
                return Results.LocalRedirect(stays.Address("You aren't allowed to change that, so nothing was changed. An adult can allow it in People.", refused: refused));
            }
            catch (ApiNotFoundException)
            {
                return Results.LocalRedirect(stays.Address("That's no longer there, so nothing was changed.", refused: refused));
            }
        }

        // For an app it's for everything it does: what a use had of its own is let go. The apps that would have gone with Home's stay as they are.
        app.MapPost("/settings/model", ([FromForm] string of, [FromForm] string? model, [FromForm] string? was, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => SavedAsync(form, AiSaved(form), async () =>
        {
            if (string.IsNullOrEmpty(model)) throw new ApiValidationException("Choose a model.", new Dictionary<string, string>());
            if (of == ModuleSet.Home && !string.IsNullOrEmpty(was)) foreach (var part in form["keep"].OfType<string>()) await api.ChooseModelAsync(part, was, ct);
            await api.ChooseModelAsync(of, model, ct);
            foreach (var use in form["uses"].OfType<string>()) await api.ChooseModelAsync(use, "", ct);
        }, AiPage(form), "model-" + of)).RequireAuthorization(Policies.Adult);
        // What's said is who and what the page named, so a yes is never to somebody else, nor to something that wasn't there yet.
        app.MapPost("/settings/agree", ([FromForm] string part, [FromForm] string to, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) =>
            SavedAsync(form, AiSaved(form), () => api.AgreeToRecipientAsync(part, to, form["agreed"].LastOrDefault() == "true", form["uses"].OfType<string>(), ct), AiPage(form), "models-" + part)).RequireAuthorization(Policies.Adult);

        // The same row is on Shared and on the app's own page, and goes back to whichever it was.
        string? AiApp(IFormCollection form) => app.Services.GetRequiredService<ModuleSet>().Known.FirstOrDefault(m => m.Id == form["app"].ToString())?.Id;
        string AiSaved(IFormCollection form) => AiApp(form) is { } its ? "models-" + its : "models";
        string AiPage(IFormCollection form) => AiApp(form) is { } its ? SettingsPlace.App(its) : SettingsPlace.Shared;

        // One day of a month, when it's chosen: only that day is asked of the parts.
        app.MapGet("/calendar/day", (string? day) => new RazorComponentResult<Components.CalendarPiece>(new { Day = day })).RequireAuthorization(Policies.Member);

        app.MapPost("/calendar/sharing", async ([FromForm] string id, [FromForm] int sharing, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.ShareCalendarAsync(id, (Contracts.Home.V1.CalendarSharing)sharing, ct);
                return Results.LocalRedirect($"/calendar/calendars?saved={Uri.EscapeDataString(id)}#s-{Uri.EscapeDataString(id)}");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect($"/calendar/calendars?error={Uri.EscapeDataString(ex.Message)}");
            }
        });

        app.MapCalendarShown();

        // Nothing chosen follows the household.
        app.MapPost("/calendar/weeks", async ([FromForm] string? day, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.ChooseYourSettingAsync(HouseWeeks.Setting.Id, string.IsNullOrEmpty(day) ? null : day, ct);
                return Results.LocalRedirect("/calendar/calendars?weeks=saved#weeks");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect($"/calendar/calendars?error={Uri.EscapeDataString(ex.Message)}");
            }
        });

        app.MapPost("/calendar/add", async ([FromForm] string? address, [FromForm] string? name, [FromForm] int sharing, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                var added = await api.AddCalendarAsync(address ?? "", name ?? "", (Contracts.Home.V1.CalendarSharing)sharing, ct);
                return Results.LocalRedirect($"/calendar/calendars?added={Uri.EscapeDataString(added.Id)}#c-{Uri.EscapeDataString(added.Id)}");
            }
            catch (ApiValidationException ex)
            {
                // Not with what was typed: an address is as good as its calendar's password, and this one would be in the browser's history.
                return Results.LocalRedirect($"/calendar/calendars?refused={Uri.EscapeDataString(ex.Message)}#add");
            }
        });
        app.MapPost("/calendar/remove", async ([FromForm] string id, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.RemoveCalendarAsync(id, ct);
                return Results.LocalRedirect("/calendar/calendars#yours");
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect($"/calendar/calendars?error={Uri.EscapeDataString(ex.Message)}");
            }
        });

        // This phone's or computer's own. What's theirs everywhere needs no choice of its own, so it follows them if they change that.
        app.MapPost("/theme", ([FromForm] string? theme, ISettings settings, HttpContext http) =>
        {
            // Nothing said is from a page opened before "auto" was.
            var chosen = HouseSettings.Theme.Read(theme) ?? "auto";
            if (chosen == settings.Get(HouseSettings.Theme, Whom.Person(http.User))) http.Response.Cookies.Delete(HouseSettings.Theme.Cookie!);
            else http.Response.Cookies.Append(HouseSettings.Theme.Cookie!, chosen, new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax });
            return Results.LocalRedirect(ComeBack.To(http));
        }).RequireAuthorization(anyone).WithMetadata(new BeforeSayingWhoAttribute());

        if (FoyerAuthOptions.IsOwnProvider(app.Configuration))
        {
            // Public on purpose: Foyer's own cookie may be over while the account's isn't, and asked to sign in first, they'd be signed straight back in. A form's token is for whoever had that cookie, so
            // by itself it can't be asked for.
            var at = Accounts.AccountsSetup.PublicAddress(app.Configuration).GetLeftPart(UriPartial.Authority);
            app.MapPost("/signout", async (HttpContext http, IAntiforgery antiforgery) =>
            {
                if (http.Request.Headers["Sec-Fetch-Site"] == "same-origin" || http.Request.Headers.Origin == at || await antiforgery.IsRequestValidAsync(http)) await SignOutAsync(http);
                else http.Response.StatusCode = StatusCodes.Status400BadRequest;
            }).AllowAnonymous().WithMetadata(new BeforeSayingWhoAttribute());
        }
        else app.MapPost("/signout", ([FromForm(Name = "__RequestVerificationToken")] string? _, HttpContext http) => SignOutAsync(http)).RequireAuthorization(anyone).WithMetadata(new BeforeSayingWhoAttribute());

        // The number on the bell: what the page behind it lists. The page doesn't wait for it.
        app.MapGet("/attention/count", async (HomeClient api, HttpContext http, CancellationToken ct) =>
        {
            var (look, asks) = (api.AttentionAsync(ct), api.AssistantAsksAsync(ct));
            await Task.WhenAll(look, asks);
            var toAnswer = http.User.IsAdult() ? SignInsToCheck.For(await api.PeopleAsync(ct)).Count + (await api.MergesToAnswerAsync(ct)).Count : 0;
            return Results.Content((await look).Items.Count + (await asks).Count + toAnswer is > 0 and var n ? $"<b>{n}<span class=\"unseen\"> waiting</span></b>" : "", "text/html");
        });

        // Each form says what its page showed, so "Clear all" never takes something that has come since.
        app.MapPost("/attention/clear", async ([FromForm] string[]? key, [FromForm] bool? all, HomeClient api, CancellationToken ct) =>
        {
            if (key is { Length: > 0 }) await api.ClearAttentionAsync(key, all == true, ct);
            return Results.LocalRedirect("/attention");
        }).RequireAuthorization(Policies.Member);

        app.MapPost("/attention/put-back", async ([FromForm] string[]? key, HomeClient api, CancellationToken ct) =>
        {
            if (key is { Length: > 0 }) await api.PutBackAttentionAsync(key, ct);
            return Results.LocalRedirect("/attention");
        }).RequireAuthorization(Policies.Member);

        // Something they were told: a post, because opening it takes it off the list, and a link would be fetched ahead of the tap.
        app.MapPost("/attention/open", async ([FromForm] string? key, HomeClient api, CancellationToken ct) =>
            Results.LocalRedirect(key is { Length: > 0 } && await api.OpenAttentionAsync(key, ct) is { Length: > 0 } path ? path : "/attention")).RequireAuthorization(Policies.Member);

        // The same, tapped on the phone: js/sw.js opens the page itself, and says so here. JSON, which no other site can post without asking first, so it needs no token.
        app.MapPost("/attention/opened", async (Tapped tapped, HomeClient api, CancellationToken ct) =>
        {
            if (tapped.Key is { Length: > 0 } key) await api.OpenAttentionAsync(key, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.Member);

        // What's still on their list, for js/foyer.js to put away what the phone shows of the rest.
        app.MapGet("/attention/listed", async (HomeClient api, CancellationToken ct) => Results.Json((await api.AttentionAsync(ct)).Items.Select(i => i.Key))).RequireAuthorization(Policies.Member);

        // The service worker, with this build and every part's files written in (js/sw.js). It's asked about each time.
        app.MapGet("/sw.js", async (Assets assets, ISettings settings, ModuleSet modules, PartsStore store, TimeProvider clock, BuildId build, HttpContext http, CancellationToken ct) =>
        {
            var all = await store.AllAsync(ct);
            http.Response.Headers.CacheControl = "no-cache";
            string[] files = [.. ((string[])["offline.html", "css/foyer.css", "js/htmx.min.js", "js/offline.js", "js/lumen.js", "js/foyer.js", "js/notifications.js", "fonts/atkinson-hyperlegible-next.woff2", "icons/icon-192.png", "icons/favicon-32.png"]).Select(f => $"{Assets.ShellPath}/{f}"), "/manifest.webmanifest"];
            return Results.Text(assets.Read("js/sw.js").Replace("__BUILD__", build.Value, StringComparison.Ordinal)
                .Replace("__SLOW__", ((int)settings.Get(ServerSettings.SavedPageAfter).TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__PARTS__", System.Text.Json.JsonSerializer.Serialize(modules.Known.Where(m => m.Worker is not null && all.TryGetValue(m.Id, out var p) && p.On).Select(m => new
                {
                    at = assets.Url(m.Worker!), root = $"/{m.Id}/", files = all[m.Id].Files,
                    here = modules.Here.Any(h => h.Info.Id == m.Id) || clock.GetUtcNow() - all[m.Id].SeenAt <= store.Silence,
                })), StringComparison.Ordinal)
                .Replace("__FILES__", System.Text.Json.JsonSerializer.Serialize(files), StringComparison.Ordinal), "text/javascript");
        }).AllowAnonymous();

        app.MapGet("/manifest.webmanifest", async (Assets assets, ModuleSet modules, PartsStore store, CancellationToken ct) =>
        {
            // The browser asks without saying who for. A part that's off has none; one closed to whoever presses it answers as its address does, and
            // one only for those let in isn't mentioned.
            var all = await store.AllAsync(ct);
            object[] shortcuts = [.. modules.Known.Where(m => all.TryGetValue(m.Id, out var p) && p.On && !p.LetInOnly).SelectMany(m => m.Shortcuts ?? []).Select(s => new { name = s.Name, url = s.Path })];
            return Results.Json(new
        {
            name = "Foyer", short_name = "Foyer", id = "/", start_url = "/", scope = "/", display = "standalone",
            // A link goes to the window that's open, which asks before it leaves something half done (js/foyer.js). "navigate-existing" would take the page from under it. The same for everyone: the browser
            // asks for this without saying who for, and keeps it.
            launch_handler = new { client_mode = new[] { "focus-existing", "auto" } }, background_color = "#f3f5f4", theme_color = "#f3f5f4",
            icons = new object[]
            {
                new { src = assets.Url("/_foyer/icons/icon-192.png"), sizes = "192x192", type = "image/png" },
                new { src = assets.Url("/_foyer/icons/icon-512.png"), sizes = "512x512", type = "image/png" },
                new { src = assets.Url("/_foyer/icons/icon-maskable.png"), sizes = "512x512", type = "image/png", purpose = "maskable" },
            },
            share_target = modules.Known.FirstOrDefault(m => m.SharedTo is not null) is { SharedTo: { } to } ? new { action = to, method = "GET", @params = new { title = "title", text = "text", url = "url" } } : null,
            shortcuts = shortcuts.Length > 0 ? shortcuts : null,
        }, new System.Text.Json.JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }, contentType: "application/manifest+json");
        }).AllowAnonymous();
    }

    /// <summary>An answer to a merge that waits, and back to where it was given.</summary>
    private static async Task<IResult> AnswerAsync(string? from, Func<Task> answer)
    {
        var page = from == "attention" ? "/attention" : "/people/same";
        try
        {
            await answer();
            return Results.LocalRedirect(page);
        }
        catch (ApiValidationException ex)
        {
            return Results.LocalRedirect(page + "?error=" + Uri.EscapeDataString(ex.Message));
        }
    }

    /// <summary>One of the forms of "Are these the same people?", and back to it.</summary>
    private static async Task<IResult> SameAsync(string? one, string? two, Func<Task<string>> save)
    {
        if (string.IsNullOrEmpty(one) || string.IsNullOrEmpty(two)) return Results.LocalRedirect("/people/same?error=" + Uri.EscapeDataString("Choose who it is."));
        try
        {
            return Results.LocalRedirect("/people/same?done=" + await save());
        }
        catch (ApiValidationException ex)
        {
            return Results.LocalRedirect("/people/same?error=" + Uri.EscapeDataString(ex.Message));
        }
    }

    private sealed record Tapped(string? Key);

    /// <summary>The page the weather's forms are on, still with its way back to setup if that's where they came from.</summary>
    private static string PlacePage(string said, bool? setup)
    {
        var query = string.Join('&', new[] { said, setup == true ? "setup=true" : "" }.Where(q => q.Length > 0));
        return "/weather/place" + (query.Length > 0 ? "?" + query : "");
    }
}
