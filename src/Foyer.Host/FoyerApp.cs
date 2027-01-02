using Foyer.Host.Assistants;
using Foyer.Host.Auth;
using Foyer.Host.Components;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Lumen;
using Foyer.Host.Models;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Foyer.Host.Remembering;
using Foyer.Host.Weather;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host;

/// <summary>The one program. Given the parts this build has, its settings say which run here and where the rest are (ADR-0001).</summary>
public static class FoyerApp
{
    /// <param name="instead">For tests: what stands in for something outside, such as the push services.</param>
    public static WebApplication Create(string[] args, IReadOnlyList<IModule> catalogue, Action<IServiceCollection>? instead = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var services = builder.Services;
        LumenOptions.SetUsual(builder.Configuration);
        ManyHomes.SetUsual(builder.Configuration);
        var modules = new ModuleSet(catalogue, builder.Configuration);

        builder.AddTelemetry(modules.IsFront ? "foyer" : string.Join('+', modules.Here.Select(m => m.Info.Id)));
        QuietFailures.Use(services);
        services.AddSingleton(modules);
        services.AddSingleton(_ => Pipeline.DataSource(builder.Configuration));
        services.AddSingleton(TimeProvider.System);
        services.AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema);
        services.AddForwardedHeaders(builder.Configuration);
        services.AddSessionKeys(builder.Configuration);
        services.AddFoyerAuth(builder.Configuration, modules.Known.SelectMany(m => m.Permissions ?? []));
        services.AddAntiforgery(o => { o.Cookie.Name = PartsGateway.FormCookie; o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; });

