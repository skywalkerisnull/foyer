using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;
using Tablinum.Mcp;
using Tablinum.Things;
using Tablinum.Upkeep;
using Tablinum.Web;

namespace Tablinum;

/// <summary>The things in the house, their papers and their upkeep.</summary>
public sealed class TablinumModule : IModule, IHasCard
{
    public const string Id = "tablinum";

    public ModuleInfo Info { get; } = new(Id, "Tablinum", "Things and papers", "tablinum", "var(--t-tablinum)",
        [
            new("/tablinum/things", "Things", "box"),
            new("/tablinum/papers", "Papers", "book"),
            new("/tablinum/upkeep", "Upkeep", "tool", ["/tablinum/trades"]),
            new("/tablinum/consumables", "Consumables", "cart"),
        ],
        [], Stylesheets: ["/tablinum/_assets/css/tablinum.css"], Scripts: ["/tablinum/_assets/js/tablinum.js"], Notifications: Reminders.All, Permissions: TablinumPermissions.All, AboutPeople: true);

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(TablinumModule).Assembly, "assets");
    public Type Card => typeof(Web.HomeCard);
    public IReadOnlyList<Type> Tools => HouseGuide.Tools;
    public string ToolsGuide => HouseGuide.Text;

    public void AddClient(IServiceCollection services, IConfiguration configuration) => services.AddFoyerApiClient<TablinumClient>(configuration);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<TablinumDbContext>(Id);
        services.AddSingleton<HomeClock>();
        // A file and what's said of it, for an app that speaks gRPC; over HTTP the service's own limit says no more kindly.
        services.AddGrpc().AddServiceOptions<PaperGrpcService>(o => o.MaxReceiveMessageSize = PaperFiles.MaxBytes + 4096);
        services.AddScoped<IAttention, HouseAttention>();
        services.AddScoped<IAboutPeople, HousePeople>();
        services.AddScoped<IDates, HouseDates>();
        services.AddScoped<ISearch, HouseSearch>();
        services.AddScoped<ReminderRound>();
        services.AddHostedService<ReminderWorker>();
        AddClient(services, configuration);
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<ThingGrpcService>();
        routes.MapGrpcService<PaperGrpcService>().TwoAtATime();
        routes.MapGrpcService<UpkeepGrpcService>();
        routes.MapGrpcService<ConsumableGrpcService>();
        routes.MapGrpcService<TradeGrpcService>();
        routes.MapPageEndpoints();
    }

    public Task MigrateAsync(IServiceProvider services, CancellationToken ct) => ModuleDatabase.MigrateAsync<TablinumDbContext>(services, ct);
}
