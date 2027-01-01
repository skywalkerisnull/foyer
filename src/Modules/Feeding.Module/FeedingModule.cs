using System.Text;
using Feeding.Data;
using Feeding.Module.Api;
using Feeding.Module.Auth;
using Feeding.Module.Mcp;
using Feeding.Module.Web;
using Feeding.Module.Web.Partials;
using Feeding.Services;
using Feeding.Services.Ambient;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Feeding.Module;

/// <summary>Feeds, sleep, nappies and medicines, as a part of Foyer.</summary>
public sealed partial class FeedingModule : IModule, IHasCard, IHasAround
{
    public const string Id = "feeding";

    public ModuleInfo Info { get; } = new(Id, "Feeding", "Baby", "feeding", "light-dark(#ffb9a0,#ff9d7d)",
        [new("/feeding/today", "Today", "home"), new("/feeding/timeline", "Timeline", "list"), new("/feeding/log", "Log", "plus", Needs: FeedingPolicies.Log, Plus: true),
            new("/feeding/camera", "Camera", "camera", Needs: FeedingPolicies.Camera, Feature: Feeding.Module.Switches.Camera), new("/feeding/charts", "Charts", "up", GivesWay: true, Under: [.. ChartAt.All.Select(c => new Under($"/feeding/charts/{c.Name}", c.Title, Feature: Feeding.Module.Switches.OfChart(c.Name)))]),
            new("/feeding/more", "More", "book", Covers: ["/feeding/solids", "/feeding/foods", "/feeding/meals", "/feeding/reactions", "/feeding/medicines", "/feeding/vitamin-d", "/feeding/sleep", "/feeding/observations", "/feeding/formula", "/feeding/lumen", "/feeding/events", "/feeding/baby", "/feeding/files"])], [], AdultsOnly: true,
        Stylesheets: ["/feeding/_assets/feeding.css", "/feeding/_assets/foods.css"], Ongoing: ["/feeding/camera/whep"], Scripts: ["/feeding/_assets/children.js", "/feeding/_assets/feeding.js", "/feeding/_assets/waits.js", "/feeding/_assets/signalr.min.js", "/feeding/_assets/live.js", "/feeding/_assets/charts.js", "/feeding/_assets/foods.js", "/feeding/_assets/camera.js", "/feeding/_assets/lumen.js", "/feeding/_assets/formula.js"], Worker: "/feeding/_assets/worker.js", Permissions: FeedingPolicies.All, Switches: Feeding.Module.Switches.All, Settings: FeedingSettings.All,
        Plain: new("Baby", "Feeds, nappies, sleep, medicines and first foods."));

