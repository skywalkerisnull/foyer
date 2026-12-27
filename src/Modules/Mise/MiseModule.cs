using Microsoft.Extensions.FileProviders;
using Mise.Server.Coles;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Mcp;
using Mise.Server.Notifications;
using Mise.Server.Pantry;
using Mise.Server.Plans;
using Mise.Server.Products;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.Server;

/// <summary>The kitchen: recipes, the week's meals, shopping and cooking.</summary>
public sealed class MiseModule : IModule, IHasCard
{
    public const string Id = "mise";

    private const string Files = "/mise/_assets/";

    public ModuleInfo Info { get; } = new(Id, "Mise", "Food", "mise", "var(--t-mise)",
        [
            new("/mise/plan", "Plan", "week"),
            new("/mise/recipes", "Recipes", "book", ["/mise/meals", "/mise/what-can-we-make"]),
            new("/mise/cook", "Cook", "flame", Badge: "/mise/_parts/timers"),
            new("/mise/shopping", "Shopping", "cart", Badge: "/mise/_parts/to-buy"),
            new("/mise/more", "Kitchen", "pantry", ["/mise/pantry", "/mise/products", "/mise/freezer", "/mise/takeaway", "/mise/people", "/mise/roasts", "/mise/notifications"]),
        ],
        [],
        Stylesheets: [Files + "css/mise.css"],
        Scripts: [.. ((string[])["waits", "cook-sound", "kitchen-timers", "roast-timer", "panel", "search-select", "board", "find-product", "notifications"]).Select(n => $"{Files}js/{n}.js")],
        OwnStyles: true, PicturesFrom: ["productimages.coles.com.au"], SharedTo: "/mise/products/shared", Worker: Files + "worker.js");

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(MiseModule).Assembly, "assets");

    public Type Card => typeof(Web.Components.HomeCard);
    public bool Wide => true;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabaseOfItsOwn<MiseDbContext>(configuration, Id);
        services.Configure<ColesOptions>(configuration.GetSection(ColesOptions.Section));
        services.AddScoped<PersonDirectory>();
        services.AddScoped<MealServings>();
        services.AddScoped<MealCooking>();
        services.AddScoped<CookSessionStore>();
        services.AddSingleton<CookSessionNotifier>();
        // Web Push notifications: the timed ones every 30 s, plan activity as it happens, each sent once (notifications_sent).
        services.AddSingleton<VapidKeys>();
        services.AddSingleton<NotificationQueue>();
        services.AddScoped<NotificationSender>();
        services.AddScoped<NotificationScheduler>();
        services.AddScoped<PlanActivityNotices>();
        services.AddHostedService<NotificationWorker>();
        // The endpoint came from a browser: connect only to public addresses (SafeHttp), as for recipe imports.
        services.AddHttpClient<IPushTransport, WebPushTransport>(c => c.Timeout = TimeSpan.FromSeconds(15)).ConfigurePrimaryHttpMessageHandler(SafeHttp.CreateHandler);
        services.AddSingleton<SearchToken>();
        services.AddScoped<ProductCache>();
        services.AddHttpClient<IProductSearch, ProductSearch>(c => c.Timeout = TimeSpan.FromSeconds(10)).ConfigurePrimaryHttpMessageHandler(SafeHttp.CreateHandler);
        services.AddHttpClient<RecipeImporter>(c => c.Timeout = TimeSpan.FromSeconds(15)).ConfigurePrimaryHttpMessageHandler(SafeHttp.CreateHandler);
        // Notify-only (Mise's ADR-0004): one hub tells open cook pages a session changed; it carries no state.
        services.AddSignalR();
        services.AddHttpClient<MiseApiClient>(c => c.BaseAddress = configuration.SelfAddress()).AddHttpMessageHandler<AccessTokenHandler>();
        services.AddMiseMcp();
        services.AddScoped<ISearch, RecipeSearch>();
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<RecipeGrpcService>();
        routes.MapGrpcService<MealPlanGrpcService>();
        routes.MapGrpcService<FreezerGrpcService>();
        routes.MapGrpcService<TakeawayGrpcService>();
        routes.MapGrpcService<SavedMealGrpcService>();
        routes.MapGrpcService<PantryGrpcService>();
        routes.MapGrpcService<ProductLinkGrpcService>();
        routes.MapGrpcService<CookingGrpcService>();
        routes.MapGrpcService<CookSessionGrpcService>();
        routes.MapGrpcService<KitchenTimerGrpcService>();
        routes.MapGrpcService<PeopleGrpcService>();
        routes.MapGrpcService<NotificationGrpcService>();
        routes.MapHub<CookHub>("/hubs/cook").RequireAuthorization(Policies.Member);
        routes.MapMcp("/mcp").RequireAuthorization(Policies.Member);
        routes.MapWebEndpoints();
        routes.MapCookEndpoints();
        routes.MapKitchenTimerEndpoints();
        routes.MapNotificationEndpoints();
        routes.MapOfflineEndpoints();
        routes.MapShellParts();
    }

    public Task MigrateAsync(IServiceProvider services, CancellationToken ct) => ModuleDatabase.MigrateItsOwnAsync<MiseDbContext>(services, Id, ct);
}