        services.AddSingleton<Assets>();
        services.AddSingleton<IAssets>(sp => sp.GetRequiredService<Assets>());
        services.AddSingleton(Pipeline.Build([typeof(FoyerApp).Assembly, .. catalogue.Select(m => m.GetType().Assembly)]));
        // Asked for late: the settings are remembered by home too.
        services.AddHomeMemory(builder.Configuration);
        services.AddSingleton<Presence>();
        services.AddSingleton<PartsStore>();
        // In front of every part's hub: it gives each connection its home.
        services.AddSingleton<LivePages>();
        services.AddSingleton<ILivePages>(sp => sp.GetRequiredService<LivePages>());
        services.Configure<Microsoft.AspNetCore.SignalR.HubOptions>(o => Microsoft.AspNetCore.SignalR.HubOptionsExtensions.AddFilter<LivePages>(o));
        services.AddSingleton<IParts>(sp => sp.GetRequiredService<PartsStore>());
        services.AddHostedService<Heartbeat>();
        services.AddSingleton<LiveSettings>();
        services.AddSingleton(sp => new SettingsReader(modules, HouseholdSettings.InFiles(modules, builder.Configuration), SettingsReader.Ignores(builder.Configuration[SettingsReader.IgnoreKey]) == true, sp.GetRequiredService<HomeMemory>()));
        services.AddSingleton<ISettings>(sp => sp.GetRequiredService<SettingsReader>());
        services.AddSingleton<HouseholdSettings>();
        services.AddHostedService<SettingsWatch>();
        LogLevels.Use(services);
        services.AddSingleton<HouseholdFeatures>();
        services.AddSingleton<IFeatures>(sp => sp.GetRequiredService<HouseholdFeatures>());
        services.AddSingleton<IFeatureChoices>(sp => sp.GetRequiredService<HouseholdFeatures>());
        services.AddScoped<HouseholdRecords>();
        services.AddScoped<PersonDirectory>();
        services.AddScoped<ClearedAttention>();
        services.AddScoped<LettingIn>();
        services.AddScoped<SignIns>();
        services.AddSingleton<IZones, Zones>();
        services.AddSingleton<IWeeks, HouseWeeks>();
        services.AddScoped<IPeople, People>();
        services.AddSingleton<IUsedProofs, UsedProofs>();
        services.AddSingleton<FrontProof>();
        services.AddSingleton<PartsAboutPeople>();
        services.AddScoped<Merging>();
        services.AddSingleton<ChangingPeople>();
        services.AddHttpClient(PartsAboutPeople.Client, c => (c.Timeout, c.MaxResponseContentBufferSize) = (PartsAboutPeople.ToMove + TimeSpan.FromSeconds(5), 1 << 20))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) });
        services.AddSingleton<AssistantProof>();
        services.AddScoped<AssistantStore>();
        services.AddSingleton<ModelChoices>();
        services.AddSingleton<ModelProof>();
        services.AddSingleton<LumenParts>();
        services.AddSingleton<ILumenThere>(sp => sp.GetRequiredService<LumenParts>());
        services.AddScoped<ShellData>();
        // Every container sends its own parts' notifications; the devices, choices and key are home's.
        services.AddSingleton<VapidKeys>();
        services.AddSingleton<PagesSent>();
        services.AddScoped<Notices>();
        services.AddSingleton<Due.DueTimes>().AddHostedService<Due.DueLoop>();
        services.AddScoped<IDueWork, NoticesTidy>();
        string[] hear = [.. modules.Here.Where(m => m.Info.HearsBack).Select(m => m.Info.Id)];
        services.AddScoped<HeardBackQueue>();
        services.AddSingleton<HeardBackReader>();
        foreach (var part in hear) services.AddScoped<IDueWork>(sp => new HeardBackWork(part, sp.GetRequiredService<HeardBackReader>()));
        services.AddScoped<Notifier>();
        services.AddScoped<INotifier>(sp => sp.GetRequiredService<Notifier>());
        // Files such as photos, each part's under its own name (ADR-0024). Looked after by whichever container the part runs in.
        services.AddSingleton<Files.ChosenStore>();
        services.AddSingleton<Files.StoreMark>();
        services.AddSingleton<Files.FirstHome>();
        foreach (var module in modules.Here) services.AddKeyedSingleton<IFiles>(module.Info.Id, (sp, part) => new Files.PartFiles((string)part!, sp.GetRequiredService<Files.ChosenStore>(), sp.GetRequiredService<ISettings>(), sp.GetRequiredService<Files.StoreMark>().IsOursAsync, sp.GetRequiredService<Files.FirstHome>()));
        services.AddSingleton<Files.FilesWatch>();
        // Outside services: any part may ask the house something, wherever it runs.
        services.AddScoped<ConnectionStore>();
        services.AddScoped<HomeAssistantLink>();
        services.AddScoped<IHomeAssistant>(sp => sp.GetRequiredService<HomeAssistantLink>());
        services.AddHttpClient(HomeAssistantLink.Client, Limits(ServerSettings.HouseWait, ServerSettings.HouseSize))
            // Where there are many homes it isn't offered, and one connected before goes nowhere but out to the internet.
            .ConfigurePrimaryHttpMessageHandler(() => ManyHomes.Are(builder.Configuration) ? SafeHttp.CreateHandler() : HomeAssistantLink.CreateHandler());
        services.AddSingleton<AccessTokens>();
        services.AddSingleton<Calendar.CalendarReach>();
        services.AddScoped<Calendar.CalendarDesk>();
        services.AddScoped<Calendar.CalendarReader>();
        if (modules.IsFront) services.AddSingleton<Calendar.CalendarWatch>().AddScoped<IDueWork>(sp => sp.GetRequiredService<Calendar.CalendarWatch>());
        services.AddScoped<Calendar.WebCalendars>();
        services.AddHttpClient(Calendar.WebCalendars.Client, Limits(ServerSettings.WebCalendarWait, ServerSettings.WebCalendarSize))
            .ConfigurePrimaryHttpMessageHandler(SafeHttp.CreateHandler).RemoveAllLoggers();
        if (modules.IsFront) services.AddSingleton<Calendar.WebCalendarWatch>().AddScoped<IDueWork>(sp => sp.GetRequiredService<Calendar.WebCalendarWatch>());
        // The weather where home is: kept in home for every part, and fetched by whichever container gets to it first.
        services.AddScoped<WeatherStore>();
        services.AddScoped<Moving.HomeMover>();
        services.AddScoped<Moving.MovedParts>();
        services.AddScoped<Moving.MovingJobs>();
        foreach (var part in modules.Here.Select(m => m.Info.Id)) services.AddScoped<IDueWork>(sp => new Moving.MovedPartsWatch(part, sp.GetRequiredService<Moving.MovedParts>()));
        foreach (var part in modules.Here.Select(m => m.Info.Id)) services.AddScoped<IDueWork>(sp => new TakenBackWatch(part, sp.GetRequiredService<HomeDbContext>(), sp.GetRequiredService<Notifier>()));
        services.AddScoped<HouseWeather>();
        services.AddScoped<IWeather>(sp => sp.GetRequiredService<WeatherStore>());
        services.AddSingleton<OpenMeteo>();
        services.AddHttpClient(OpenMeteo.Client, Limits(ServerSettings.WeatherWait, ServerSettings.WeatherSize))
            .ConfigurePrimaryHttpMessageHandler(() => OpenMeteo.CreateHandler(builder.Configuration)).RemoveAllLoggers();
        services.AddSingleton<WeatherWorker>().AddScoped<IDueWork>(sp => sp.GetRequiredService<WeatherWorker>());
        services.AddScoped<Microsoft365Link>();
        services.AddSingleton<Services.ServiceStore>();
        services.AddScoped<Services.ServiceChanges>();
        Services.ServiceTriesSetup.AddServiceTries(services);
        services.AddScoped<GoogleLink>();
        services.AddScoped<CalendarLink>(sp => sp.GetRequiredService<Microsoft365Link>());
        services.AddScoped<CalendarLink>(sp => sp.GetRequiredService<GoogleLink>());
        services.AddHttpClient(Microsoft365Link.Client, Limits(ServerSettings.MicrosoftWait, ServerSettings.MicrosoftSize)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) });
        services.AddHttpClient(GoogleLink.Client, Limits(ServerSettings.MicrosoftWait, ServerSettings.MicrosoftSize)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) }).RemoveAllLoggers();
        services.AddHttpClient<IPushTransport, WebPushTransport>((sp, c) => c.Timeout = sp.GetRequiredService<ISettings>().Get(ServerSettings.PushWait)).ConfigurePrimaryHttpMessageHandler(SafeHttp.CreateHandler);
        if (modules.IsFront) services.AddScoped<IDueWork, SentNotificationsTidy>().AddScoped<IDueWork, AfterQuiet>();

        services.AddHttpContextAccessor();
        services.AddSingleton<FetchedToday>();
        services.AddSingleton<Microsoft.Extensions.Http.IHttpMessageHandlerBuilderFilter, EveryWayOut>();
        services.AddTransient<AccessTokenHandler>();
        services.AddSingleton<OwnCall>();
        services.AddSingleton<Homes>();
        services.AddSingleton<RequestLimits>();
        services.AddFoyerApiClient<HomeClient>(builder.Configuration);
        services.AddHttpClient<PartsGateway>().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

        // The API: gRPC services, served as REST/JSON through google.api.http transcoding.
        services.AddGrpc(o =>
        {
            o.EnableDetailedErrors = builder.Environment.IsDevelopment();
            o.Interceptors.Add<GoneAway>();
            o.Interceptors.Add<FeatureInterceptor>();
        }).AddJsonTranscoding(o =>
            o.TypeRegistry = Google.Protobuf.Reflection.TypeRegistry.FromMessages(Google.Rpc.BadRequest.Descriptor));
        services.AddRazorComponents();
        services.AddSingleton<Around>();
        services.AddCascadingAuthenticationState();
        services.AddHttpForwarder();
        services.AddOurCompression();
        services.AddHealthChecks().AddCheck<DatabaseCheck>("database", tags: ["ready"]);
        foreach (var module in modules.Here) module.AddServices(services, builder.Configuration);
        // Only where a part has files is there anything to look after.
        if (services.Any(s => s.ServiceType == typeof(IFilesInUse))) services.AddScoped<IDueWork>(sp => sp.GetRequiredService<Files.FilesWatch>());
        if (modules.IsFront)
        {
            foreach (var module in catalogue.Except(modules.Here)) module.AddClient(services, builder.Configuration);
            services.AddAssistants(catalogue);
            services.AddLumen(catalogue);
            services.AddModelsHere();
        }
        else services.AddModelsFromFront(builder.Configuration, modules);

        instead?.Invoke(services);

        var app = builder.Build();
        app.UseForwardedHeaders();
        app.UseOurHeaders(builder.Configuration.GetSection(FoyerAuthOptions.Section).Get<FoyerAuthOptions>()!, modules.Known.SelectMany(m => m.PicturesFrom ?? []).Distinct(), app.Services.GetRequiredService<BuildId>());
        app.UseOurCompression();
        app.UseOurErrorPages(modules.IsFront);
        var assets = app.Services.GetRequiredService<Assets>();
        // Where phones and browsers look for an icon whatever the page says.
        app.Use((context, next) =>
        {
            context.Request.Path = context.Request.Path.Value switch
            {
                "/apple-touch-icon.png" or "/apple-touch-icon-precomposed.png" => Assets.ShellPath + "/icons/apple-touch-icon.png",
                "/favicon.ico" => Assets.ShellPath + "/icons/favicon-32.png",
                _ => context.Request.Path,
            };
            return next(context);
        });
        foreach (var (at, files) in assets.All)
        {
            app.UseStaticFiles(new StaticFileOptions { RequestPath = at, FileProvider = files, OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = assets.CacheControl(c.Context.Request) });
        }

        app.UseRouting();
        // Before anything else of a request: signing in, settings and limits are a home's too.
        app.UseMiddleware<HomeGate>();
        // Before anything asks what's been chosen or who may open what. Not for a file, which is the same for everybody. In the home it's for, as what's been chosen is a home's.
        var presence = app.Services.GetRequiredService<Presence>();
        app.Use((context, next) =>
        {
            return context.Request.Path.StartsWithSegments("/health") ? next(context) : presence.WhileAsync(KnowAsync, async () =>
            {
                // The container is in use, and this home may not have been for a while.
                await KnowAsync(context.RequestAborted);
                await next(context);
            });
            Task KnowAsync(CancellationToken ct) => CurrentHome.IdOrNone is null ? Task.CompletedTask : context.RequestServices.GetRequiredService<HouseholdSettings>().KnowAsync(ct);
        });
        // A part's own container is only ever asked by the front, which has counted already.
        if (modules.IsFront) app.UseSignInLimit();
        app.UseAuthentication();
        // Counted first: what the next refuses costs something too.
        if (modules.IsFront) app.UseRequestLimits();
        // Times as whoever is asking has them, in every container.
        app.Use(async (context, next) =>
        {
            // The health checks are no home's, and say nothing in anyone's words.
            using var _ = CurrentHome.IdOrNone is null ? null : Wording.For(context.RequestServices.GetRequiredService<ISettings>(), Whom.Person(context.User));
            await next(context);
        });
        app.UseMiddleware<WhoGate>();
        app.UseMiddleware<PartGate>();
        app.UseAuthorization();
        // After both of those, so that a feature that's off is known only to someone who could have used it.
        app.UseFeatures();
        app.UseMiddleware<MayChange>();
        app.UseTooBig();
        // Outside the next: what the API refused wasn't done, though the answer is only a way to sign in again.
        app.UseApiFailures();
        app.UseMiddleware<BeforeReplaced>();
        app.UseMiddleware<SentChanges>();
        app.UseMiddleware<Due.Touches>();
        app.UseAntiforgery();

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous().WithMetadata(new NoHomeAttribute());
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous().WithMetadata(new NoHomeAttribute());
        app.MapPartsHere(modules);
        PartsAboutPeople.MapDoor(app, modules);
        app.MapRazorComponents<App>().AddAdditionalAssemblies([.. modules.Here.Select(m => m.Pages).Distinct()]);
        if (modules.IsFront)
        {
            app.MapGrpcService<PeopleGrpcService>();
            app.MapGrpcService<PartsGrpcService>();
            app.MapGrpcService<AccessGrpcService>();
            app.MapGrpcService<TimeZonesGrpcService>();
            app.MapGrpcService<SetupGrpcService>();
            app.MapGrpcService<Moving.MovingGrpcService>();
            app.MapGrpcService<SettingsGrpcService>();
            app.MapGrpcService<YourSettingsGrpcService>();
            app.MapGrpcService<RunningGrpcService>();
            app.MapGrpcService<FeaturesGrpcService>();
            app.MapGrpcService<ConnectionsGrpcService>();
            app.MapConnectionEndpoints();
            app.MapGrpcService<Calendar.CalendarGrpcService>();
            app.MapGrpcService<Calendar.AroundGrpcService>();
            app.MapGrpcService<WeatherGrpcService>();
            app.MapGrpcService<HomeGrpcService>();
            app.MapGrpcService<NotificationsGrpcService>();
            app.MapMcp(McpSetup.Path).RequireAuthorization(McpSetup.Policy).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(McpSetup.LargestRequest)).WithMetadata(new OnlyReadsAttribute("Its tools call the API, which says no by itself."));
            app.MapGrpcService<AssistantsGrpcService>();
            app.MapAssistantEndpoints();
            app.MapGrpcService<LumenGrpcService>();
            app.MapLumenEndpoints();
            app.MapGrpcService<ModelsGrpcService>();
            app.MapModelsDoor();
            app.MapHomeEndpoints();
            app.MapSetupEndpoints();
            Moving.MovingEndpoints.MapMovingEndpoints(app);
            app.MapNotificationEndpoints();
            app.MapPartsElsewhere(modules);
        }

        return app;
    }

    /// <summary>How long to wait for an answer and how big it may be, read for each client as it's made: one is made for each use.</summary>
    private static Action<IServiceProvider, HttpClient> Limits(Setting<TimeSpan> wait, Setting<int> size) => (services, client) =>
        (client.Timeout, client.MaxResponseContentBufferSize) = (services.GetRequiredService<ISettings>().Get(wait), services.GetRequiredService<ISettings>().Get(size));

    /// <summary>Brings the database up to date, then answers.</summary>
    public static async Task StartFoyerAsync(this WebApplication app, CancellationToken ct = default)
    {
        app.CheckFeatures();
        // Made before the tables are, which containers take turns at: the one that made them is then first to write what its files say, where the others read it.
        var household = app.Services.GetRequiredService<HouseholdSettings>();
        await ModuleDatabase.MigrateAsync<HomeDbContext>(app.Services, ct);
        await using (var scope = app.Services.CreateAsyncScope()) app.Services.GetRequiredService<Homes>().Is(await scope.ServiceProvider.GetRequiredService<HouseholdRecords>().FillAsync(ct));
        await using (var scope = app.Services.CreateAsyncScope()) await app.Services.GetRequiredService<Files.FirstHome>().ReadAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), app.Services.GetRequiredService<Homes>().One, ct);
        // What's done as it starts is the one home's, and so are the background jobs, which go on in the home they're started in. The loop that does what's due (ADR-0030) leaves it behind and opens
        // each row's own. Once the parts' last jobs are in that loop this goes: with a second home there's no such thing as the home Foyer starts in.
        using var home = CurrentHome.Be(app.Services.GetRequiredService<Homes>().One);
        await app.ShareSessionKeysAsync(ct);
        app.SayModelsInDoubt();
        if (Lumen.LumenOptions.QuietInDoubt(app.Configuration) is { } doubt) app.Logger.LogWarning("{Doubt}", doubt);
        app.SayWhoRunsFoyer();
        await household.BeginAsync(ct);
        if (app.Services.GetRequiredService<ModuleSet>().IsFront)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<Services.ServiceChanges>().NoteGatewayAsync(ct);
        }
        var modules = app.Services.GetRequiredService<ModuleSet>();
        foreach (var module in modules.Here) await module.MigrateAsync(app.Services, ct);
        var parts = app.Services.GetRequiredService<PartsStore>();
        if (modules.IsFront) await parts.InstallAsync(ct);
        await parts.BeatAsync(ct);
        await app.StartAsync(ct);
    }

    /// <summary>Ready means the database answers. It says nothing else: Foyer is on the internet.</summary>
    private sealed class DatabaseCheck(HomeDbContext db) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            try
            {
                await db.Parts.AnyAsync(ct);
                return HealthCheckResult.Healthy();
            }
            catch (NpgsqlException)
            {
                return HealthCheckResult.Unhealthy();
            }
        }
    }
}