    /// <summary>For the tests of Feeding's own Lumen, which nothing else starts (<see cref="LumenSettings"/>).</summary>
    internal bool LumenStarts { get; init; }

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(FeedingModule).Assembly, "assets");

    public Type Card => typeof(HomeCard);
    public Type? Named => typeof(RoundWho);
    public Type? Above => typeof(RoundAbove);
    public Type? Beside => typeof(RoundBeside);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // As ModuleDatabase.AddModuleDatabaseOfItsOwn, for a factory. "public" is for extensions someone else put there.
        services.AddKeyedSingleton(Id, (_, _) =>
        {
            var c = ModuleDatabase.Limited(configuration.GetConnectionString("foyer") ?? "", 10);
            (c.SearchPath, c.ApplicationName) = (Id + ",public", "foyer-" + Id);
            return new NpgsqlDataSourceBuilder(c.ConnectionString).Build();
        });
        services.AddDbContextFactory<FeedingContext>((sp, o) => o.UseNpgsql(sp.GetRequiredKeyedService<NpgsqlDataSource>(Id), n => n.MigrationsHistoryTable("__EFMigrationsHistory", Id)));
        services.AddFeedingCore();
        services.AddSingleton(sp => new SubmissionDedupService(sp.GetRequiredService<IMemoryCache>()) { TimeToLive = () => TimeSpan.FromMinutes(sp.GetRequiredService<Ways>().Get(FeedingSettings.SameRecord)) });
        services.AddChangeSignal();
        services.AddSingleton<IRealTimeService, ModuleChanges>();
        services.AddSignalR();
        // A file of everything is more than the 4 MB a call may otherwise bring.
        var grpc = services.AddGrpc().AddServiceOptions<FileGrpcService>(o => o.MaxReceiveMessageSize = FeedingSettings.LargestFile + 1024);
        // Which child each call is about, for these alone: other parts' calls aren't touched.
        ForAChild<FeedGrpcService>(grpc);
        ForAChild<NappyGrpcService>(grpc);
        ForAChild<SleepGrpcService>(grpc);
        ForAChild<MedicineGrpcService>(grpc);
        ForAChild<DoseGrpcService>(grpc);
        ForAChild<MeasurementGrpcService>(grpc);
        ForAChild<EventGrpcService>(grpc);
        ForAChild<VitaminDGrpcService>(grpc);
        ForAChild<FormulaGuideGrpcService>(grpc);
        ForAChild<ChartGrpcService>(grpc);
        ForAChild<FoodGrpcService>(grpc);
        ForAChild<MealGrpcService>(grpc);
        ForAChild<ServingGrpcService>(grpc);
        ForAChild<ReactionGrpcService>(grpc);
        ForAChild<PlanGrpcService>(grpc);
        ForAChild<TodayGrpcService>(grpc);
        ForAChild<TimelineGrpcService>(grpc);
        ForAChild<RoomGrpcService>(grpc);
        ForAChild<LumenGrpcService>(grpc);
        ForAChild<BabyGrpcService>(grpc);
        ForAChild<FileGrpcService>(grpc);
        services.AddSingleton<Live>();
        services.AddSingleton<LiveChanges>();
        services.AddScoped<ZonedSession>();
        services.AddScoped<ITimezoneSessionService>(sp => sp.GetRequiredService<ZonedSession>());
        services.AddLumen(configuration);
        services.AddSingleton(new LumenSettings(configuration, LumenStarts));
        services.AddSingleton<Feeding.Services.FeatureFlags.IChatbotCapabilities>(sp => sp.GetRequiredService<LumenSettings>());
        services.AddSingleton<Answers>();
        services.AddSingleton<Records>();
        services.AddSingleton<Turns>();
        services.AddSingleton<FoodBook>();
        services.Configure<EcowittOptions>(configuration.GetSection(EcowittOptions.SectionName));
        services.AddHttpClient<IEcowittClient, EcowittClient>((sp, c) => (c.BaseAddress, c.Timeout, c.MaxResponseContentBufferSize) = (sp.GetRequiredService<IOptionsMonitor<EcowittOptions>>().CurrentValue.BaseUrl is { Length: > 0 } sensors ? new Uri(sensors) : null, sp.GetRequiredService<Ways>().Get(FeedingSettings.SensorWait), 256 * 1024))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(1), ConnectCallback = HomeAddress.Connect(() => configuration[HomeAddress.FromPage("station")] == "true", () => HomeAddress.Ours(configuration)) });
        services.AddSingleton<RoomReadings>();
        services.AddHostedService(sp => sp.GetRequiredService<RoomReadings>());
        AddClient(services, configuration);
        services.AddHttpClient(CameraEndpoints.Client, (sp, c) =>
        {
            c.Timeout = sp.GetRequiredService<Ways>().Get(FeedingSettings.CameraWait);
            // Foyer's own name at the gateway, which answers nobody else.
            if (configuration["Camera:Password"] is { Length: > 0 } password) c.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{configuration["Camera:User"]}:{password}")));
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<CameraWatchers>();
        services.AddHttpClient(CameraSource.Client, c => (c.Timeout, c.MaxResponseContentBufferSize) = (TimeSpan.FromSeconds(5), 64 * 1024))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
            .RemoveAllLoggers();
        services.AddHostedService<CameraSource>();
        services.AddHostedService(sp => sp.GetRequiredService<CameraWatchers>());
        services.AddSingleton<Rights>();
        services.AddSingleton<Forms>();
        services.AddOtherPartClient<ChildsFeatures>(configuration, ChildsFeatures.Limit);
        services.AddScoped<Logbook>();
        services.AddScoped<Corrections>();
        services.AddScoped<Sittings>();
        services.AddScoped<ChartMaker>();
        services.AddScoped<IAttention, FeedingAttention>();
        services.AddScoped<ISearch, FeedingSearch>();
        services.AddScoped<ISetup, BabySetup>();
        services.AddScoped<IMovesHome, BabyMove>();
        services.AddScoped<IFeatureSubjects, FeedingChildren>();
    }

    private static void ForAChild<TService>(Grpc.AspNetCore.Server.IGrpcServerBuilder grpc) where TService : class => grpc.AddServiceOptions<TService>(o => o.Interceptors.Add<WhoseInterceptor>());

    public IReadOnlyList<Type> Tools => FeedingGuide.Tools;
    public string ToolsGuide => FeedingGuide.Text;

    /// <summary>What the tools use as well, in Foyer's front.</summary>
    public void AddClient(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<CurrentBaby>();
        services.AddFoyerApiClient<FeedingClient>(configuration);
        services.AddSingleton<Ways>();
        services.AddSingleton<Household>();
        services.AddScoped<Uses>();
        services.AddScoped<Telling>();
    }

    public async Task MigrateAsync(IServiceProvider services, CancellationToken ct)
    {
        await ModuleDatabase.MigrateItsOwnAsync<FeedingContext>(services, Id, ct);
        await using var scope = services.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<FeedingContext>().AppSettings.AnyAsync(s => s.Key == Feeding.Services.Ui.Children.Unread, ct)) Unread(services.GetRequiredService<ILogger<FeedingModule>>());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The baby's details couldn't be read, so there's a child without a name or a date of birth. They're kept as they were in AppSettings, under BabyProfile.lost, until someone enters them again")]
    private static partial void Unread(ILogger logger);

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
        routes.MapGrpcService<BabyGrpcService>();
        routes.MapGrpcService<FileGrpcService>();
        var pieces = routes.MapGroup("").AddEndpointFilter(Uses.FilterAsync);
        pieces.MapPieces();
        pieces.MapFiles();
        pieces.MapChildsFeatures();
        routes.MapGroup("").WithMetadata(new NoFeatureAttribute("Rights.Camera has it: Foyer would answer before a picture that's being watched could be ended.")).MapCamera();
        routes.MapGroup("").WithMetadata(new NoFeatureAttribute("Lumen has settings of its own.")).MapLumen();
        // Nothing asks for it, so it starts with the hub it serves.
        routes.ServiceProvider.GetRequiredService<LiveChanges>();
        routes.MapHub<FeedingHub>("/hubs/live").WithMetadata(new NoFeatureAttribute("It only says that something changed."));
    }
}
