using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Accounts;
using Prospera.Server.Assistant;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Categories;
using Prospera.Server.Changes;
using Prospera.Server.Data;
using Prospera.Server.Flows;
using Prospera.Server.Forecasts;
using Prospera.Server.Goals;
using Prospera.Server.Holdings;
using Prospera.Server.Imports;
using Prospera.Server.Infrastructure;
using Prospera.Server.Loans;
using Prospera.Server.Mcp;
using Prospera.Server.NetWorth;
using Prospera.Server.People;
using Prospera.Server.Recurring;
using Prospera.Server.Search;
using Prospera.Server.Transactions;
using Prospera.Server.Web;
using Prospera.Server.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.AddProsperaTelemetry();
builder.Services.AddSingleton(_ => Hosting.BuildDataSource(builder.Configuration));
// Sensitive data logging stays off, in development too: it would put names and amounts in the log.
builder.Services.AddDbContext<ProsperaDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<HouseholdClock>();
builder.Services.AddSingleton<AssetVersions>();
builder.Services.AddProsperaForwardedHeaders(builder.Configuration);
builder.Services.AddProsperaDataProtection(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddProsperaAuth(builder.Configuration);

builder.Services.AddScoped<ChangeRecorder>();
builder.Services.AddScoped<AccountBalances>();
builder.Services.AddScoped<ImportSecrets>();
builder.Services.AddScoped<RecurringOccurrences>();
builder.Services.AddScoped<PaymentLinker>();
builder.Services.AddScoped<PaymentSettler>();
builder.Services.AddScoped<BudgetLines>();
builder.Services.AddScoped<BudgetGrpcService>(); // goals read envelopes' figures from it
builder.Services.AddScoped<PlanBuilder>();
builder.Services.AddScoped<ForecastRunner>();
builder.Services.AddSingleton<HouseholdMemory>();
builder.Services.AddScoped<HouseholdReading>();
builder.Services.AddScoped<GoalGrpcService>(); // asked by the memory, in a scope of its own
builder.Services.AddScoped<RecurringSuggestions>();
// Adding a loan calls on all three, in one transaction.
builder.Services.AddScoped<AccountGrpcService>();
builder.Services.AddScoped<Prospera.Server.Transactions.TransactionGrpcService>(); // reconciling adds through it
builder.Services.AddScoped<ForecastGrpcService>();
builder.Services.AddScoped<RecurringGrpcService>();

// The API: proto-defined gRPC services, served as REST/JSON through google.api.http transcoding.
builder.Services.AddGrpc(o => o.Interceptors.Add<RpcFailureInterceptor>()).AddJsonTranscoding(o =>
    // Error details (google.rpc.BadRequest) must be resolvable to render as JSON.
    o.TypeRegistry = Google.Protobuf.Reflection.TypeRegistry.FromMessages(Google.Rpc.BadRequest.Descriptor))
    .AddServiceOptions<ImportGrpcService>(o => o.MaxReceiveMessageSize = ImportGrpcService.MaxRequestBytes);
builder.Services.AddHostedService<ImportDraftCleaner>();
builder.Services.AddHostedService<AssistantCallCleaner>();

// The web front end: static SSR + htmx, reaching data only through the API's REST routes.
builder.Services.AddTransient<AccessTokenHandler>();
builder.Services.AddHttpClient<ProsperaApiClient>(c => c.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? AuthSetup.DefaultApiBaseUrl))
    // Straight to this same process: a token never goes by way of a proxy, or on to another address.
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    .AddHttpMessageHandler<AccessTokenHandler>();
builder.Services.AddRazorComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddSingleton<Prospera.Server.Infrastructure.HouseholdMoments>();
builder.Services.AddSingleton<AttentionMemory>();
builder.Services.AddScoped<Attention>();
builder.Services.AddAntiforgery(o => { o.Cookie.Name = "prospera.af"; o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; });
// Only where it is set up for (Auth:AssistantAudience): an MCP server through which AI assistants read, and nothing else.
var assistants = builder.Services.AddAssistants(builder.Configuration);
builder.Services.AddScoped<PageState>();
builder.Services.AddPageCompression();
builder.Services.AddSingleton<ExportTurn>();
builder.Services.AddExceptionHandler<PageFailureLog>();

builder.Services.AddSingleton<DatabaseHealthCheck>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

var app = builder.Build();

// A time zone that doesn't exist stops the start, not the first page that asks for today.
_ = app.Services.GetRequiredService<HouseholdClock>().Today();
await app.MigrateDatabaseAsync();
await app.AddStarterCategoriesAsync();
await app.AddMissingBudgetsAsync();

app.UseForwardedHeaders();
app.UseProsperaSecurityHeaders();
app.UsePageCompression();
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    // Prospera is internet-facing: a failure renders the error page, never its details.
    app.UseProsperaErrorPages();
}

// A file asked for by its content (AssetVersions) is kept for good. Anything else is asked about each time.
var assets = app.Services.GetRequiredService<AssetVersions>();
// Phones and older browsers also look here whatever the page says, without a session: a redirect to sign in is no icon.
app.Use((context, next) =>
{
    context.Request.Path = context.Request.Path.Value switch
    {
        "/apple-touch-icon.png" or "/apple-touch-icon-precomposed.png" => "/icons/apple-touch-icon.png",
        "/favicon.ico" => "/icons/favicon-32.png",
        _ => context.Request.Path,
    };
    return next(context);
});
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = assets.CacheControl(c.Context.Request) });
app.UseNoStore();
app.UseAuthentication();
app.UseMiddleware<EndedSessionMiddleware>();
app.UseAuthorization();
if (assistants) app.UseRateLimiter(); // after authorization: strangers can't use the limit up
app.UseMiddleware<UploadLimitMiddleware>();
app.UseAntiforgery();
app.UseMiddleware<ApiFailureMiddleware>();
app.UseMiddleware<PersonMiddleware>();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

app.MapGrpcService<PeopleGrpcService>();
app.MapGrpcService<AccountGrpcService>();
app.MapGrpcService<TransactionGrpcService>();
app.MapGrpcService<CategoryGrpcService>();
app.MapGrpcService<ImportGrpcService>();
app.MapGrpcService<NetWorthGrpcService>();
app.MapGrpcService<RecurringGrpcService>();
app.MapGrpcService<BudgetGrpcService>();
app.MapGrpcService<ChangeGrpcService>();
app.MapGrpcService<ForecastGrpcService>();
app.MapGrpcService<ScenarioGrpcService>();
app.MapGrpcService<ShareGrpcService>();
app.MapGrpcService<GoalGrpcService>();
app.MapGrpcService<Prospera.Server.Reconciliations.ReconciliationGrpcService>();
app.MapGrpcService<FlowGrpcService>();
app.MapGrpcService<LoanInterestGrpcService>();
app.MapGrpcService<LoanGrpcService>();
app.MapGrpcService<SearchGrpcService>();
app.MapGrpcService<AssistantGrpcService>();
if (assistants) app.MapAssistants();
app.MapWebEndpoints();
app.MapRazorComponents<App>();

app.Run();

public partial class Program;
