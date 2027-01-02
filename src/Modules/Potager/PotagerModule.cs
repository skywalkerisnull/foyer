using Microsoft.Extensions.FileProviders;
using Potager.Api;
using Potager.Data;
using Potager.Links;
using Potager.Mcp;
using Potager.Notifications;
using Potager.Rules;
using Potager.Web;

namespace Potager;

/// <summary>The garden: what grows where, what to do in it now, and what was picked.</summary>
public sealed class PotagerModule : IModule, IHasCard
{
    public const string Id = "potager";

    public ModuleInfo Info { get; } = new(Id, "Potager", "Garden", "potager", "light-dark(#9ccc4f,#a8d65c)",
        [
            new("/potager/garden", "Garden", "potager", ["/potager/beds", "/potager/plantings", "/potager/supports", "/potager/grounds"]),
            new("/potager/jobs", "Jobs", "check", ["/potager/chores"], Badge: "/potager/_parts/jobs"),
            new("/potager/plants", "Plants", "book", ["/potager/seeds"]),
            new("/potager/harvests", "Harvests", "box"),
            new("/potager/spray", "Spray", "spray", Feature: Switches.Spraying),
        ],
        [], Scripts: ["/potager/_assets/waits.js", "/potager/_assets/map.js"], Stylesheets: ["/potager/_assets/potager.css"], Worker: "/potager/_assets/worker.js", Notifications: [ReadyNotices.Kind, FillNotices.Kind, FrostNotices.Kind, SowNotices.Kind, SprayNotices.Kind, ChoreNotices.Before, ChoreNotices.Kind], Permissions: PotagerPolicies.All, Settings: GardenSettings.All, Switches: Switches.All, OnADay: [new("A garden chore", "/potager/chores/new", PotagerPolicies.Plan)],
        Calendar: new("Garden chores, what will be ready to pick, and the last days to plant"),
        Plain: new("Garden", "What’s growing where, when to sow and water, and the week’s jobs."), AboutPeople: true);

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(PotagerModule).Assembly, "assets");

    public Type Card => typeof(Web.Parts.HomeCard);

    public IReadOnlyList<Type> Tools => [typeof(GardenTools), typeof(SeedTools), typeof(MapTools), typeof(SupportTools), typeof(BoxTools), typeof(SprayTools), typeof(GroundTools), typeof(ChoreTools)];
    public string ToolsGuide => GardenTools.Guide;

    public void AddClient(IServiceCollection services, IConfiguration configuration) => services.AddFoyerApiClient<PotagerClient>(configuration);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<PotagerDbContext>(PotagerDbContext.Schema);
        services.AddSingleton<GardenClock>();
        services.AddScoped<Gardeners>();
        services.AddScoped<SignInRows>();
        services.AddScoped<IBeginsAHome, StartingPlants>();
        services.AddScoped<Boxes>();
        services.AddScoped<Sprayings>();
        services.AddScoped<Chores>();
        services.AddScoped<SprayWeather>();
        services.AddScoped<GardenConditions>();
        services.AddScoped<Frosts>();
        services.AddScoped<Supports>();
        services.AddScoped<ReadyNotices>();
        services.AddScoped<PantryHeldBack>();
        services.AddScoped<FillNotices>();
        services.AddScoped<FrostNotices>();
        services.AddScoped<SowNotices>();
        services.AddScoped<SprayNotices>();
        services.AddScoped<ChoreNotices>();
        services.AddHostedService<NoticeWorker>();
        services.AddOtherPartClient<MisePantry>(configuration, TimeSpan.FromSeconds(Rules.GardenSettings.PantryWait.Most));
        services.AddScoped<ISearch, GardenSearch>();
        services.AddScoped<IAttention, GardenAttention>();
        services.AddScoped<IDates, GardenDates>();
        services.AddScoped<ISetup, GardenSetup>();
        services.AddScoped<IMovesHome, GardenMove>();
        services.AddScoped<ISaysWhatChanges, WickingOff>();
        services.AddScoped<IAboutPeople, GardenPeople>();
        AddClient(services, configuration);
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<GardenGrpcService>();
        routes.MapGrpcService<BedGrpcService>();
        routes.MapGrpcService<PlantGrpcService>();
        routes.MapGrpcService<PlantingGrpcService>();
        routes.MapGrpcService<SeedGrpcService>();
        routes.MapGrpcService<SupportGrpcService>();
        routes.MapGrpcService<JobGrpcService>();
        routes.MapGrpcService<WickingGrpcService>();
        routes.MapGrpcService<HarvestGrpcService>();
        routes.MapGrpcService<SprayGrpcService>();
        routes.MapGrpcService<GroundGrpcService>();
        routes.MapGrpcService<ChoreGrpcService>();
        routes.MapGardenEndpoints();
    }

    public async Task MigrateAsync(IServiceProvider services, CancellationToken ct)
    {
        await ModuleDatabase.MigrateAsync<PotagerDbContext>(services, ct);
        await ModuleDatabase.InTurnAsync(services, async () =>
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SignInRows>().FillAsync(scope.ServiceProvider.GetRequiredService<IPeople>(), ct);
        }, ct);
    }
}

public static class PotagerPolicies
{
    public const string Plan = "potager.plan";
    public const string Jobs = "potager.jobs";
    public const string Harvests = "potager.harvests";
    public const string Spray = "potager.spray";

    public static IReadOnlyList<Permission> All { get; } =
    [
        new(Plan, "Look after the garden", "Add and change beds, lawns, plants, what's planted and your own chores."),
        new(Jobs, "Tick off garden jobs", "Watering, feeding, sowing, picking and your own chores.", Everyone: true),
        new(Harvests, "Record what's picked", "And put it in Mise's pantry.", Everyone: true),
        new(Spray, "Look after spraying", "What was sprayed and when, and the list of what you spray, from its labels. Anyone here sees both, and when the weather looks suitable."),
    ];
}
