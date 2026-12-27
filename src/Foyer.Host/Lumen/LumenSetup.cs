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
        services.AddScoped<LumenCalls>();
        services.AddScoped<LumenWriter>();
        // Straight to the one address, and nowhere it says to go next. How long it may be quiet is Gateway's to say.
        services.AddHttpClient(Gateway.Client, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
            .RemoveAllLoggers();
    }

    /// <summary>What a conversation's page asks for and sends, but for the question itself.</summary>
    public static void MapLumenEndpoints(this WebApplication app)
    {
        app.MapGet("/lumen/{id:guid}/answer", (Guid id) => new RazorComponentResult<LumenAnswer>(new { Id = id.ToString() })).RequireAuthorization(Policies.Member);
        app.MapPost("/lumen/again", ([FromForm] string id, HomeClient api, CancellationToken ct) => ThenAsync(id, () => api.AskLumenAsync(new() { ConversationId = id, Again = true }, ct))).RequireAuthorization(Policies.Member);
        app.MapPost("/lumen/draft", ([FromForm] string id, [FromForm] string draft, [FromForm] string? answer, HomeClient api, CancellationToken ct) =>
            ThenAsync(id, () => api.AnswerLumenDraftAsync(draft, answer == "yes", ct), "&draft=" + Uri.EscapeDataString(draft))).RequireAuthorization(Policies.Member);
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

    private static async Task<IResult> ThenAsync(string id, Func<Task> act, string and = "")
    {
        if (!Guid.TryParse(id, out var talk)) return Results.NotFound();
        var said = "";
        try
        {
            await act();
        }
        catch (ApiValidationException e)
        {
            // Foyer's own words, with nothing of the question in them.
            said = "&said=" + Uri.EscapeDataString(e.Message);
        }

        return Results.LocalRedirect($"/lumen/{talk}?then=1{and}{said}");
    }
}
