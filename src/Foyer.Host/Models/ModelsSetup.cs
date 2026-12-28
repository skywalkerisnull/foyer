using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Lumen;
using Foyer.Host.Parts;

namespace Foyer.Host.Models;

/// <summary><see cref="IModels"/> in every container, and the front's door for those that aren't the front (ADR-0013).</summary>
internal static partial class ModelsSetup
{
    /// <summary>No part can be called this, so it's nobody's page.</summary>
    public const string Ask = "/_models/ask", State = "/_models/state";

    /// <summary>The longest question, as it's sent between containers.</summary>
    public const int MostBytes = 1_000_000;

    public static void AddModelsHere(this IServiceCollection services)
    {
        services.AddSingleton<IModelCount, CountInMemory>();
        services.AddSingleton<ModelDesk>();
        services.AddSingleton<IModels, ModelsHere>();
    }

    public static void AddModelsFromFront(this IServiceCollection services, IConfiguration configuration, ModuleSet modules)
    {
        // One that lists a use is told at once that it needs the front's address, not when somebody first asks.
        if (modules.Here.Any(m => m.Info.Models is { Count: > 0 })) _ = configuration.FrontAddress();
        services.AddSingleton<IModels, ModelsAtFront>();
        // Straight to the front, with nothing of the person's.
        services.AddHttpClient(ModelsAtFront.Client, c => (c.Timeout, c.MaxResponseContentBufferSize) = (ModelDesk.Longest + TimeSpan.FromSeconds(10), 8 << 20))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
            .RemoveAllLoggers();
    }

    /// <summary>
    /// Where a part's container puts its questions. Foyer is on the internet and so is this: without a proof only a container can make, it's an address there isn't, whoever is signed in.
    /// </summary>
    public static void MapModelsDoor(this WebApplication app)
    {
        app.MapPost(State, (HttpContext http, ModelProof proof, ModuleSet modules, ModelDesk desk) => AnswerAsync(http, proof, modules, async q => await desk.StateAsync(q.Use, q.Alone, http.RequestAborted))).AllowAnonymous().DisableAntiforgery();
        app.MapPost(Ask, (HttpContext http, ModelProof proof, ModuleSet modules, ModelDesk desk) => AnswerAsync(http, proof, modules, async q => await desk.AskAsync(q, http.RequestAborted))).AllowAnonymous().DisableAntiforgery();
    }

    private static async Task<IResult> AnswerAsync(HttpContext http, ModelProof proof, ModuleSet modules, Func<Question, Task<object>> answer)
    {
        // Before anything of it is read.
        if (http.Request.Headers[ModelProof.Header] is not [{ } header] || !proof.IsOne(header) || http.Request.ContentLength is not { } length || length is <= 0 or > MostBytes) return Results.NotFound();
        var body = new byte[length];
        await http.Request.Body.ReadExactlyAsync(body, http.RequestAborted);
        if (!proof.Take(header, http.Request.Path, body) || JsonSerializer.Deserialize<Question>(body, JsonSerializerOptions.Web) is not { } question || !IsForElsewhere(question.Use, modules)) return Results.NotFound();
        return Results.Json(await answer(question), JsonSerializerOptions.Web);
    }

    /// <summary>A part that's in this container asks here, so a question for one at the door is a mistake.</summary>
    private static bool IsForElsewhere(string use, ModuleSet modules) => modules.ModelUses.Any(u => u.Id == use && !ModuleSet.IsChat(u) && modules.Here.All(m => m.Info.Id != ModuleSet.PartOf(u)));

    /// <summary>One said to be two companies' isn't offered, and Settings only shows that it isn't there.</summary>
    public static void SayModelsInDoubt(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<ModuleSet>().IsFront) return;
        foreach (var alias in ModelList.InDoubt(app.Configuration)) InDoubt(app.Logger, alias, ModelList.Section, LumenOptions.SentToKey);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The model {Alias} isn't offered: {List} and {Default} say it sends to different recipients. Say one, and adults are asked to agree to it")]
    private static partial void InDoubt(ILogger log, string alias, string list, string @default);
}
