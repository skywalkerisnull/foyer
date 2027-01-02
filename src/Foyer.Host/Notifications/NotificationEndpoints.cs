using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Notifications;

/// <summary>The notifications page's posts. Each comes back to the page saying what happened; the choices, sent by htmx as they change, answer with that line alone.</summary>
internal static class NotificationEndpoints
{
    private const string Page = "/notifications";

    public static void MapNotificationEndpoints(this WebApplication app)
    {
        app.MapPost(Page + "/choices", async Task<IResult> (HttpContext http, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) =>
        {
            var on = form["on"].ToHashSet(StringComparer.Ordinal);
            var kinds = form["kind"].OfType<string>().Distinct(StringComparer.Ordinal).Select(k =>
            {
                var setting = new NotificationKindSetting { Kind = k, Enabled = on.Contains(k) };
                if (int.TryParse(form["days:" + k], out var days) && form["time:" + k] is [{ Length: > 0 } time]) setting.Lead = new() { DaysBefore = days, Time = time };
                return setting;
            });
            var problem = await ProblemAsync(() => api.ChooseAsync(kinds, ct));
            return http.Request.Headers.ContainsKey("HX-Request") ? Results.Text(problem ?? NotificationText.Done("saved", null, null)!, "text/plain") : Back(problem is null ? "saved" : null, problem);
        });

        // The browser's subscription, posted by js/notifications.js once the phone has said yes. The API sees this page calling, not the phone, so it's named here.
        app.MapPost(Page + "/devices", async (HttpContext http, [FromForm] string? endpoint, [FromForm] string? p256dh, [FromForm] string? auth, [FromForm] bool? setup, HomeClient api, CancellationToken ct) =>
            Back("on", await ProblemAsync(() => api.AddDeviceAsync(new PushDevice { Endpoint = endpoint ?? "", P256Dh = p256dh ?? "", Auth = auth ?? "", Label = PushEndpoints.LabelFor(http.Request.Headers.UserAgent, endpoint ?? "") }, ct)), setup));

        app.MapPost(Page + "/devices/{id}/on", async (string id, [FromForm] bool on, HomeClient api, CancellationToken ct) =>
            Back(on ? "resumed" : "off", await ProblemAsync(() => api.ChangeDeviceAsync(id, on, null, ct)))).WithMetadata(new OnlyReadsAttribute("Their own phone, to leave alone."));

        app.MapPost(Page + "/devices/{id}/remove", async (string id, [FromForm] IFormCollection _, HomeClient api, CancellationToken ct) =>
            Back("removed", await ProblemAsync(() => api.RemoveDeviceAsync(id, ct)))).WithMetadata(new OnlyReadsAttribute("Their own phone, to leave alone."));

        app.MapPost(Page + "/test", async Task<IResult> ([FromForm] bool? setup, HomeClient api, CancellationToken ct) =>
        {
            SendTestNotificationResponse? sent = null;
            var problem = await ProblemAsync(async () => sent = await api.TestAsync(ct));
            return problem is null ? Results.Redirect($"{PageOf(setup)}?done=test&sent={sent!.Delivered}&failed={sent.Failed}") : Back(null, problem, setup);
        });

        // "Send to my phone", and to someone else's. A refusal is error=, which a phone sending it later understands (SentChanges).
        app.MapPost("/send", async ([FromForm] string? page, [FromForm] string[]? device, [FromForm] bool? choosing, [FromForm] string? person, HomeClient api, CancellationToken ct) =>
        {
            var back = "/send?page=" + Uri.EscapeDataString(page ?? "");
            SendPageResponse? sent = null;
            string? problem;
            try
            {
                problem = choosing == true && device is not { Length: > 0 } ? "Choose which to send it to." : await ProblemAsync(async () => sent = await api.SendPageAsync(page ?? "", device ?? [], person, ct), person is null ? "That device isn't there any more." : "They can't be sent that page.");
            }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                problem = "That's a lot of pages sent in a short time. Wait a while, then try again.";
            }

            if (problem is null && person is null && sent!.Delivered == 0) problem = "It didn't reach your phone. It's under the bell there. If this goes on, turn notifications on again on the phone.";
            return Results.Redirect(back + (problem is null ? "&done=" + Uri.EscapeDataString(person ?? "you") : "&error=" + Uri.EscapeDataString(problem)));
        }).RequireAuthorization(Policies.Member);
    }

    private static async Task<string?> ProblemAsync(Func<Task> action, string gone = "That device isn't there any more.")
    {
        try
        {
            await action();
            return null;
        }
        catch (ApiValidationException e)
        {
            return e.Fields.Count > 0 ? string.Join(" ", e.Fields.Values) : e.Message;
        }
        catch (ApiNotFoundException)
        {
            return gone;
        }
    }

    /// <summary>Back to the page it's from: setup has the same two forms on its own.</summary>
    private static string PageOf(bool? setup) => setup == true ? "/setup/phone" : Page;

    private static IResult Back(string? done, string? problem, bool? setup = null) => Results.Redirect(
        problem is not null ? $"{PageOf(setup)}?problem={Uri.EscapeDataString(problem.Length > 300 ? problem[..300] : problem)}" : $"{PageOf(setup)}?done={done}");
}
