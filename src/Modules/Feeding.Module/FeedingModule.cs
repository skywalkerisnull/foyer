using Feeding.Data;
using Feeding.Module.Api;
using Feeding.Module.Auth;
using Feeding.Module.Mcp;
using Feeding.Module.Web;
using Feeding.Module.Web.Partials;
using Feeding.Services;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Npgsql;

namespace Feeding.Module;

/// <summary>Feeds, sleep, nappies and medicines, as a part of Foyer.</summary>
public sealed class FeedingModule : IModule, IHasCard
{
    public ModuleInfo Info { get; } = new("feeding", "Feeding", "Baby", "feeding", "light-dark(#ffb9a0,#ff9d7d)",
        [new("/feeding/today", "Today", "home"), new("/feeding/timeline", "Timeline", "list"), new("/feeding/charts", "Charts", "up"),
            new("/feeding/more", "More", "book", Covers: ["/feeding/solids", "/feeding/foods", "/feeding/meals", "/feeding/reactions", "/feeding/medicines", "/feeding/vitamin-d", "/feeding/sleep", "/feeding/observations", "/feeding/formula", "/feeding/camera", "/feeding/lumen"])], [], AdultsOnly: true,
        Stylesheets: ["/feeding/_assets/feeding.css"], Scripts: ["/feeding/_assets/feeding.js", "/feeding/_assets/waits.js", "/feeding/_assets/signalr.min.js", "/feeding/_assets/live.js", "/feeding/_assets/charts.js", "/feeding/_assets/foods.js", "/feeding/_assets/camera.js", "/feeding/_assets/lumen.js"], Worker: "/feeding/_assets/worker.js", Permissions: FeedingPolicies.All, Settings: LumenSettings.All);

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(FeedingModule).Assembly, "assets");

    public Type Card => typeof(HomeCard);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContextFactory<FeedingContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddFeedingCore();
        services.AddChangeSignal();
        services.AddSingleton<IRealTimeService, ModuleChanges>();
        services.AddSignalR();
        services.AddSingleton<Live>();
        services.AddSingleton<LiveChanges>();
        services.AddScoped<ZonedSession>();
        services.AddScoped<ITimezoneSessionService>(sp => sp.GetRequiredService<ZonedSession>());
        services.AddLumen(configuration);
        services.AddSingleton<LumenSettings>();
        services.AddSingleton<Feeding.Services.FeatureFlags.IChatbotCapabilities>(sp => sp.GetRequiredService<LumenSettings>());
        services.AddSingleton<Answers>();
        services.AddSingleton<Records>();
        services.AddSingleton<FoodBook>();
        AddClient(services, configuration);
        services.AddHttpClient(CameraEndpoints.Client, c => c.Timeout = TimeSpan.FromSeconds(10)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<Rights>();
        services.AddSingleton<Forms>();
        services.AddScoped<Logbook>();
        services.AddScoped<Corrections>();
        services.AddScoped<ChartMaker>();
        services.AddScoped<IAttention, FeedingAttention>();
        services.AddScoped<ISearch, FeedingSearch>();
    }

    public IReadOnlyList<Type> Tools => FeedingGuide.Tools;
    public string ToolsGuide => FeedingGuide.Text;

    /// <summary>What the tools use as well, in Foyer's front.</summary>
    public void AddClient(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddFoyerApiClient<FeedingClient>(configuration);
        services.AddSingleton<Household>();
        services.AddScoped<Telling>();
    }

    /// <summary>On the part's own routes, so REST and gRPC alike are behind Foyer's gate for it.</summary>
    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<FeedGrpcService>();
        routes.MapGrpcService<NappyGrpcService>();
        routes.MapGrpcService<SleepGrpcService>();
        routes.MapGrpcService<MedicineGrpcService>();
        routes.MapGrpcService<DoseGrpcService>();
        routes.MapGrpcService<MeasurementGrpcService>();
        routes.MapGrpcService<EventGrpcService>();
        routes.MapGrpcService<VitaminDGrpcService>();
        routes.MapGrpcService<FormulaGuideGrpcService>();
        routes.MapGrpcService<ChartGrpcService>();
        routes.MapGrpcService<FoodGrpcService>();
        routes.MapGrpcService<MealGrpcService>();
        routes.MapGrpcService<ServingGrpcService>();
        routes.MapGrpcService<ReactionGrpcService>();
        routes.MapGrpcService<PlanGrpcService>();
        routes.MapGrpcService<TodayGrpcService>();
        routes.MapGrpcService<TimelineGrpcService>();
        routes.MapGrpcService<RoomGrpcService>();
        routes.MapGrpcService<LumenGrpcService>();
        routes.MapPieces();
        routes.MapCamera();
        routes.MapLumen();
        // Nothing asks for it, so it starts with the hub it serves.
        routes.ServiceProvider.GetRequiredService<LiveChanges>();
        routes.MapHub<FeedingHub>("/hub");
    }
}
