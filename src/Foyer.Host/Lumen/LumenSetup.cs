using Foyer.Host.Components;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Lumen;

/// <summary>Lumen (ADR-0011), in the front only.</summary>
internal static class LumenSetup
{
    public static void AddLumen(this IServiceCollection services, IReadOnlyList<IModule> catalogue)
    {
        services.AddSingleton(catalogue);
        services.AddSingleton<Gateway>();
        services.AddSingleton<Answers>();
        services.AddSingleton<LumenSubjects>();
        services.AddScoped<LumenCalls>();
        services.AddScoped<LumenWriter>();
        services.AddScoped<IDueWork, UnfinishedAnswers>();
        // Straight to the one address, and nowhere it says to go next. How long it may be quiet is Gateway's to say.
        services.AddHttpClient(Gateway.Client, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler { ConnectCallback = HomeAddress.Connect(() => sp.GetRequiredService<IConfiguration>()[HomeAddress.FromPage("gateway")] == "true", () => HomeAddress.Ours(sp.GetRequiredService<IConfiguration>())), AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
            .RemoveAllLoggers();
    }

    /// <summary>What a conversation's page asks for and sends, but for the question itself.</summary>
    public static void MapLumenEndpoints(this WebApplication app)
    {
        app.MapGet("/lumen/{id:guid}/answer", (Guid id) => new RazorComponentResult<LumenAnswer>(new { Id = id.ToString() })).RequireAuthorization(Policies.Member);
        // The yes Settings takes, for one who's at Lumen when it's wanted: the same call, and as much told first. Then back to what they were going to ask.
        app.MapPost("/lumen/agree", async ([FromForm] string part, [FromForm] string to, [FromForm] IFormCollection form, HomeClient api, CancellationToken ct) =>
        {
            var said = "";
            try
            {
                await api.AgreeToRecipientAsync(part, to, true, form["uses"].OfType<string>(), ct);
            }
            catch (ApiValidationException)
            {
                said = "&said=" + LumenSays.CodeOf(LumenSays.Gone);
            }
            catch (Exception e) when (e is ApiForbiddenException or ApiNotFoundException)
            {
                said = "&said=" + LumenSays.CodeOf(LumenSays.NotYours);
            }

            return Results.LocalRedirect(AskLumen.To(part, form["about"].ToString(), form["text"].ToString()) + said);
        }).RequireAuthorization(Policies.Adult);
        app.MapPost("/lumen/again", ([FromForm] string id, HomeClient api, CancellationToken ct) => ThenAsync(id, async () =>
        {
            await api.AskLumenAsync(new() { ConversationId = id, Again = true }, ct);
            return "";
        })).RequireAuthorization(Policies.Member);
        app.MapPost("/lumen/draft", ([FromForm] string id, [FromForm] string draft, [FromForm] string? answer, HomeClient api, CancellationToken ct) =>
            ThenAsync(id, async () => (await api.AnswerLumenDraftAsync(draft, answer == "yes", ct)).Instead?.Id ?? draft, draft)).RequireAuthorization(Policies.Member);
        app.MapPost("/lumen/change", ([FromForm] string id, [FromForm] string draft, IFormCollection form, HomeClient api, CancellationToken ct) =>
            ThenAsync(id, async () => (await api.ChangeLumenDraftAsync(draft, form.Where(f => f.Key.StartsWith("f-", StringComparison.Ordinal)).ToDictionary(f => f.Key[2..], f => f.Value.ToString()), ct)).Instead?.Id ?? draft, draft)).RequireAuthorization(Policies.Member);
        app.MapPost("/lumen/delete", async ([FromForm] string id, HomeClient api, CancellationToken ct) =>
        {
            try
            {
                await api.DeleteLumenConversationAsync(id, ct);
            }
            catch (ApiNotFoundException)
            {
                // Deleted already, which is what was asked for.
            }

            return Results.LocalRedirect("/lumen");
        }).RequireAuthorization(Policies.Member);
    }

    /// <param name="act">Does it, and says which draft the page should open at.</param>
    private static async Task<IResult> ThenAsync(string id, Func<Task<string>> act, string draft = "")
    {
        if (!Guid.TryParse(id, out var talk)) return Results.NotFound();
        var said = "";
        try
        {
            draft = await act();
        }
        catch (ApiValidationException e)
        {
            said = "&said=" + LumenSays.CodeOf(e.Message);
        }

        return Results.LocalRedirect($"/lumen/{talk}?then=1{(draft.Length > 0 ? "&draft=" + Uri.EscapeDataString(draft) : "")}{said}");
    }
}
