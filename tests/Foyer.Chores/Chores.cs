using System.Collections.Concurrent;
using System.Security.Claims;
using Foyer.Chores.V1;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Chores;

/// <summary>Jobs about the house: a part with features (ADR-0012), one of them for each child. Only in tests that ask for it.</summary>
public sealed class ChoresPart : IModule
{
    public const string Rota = "chores.rota", Stars = "chores.stars";
    public static NotificationKind Turn { get; } = new("turn", "It's your turn", "On the day.", Feature: Rota);

    public ModuleInfo Info { get; init; } = new("chores", "Chores", "Jobs", "list", "#b7e0f5",
        [new("/chores/jobs", "Jobs", "list"), new("/chores/rota", "Rota", "week", Feature: Rota)], [], Notifications: [Turn], Permissions: [new("chores.change", "Change the rota", "Whose turn it is.")],
        Switches: [new(Rota, "Rota", "Whose turn it is.", ForEach: true), new(Stars, "Stars", "For a job done well.", On: false)], Calendar: new("Whose turn it is"));

    /// <summary>With one that goes with the rota, and is asked about with the stars before either is changed. Only where a test wants it.</summary>
    public static ChoresPart Asking(Func<ChangeAsked, CancellationToken, Task<WhatChanges?>>? says = null)
    {
        var part = new ChoresPart();
        return new()
        {
            Info = part.Info with { Settings = [Most], Switches = [.. part.Info.Switches!.Select(s => s.Id == Stars ? s with { AsksFirst = true } : s)] },
            Says = says ?? ((_, _) => Task.FromResult<WhatChanges?>(null)),
        };
    }

    public static Setting<int> Most { get; } = Setting.Number("chores.most", "Chores:Most", "Most jobs", "For each child in a day.", 3, 1, 9) with { Lowest = SettingLevel.Subject, Feature = Rota, AsksFirst = true };
    public Func<ChangeAsked, CancellationToken, Task<WhatChanges?>> Says { get; init; } = (_, _) => Task.FromResult<WhatChanges?>(null);

    /// <summary>What its database would say.</summary>
    public ConcurrentQueue<string> Turns { get; } = new(["Robin: dishes"]);
    /// <summary>What it has to settle in setup. None, unless a test gives it some.</summary>
    public List<SetupStep> ToSettle { get; } = [];
    public List<FeatureSubject> Children { get; } = [new("1", "Robin"), new("2", "Juno")];

    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton(this).AddSingleton<IFeatureSubjects, WhoIsThere>().AddSingleton<IDates, Days>().AddSingleton<ISaysWhatChanges, WhatItDoes>().AddSingleton<ISetup, Settling>();

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<ChoresApi>();
        // What a part asks for itself, by the id given.
        routes.MapGet("/v1/on", (string feature, string? child, IFeatures features) => child is null ? features.On(feature) : features.On(feature, child));
        routes.MapGet("/v1/stars", [NeedsFeature(Stars)] () => "3");
        routes.MapPost("/v1/gone", async (string child, IFeatureChoices choices, CancellationToken ct) =>
        {
            Children.RemoveAll(c => c.Id == child);
            await choices.ForgetAsync("chores", child, ct);
        });
        routes.MapPost("/rota/add", [NeedsFeature(Rota)] ([FromForm] string text) =>
        {
            Turns.Enqueue(text);
            return Results.LocalRedirect("/chores/jobs");
        });
    }

    private sealed class WhoIsThere(ChoresPart part) : IFeatureSubjects
    {
        public string Module => "chores";
        public string Noun => "child";
        public Task<IReadOnlyList<FeatureSubject>> GetAsync(ClaimsPrincipal user, CancellationToken ct) => Task.FromResult<IReadOnlyList<FeatureSubject>>([.. part.Children]);
    }

    private sealed class Settling(ChoresPart part) : ISetup
    {
        public string Module => "chores";
        public Task<IReadOnlyList<SetupStep>> GetAsync(ClaimsPrincipal user, CancellationToken ct) => Task.FromResult<IReadOnlyList<SetupStep>>([.. part.ToSettle]);
    }

    private sealed class WhatItDoes(ChoresPart part) : ISaysWhatChanges
    {
        public string Module => "chores";
        public Task<WhatChanges?> GetAsync(ChangeAsked change, ClaimsPrincipal user, CancellationToken ct) => part.Says(change, ct);
    }

    private sealed class Days : IDates
    {
        public string Module => "chores";
        public Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DatedItem>>([new(first, null, "Robin's turn", "Dishes", "/chores/rota", Rota), new(first, null, "Bin night", "", "/chores/jobs")]);
    }
}

public sealed class ChoresApi(ChoresPart part) : ChoresService.ChoresServiceBase
{
    [NeedsFeature(ChoresPart.Rota)]
    public override Task<ListTurnsResponse> ListTurns(ListTurnsRequest request, ServerCallContext context) => Task.FromResult(new ListTurnsResponse { Turns = { part.Turns } });

    [NeedsFeature(ChoresPart.Rota), Authorize(Policy = "chores.change")]
    public override Task<AddTurnResponse> AddTurn(AddTurnRequest request, ServerCallContext context)
    {
        part.Turns.Enqueue(request.Text);
        return Task.FromResult(new AddTurnResponse());
    }
}
