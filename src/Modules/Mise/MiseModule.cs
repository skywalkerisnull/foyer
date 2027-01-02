using Mise.Contracts.Household.V1;
using Mise.Server.Auth;
using Microsoft.Extensions.FileProviders;
using Mise.Server.Coles;
using Mise.Server.Cooking;
using Mise.Server.Cooking.Help;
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
public sealed class MiseModule : IModule, IHasCard, ILumen
{
    public const string Id = "mise";

    private const string Files = "/mise/_assets/";

    public ModuleInfo Info { get; } = new(Id, "Mise", "Food", "mise", "var(--t-mise)",
        [
            new("/mise/plan", "Plan", "week"),
            new("/mise/recipes", "Recipes", "book", ["/mise/what-can-we-make"]),
            new("/mise/cook", "Cook", "flame", Badge: "/mise/_parts/timers", Turning: new(EquipmentText.Shapes, MiseSettings.CookTabTurns)),
            new("/mise/shopping", "Shopping", "cart", Badge: "/mise/_parts/to-buy"),
            new("/mise/more", "Kitchen", "pantry", ["/mise/pantry", "/mise/products", "/mise/meals", "/mise/freezer", "/mise/takeaway", "/mise/people", "/mise/roasts"]),
        ],
        [],
        Stylesheets: [Files + "css/mise.css"],
        Scripts: [.. ((string[])["waits", "cook-sound", "kitchen-timers", "roast-timer", "panel", "search-select", "photos", "board", "find-product", "next-time"]).Select(n => $"{Files}js/{n}.js")],
        OwnStyles: true, PicturesFrom: ["productimages.coles.com.au"], SharedTo: "/mise/products/shared", Worker: Files + "worker.js", Notifications: NotificationKinds.All, Permissions: MisePolicies.All,
        Settings: MiseSettings.All,
        Shortcuts: [new("Shopping", "/mise/shopping"), new("Cook tonight", "/mise/cook"), new("Freezer", "/mise/freezer")], HearsBack: true, Models: [CookHelpUse.Use, ImproveUse.Use], Calendar: new("Meals on the plan"),
        Plain: new("Meals", "Recipes, a plan for the week and the shopping list."), AboutPeople: true);

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(MiseModule).Assembly, "assets");

    public Type Card => typeof(Web.Components.HomeCard);
    public bool Wide => true;

    public IReadOnlyList<Type> Tools => KitchenGuide.Tools;
    public string ToolsGuide => KitchenGuide.Text;

    public string LumenGuide => KitchenGuide.ForLumen;
    public IReadOnlyList<string> Questions => ["What's for dinner this week?", "What can we make with what's in the pantry?", "What needs thawing for the next few days?"];

    /// <summary>The children's names. Who's allergic to what is still said, of child-1.</summary>
    public async Task<Hidden?> HidingAsync(IServiceProvider services, CancellationToken ct) =>
        new("child", [.. (await services.GetRequiredService<MiseApiClient>().ListPeopleAsync(ct)).Where(p => p.Role == HouseholdRole.Child).SelectMany(p => new[] { p.Name, p.SignInName }).SelectMany(n => new[] { n, n.Split(' ')[0] })]);

    public void AddClient(IServiceCollection services, IConfiguration configuration)
    {
        services.AddTransient<DoneOnceHandler>();
        services.AddHttpClient<MiseApiClient>(c => c.BaseAddress = configuration.SelfAddress()).AddHttpMessageHandler<AccessTokenHandler>().AddHttpMessageHandler<DoneOnceHandler>();
    }

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabaseOfItsOwn<MiseDbContext>(Id);
        services.Configure<ColesOptions>(configuration.GetSection(ColesOptions.Section));
        services.AddSingleton(s => new WeekRule(s.GetRequiredService<HomeMemory>(), s.GetRequiredService<IServiceScopeFactory>()));
        services.AddScoped<MealPlanGrpcService>(); // for ShoppingGrpcService
        services.AddScoped<PersonDirectory>();
        services.AddScoped<PeopleByPerson>();
        services.AddScoped<IAboutPeople, MisePeople>();
        services.AddScoped<MealServings>();
        services.AddScoped<NamesToHide>();
        services.AddScoped<MealCooking>();
        services.AddScoped<MealPreps>();
        services.AddScoped<MealParts>();
        services.AddScoped<CookSessionStore>();
        services.AddSingleton<CookSessionNotifier>();
        services.AddSingleton<CookSignal>().AddHostedService(sp => sp.GetRequiredService<CookSignal>());
        services.AddSingleton<CookHelpSecrets>();
        services.AddScoped<CookHelpStore>();
        services.AddSingleton<CookHelpTyped>();
        services.AddHostedService<CookHelpTidy>();
        services.AddScoped<IFilesInUse, RecipePhotoFiles>();
        services.AddSingleton<PhotosOffered>();
        // A photo in, as it comes from the phone.
        services.AddGrpc(o => o.Interceptors.Add<DoneOnce>()).AddServiceOptions<CookHelpGrpcService>(o => o.MaxReceiveMessageSize = MiseSettings.CookPhotoFile.Most + (1 << 20))
            .AddServiceOptions<RecipePhotoGrpcService>(o => o.MaxReceiveMessageSize = MiseSettings.CookPhotoFile.Most + (1 << 20));
        // Notifications, sent by Foyer: the timed ones looked for every 30 s, plan activity as soon as it's saved.
        services.AddScoped<Listeners>();
        services.AddScoped<NotificationScheduler>();
        // For a week beside the worker, and sending nothing (ADR-0030).
        services.AddSingleton<ReminderTrial>();
        services.AddScoped<IDueWork, Reminders>();
        services.AddScoped<IDueWork, RemindersCompared>();
        services.AddScoped<IHearsBack, KitchenTimerNews>();
        services.AddScoped<IBeginsAHome, MiseBeginsAHome>();
        services.AddScoped<PlanActivityNotices>();
        services.AddScoped<IDueWork, PlanNews>();
        services.AddHostedService<NotificationWorker>();
        services.AddSingleton<SearchToken>();
        services.AddScoped<ProductCache>();
        // How long each waits is a setting, read at each call.
        services.AddHttpClient<IProductSearch, ProductSearch>(c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(SafeHttp.CreateHandler);
        services.AddHttpClient<RecipeImporter>(c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(SafeHttp.CreateHandler);
        // Notify-only (Mise's ADR-0004): one hub tells open cook pages a session changed; it carries no state.
        services.AddSignalR();
        AddClient(services, configuration);
        services.AddScoped<ISearch, RecipeSearch>();
        services.AddScoped<IDates, MealDates>();
        services.AddScoped<ISetup, KitchenSetup>();
        services.AddScoped<IMovesHome, Plans.KitchenMove>();
        services.AddScoped<IKeepsSettings, WeekStartKept>();
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<RecipeGrpcService>();
        routes.MapGrpcService<RecipePhotoGrpcService>();
        routes.MapGrpcService<RecipeNoteGrpcService>();
        routes.MapGrpcService<MealPlanGrpcService>();
        routes.MapGrpcService<ShoppingGrpcService>();
        routes.MapGrpcService<WeekStartGrpcService>();
        routes.MapGrpcService<CookOnceGrpcService>();
        routes.MapGrpcService<FreezerGrpcService>();
        routes.MapGrpcService<TakeawayGrpcService>();
        routes.MapGrpcService<SavedMealGrpcService>();
        routes.MapGrpcService<PizzaGrpcService>();
        routes.MapGrpcService<PantryGrpcService>();
        routes.MapGrpcService<ProductLinkGrpcService>();
        routes.MapGrpcService<CookingGrpcService>();
        routes.MapGrpcService<CookSessionGrpcService>();
        routes.MapGrpcService<CookHelpGrpcService>();
        routes.MapGrpcService<KitchenTimerGrpcService>();
        routes.MapGrpcService<PeopleGrpcService>();
        routes.MapHub<CookHub>("/hubs/cook").RequireAuthorization(Policies.Member);
        routes.MapWebEndpoints();
        routes.MapKitchenSetup();
        routes.MapCookEndpoints();
        routes.MapCookHelpEndpoints();
        routes.MapRecipePhotoEndpoints();
        routes.MapRecipeNoteEndpoints();
        routes.MapKitchenTimerEndpoints();
        routes.MapOfflineEndpoints();
        routes.MapShellParts();
    }

    public async Task MigrateAsync(IServiceProvider services, CancellationToken ct)
    {
        await ModuleDatabase.MigrateItsOwnAsync<MiseDbContext>(services, Id, ct);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MiseDbContext>();
        await services.GetRequiredService<WeekRule>().ReadAsync(db, ct);
        await RecipeEquipment.FillAsync(db, ct);
        await ModuleDatabase.InTurnAsync(services, () => scope.ServiceProvider.GetRequiredService<PeopleByPerson>().FillAsync(ct), ct);
    }
}
