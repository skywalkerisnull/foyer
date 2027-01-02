using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Tablinum.Bins;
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
            new("/tablinum/upkeep", "Upkeep", "tool", ["/tablinum/trades", "/tablinum/low", "/tablinum/bins"]),
            new("/tablinum/consumables", "Consumables", "cart"),
        ],
        ["bins.v1"], Stylesheets: ["/tablinum/_assets/css/tablinum.css", "/tablinum/_assets/css/bins.css"], Scripts: ["/tablinum/_assets/js/waits.js", "/tablinum/_assets/js/tablinum.js", "/tablinum/_assets/js/bins.js"], Worker: "/tablinum/_assets/js/worker.js", Notifications: Reminders.All, Permissions: TablinumPermissions.All, Settings: TablinumSettings.All, OnADay: [new("A job around the house", "/tablinum/upkeep/new", TablinumPermissions.Upkeep)],
        Calendar: new("Jobs, booked visits and warranties that end", [new(BinSettings.OnCalendar, "Bins")]),
        Plain: new("House", "Appliances and their papers, jobs that come round, and who to call."), AboutPeople: true);

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(TablinumModule).Assembly, "assets");
    public Type Card => typeof(Web.HomeCard);
    public IReadOnlyList<Type> Tools => HouseGuide.Tools;
    public string ToolsGuide => HouseGuide.Text;

    public void AddClient(IServiceCollection services, IConfiguration configuration)
    {
        services.AddFoyerApiClient<TablinumClient>(configuration);
        services.AddFoyerApiClient<BinClient>(configuration);
    }

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<TablinumDbContext>(Id);
        services.AddSingleton<HomeClock>();
        // The largest that could be chosen, and what's said of it: fixed as Foyer starts. The service refuses one over what was chosen, more kindly.
        services.AddGrpc().AddServiceOptions<PaperGrpcService>(o => o.MaxReceiveMessageSize = TablinumSettings.PaperSize.Most + 4096);
        // Saying a battery is low answers with a job, as it lists them.
        services.AddScoped<UpkeepGrpcService>();
        services.AddScoped<IAttention, HouseAttention>();
        services.AddScoped<IAboutPeople, HousePeople>();
        services.AddScoped<IDates, HouseDates>();
        services.AddScoped<ISetup, HouseSetup>();
        services.AddScoped<IMovesHome, HouseMove>();
        services.AddScoped<ISearch, HouseSearch>();
        services.AddScoped<ReminderRound>();
        services.AddScoped<BinReader>();
        services.AddScoped<BinRound>();
        services.AddScoped<BinParts>();
        services.AddHostedService<ReminderWorker>();
        AddClient(services, configuration);
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<ThingGrpcService>();
        routes.MapGrpcService<PaperGrpcService>().AFewAtATime(routes.ServiceProvider.GetRequiredService<ISettings>());
        routes.MapGrpcService<UpkeepGrpcService>();
        routes.MapGrpcService<RoomGrpcService>();
        routes.MapGrpcService<ConsumableGrpcService>();
        routes.MapGrpcService<TradeGrpcService>();
        routes.MapGrpcService<BinGrpcService>();
        routes.MapPageEndpoints();
        routes.MapBinEndpoints();
    }

    public IReadOnlyList<KeptBack> KeptBack { get; } = [new("papers", "Worked out from the paper itself, to tell one that’s here already.", "sha256")];

    public Task MigrateAsync(IServiceProvider services, CancellationToken ct) => ModuleDatabase.MigrateAsync<TablinumDbContext>(services, ct);
}
