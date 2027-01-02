using Microsoft.Extensions.FileProviders;
using Prospera.Server.Accounts;
using Prospera.Server.Assistant;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Categories;
using Prospera.Server.Changes;
using Prospera.Server.Data;
using Prospera.Server.Feeds;
using Prospera.Server.Feeds.Providers.BankSync;
using Prospera.Server.Feeds.Providers.Redbark;
using Prospera.Server.Flows;
using Prospera.Server.Forecasts;
using Prospera.Server.Goals;
using Prospera.Server.Holdings;
using Prospera.Server.Holdings.Reports;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Loans;
using Prospera.Server.Mcp;
using Prospera.Server.NetWorth;
using Prospera.Server.People;
using Prospera.Server.Reconciliations;
using Prospera.Server.Recurring;
using Prospera.Server.Savings;
using Prospera.Server.Search;
using Prospera.Server.StartAgain;
using Prospera.Server.Transactions;
using Prospera.Server.Web;
using Prospera.Server.Web.Shell;

namespace Prospera.Server;

/// <summary>The household's money: accounts, budgets, bills and the forecast. For adults.</summary>
public sealed class ProsperaModule : IModule, IHasCard
{
    public const string Id = "prospera";

    private const string Files = "/prospera/_assets/";

    public ModuleInfo Info { get; } = new(Id, "Prospera", "Money", "prospera", "var(--t-prospera)",
        [
            new(ProsperaAddress.Home, "Home", "home",
                ["/prospera/net-worth", "/prospera/in-and-out", "/prospera/attention", "/prospera/search", "/prospera/profile", "/prospera/categories", "/prospera/people", "/prospera/export", "/prospera/changes"]),
            new("/prospera/week", "Budget", "week", ["/prospera/recurring", "/prospera/settle"]),
            new("/prospera/accounts", "Accounts", "bank", ["/prospera/loans", "/prospera/shares", "/prospera/reconcile"]),
            new("/prospera/goals", "Plan", "up", ["/prospera/forecast", "/prospera/whatif"]),
            new("/prospera/transactions", "Activity", "list", ["/prospera/transfers", "/prospera/flow", "/prospera/import", "/prospera/bank-feeds"]),
        ],
        // The bank feeds page, which Foyer's Connections page links to.
        ["bank-feeds.v1"],
        AdultsOnly: true,
        StartsClosed: true,
        // Its own rules refuse a child, whatever is said here.
        NoChildren: true,
        Stylesheets: [.. ((string[])["tokens", "app", "home", "budget", "accounts", "plan", "activity", "setup"]).Select(n => $"{Files}css/{n}.css")],
        // In this order: a panel's links are its own before pages.js looks at them.
        Scripts: [.. ((string[])["app", "panel", "pages", "charts", "drop"]).Select(n => $"{Files}js/{n}.js")],
        OwnStyles: true, Permissions: ProsperaPolicies.Permissions, KeepsNothing: true, Settings: ProsperaSettings.All, Notifications: [BillReminders.Kind],
        Calendar: new("Bills, money in and transfers on the day they're due", ProsperaSettings.CalendarKinds),
        Plain: new("Money", "Your accounts, the bills that are coming and what’s left to spend."));

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(ProsperaModule).Assembly, "assets");

    public Type Card => typeof(HomeCard);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabaseOfItsOwn<ProsperaDbContext>(Id);
        services.AddScoped<CurrentPerson>();
        services.AddSingleton<AskedCounts>();
        services.AddScoped<PersonClock>();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, MemberHandler>();
        services.AddAuthorizationBuilder().AddPolicy(ProsperaPolicies.Member, p => p.RequireAuthenticatedUser().AddRequirements(new MemberRequirement()));

        services.AddScoped<ChangeRecorder>();
        services.AddScoped<AccountBalances>();
        services.AddScoped<ImportSecrets>();
        services.AddScoped<RecurringOccurrences>();
        services.AddScoped<StraightThroughFinder>();
        services.AddScoped<PaymentLinker>();
        services.AddScoped<PaymentSettler>();
        services.AddScoped<BudgetLines>();
        services.AddScoped<WeekRule>();
        services.AddScoped<BudgetGrpcService>(); // goals read envelopes' figures from it
        services.AddScoped<PlanBuilder>();
        services.AddScoped<ForecastRunner>();
        services.AddSingleton<SideBySide>();
        services.AddSingleton<HouseholdMemory>();
        services.AddScoped<HouseholdReading>();
        services.AddScoped<GoalGrpcService>(); // asked by the memory, in a scope of its own
        services.AddScoped<RecurringSuggestions>();
        services.AddScoped<ComingBills>();
        services.AddSingleton<ComingBillsMemory>();
        services.AddSingleton<SuggestionsMemory>();
        services.AddScoped<BillReminders>();
        services.AddHostedService<BillReminderWorker>();
        // Adding a loan calls on all three, in one transaction.
        services.AddScoped<AccountGrpcService>();
        services.AddScoped<TransactionGrpcService>(); // reconciling adds through it
        services.AddScoped<ForecastGrpcService>();
        services.AddScoped<RecurringGrpcService>();
        services.AddHostedService<ImportDraftCleaner>();
        services.AddHostedService<ImportLinker>();
        services.AddHostedService<AssistantCallCleaner>();
        services.AddSingleton<SentForms>();
        services.AddHostedService<SentFormCleaner>();
        services.AddScoped<KeptCopies>();
        services.AddHostedService<KeptCopyCleaner>();

        // Bank feeds. Off until somebody adds a connection. Another provider is another two lines here.
        services.AddHttpClient(BankSyncClient.Name, BankSyncClient.Configure).ConfigurePrimaryHttpMessageHandler(BankSyncClient.CreateHandler).RemoveAllLoggers();
        services.AddSingleton<IBankFeedProvider, BankSyncProvider>();
        services.AddHttpClient(RedbarkClient.Name, RedbarkClient.Configure).ConfigurePrimaryHttpMessageHandler(RedbarkClient.CreateHandler).RemoveAllLoggers();
        services.AddSingleton<IBankFeedProvider, RedbarkProvider>();
        services.AddSingleton<FeedProviders>();
        services.AddSingleton<FeedSecrets>();
        services.AddScoped<PendingPayments>();
        services.AddSingleton<FeedRounds>();
        services.AddScoped<ImportGrpcService>(); // what a round fetched is saved through it
        services.AddSingleton<FeedWorker>(); // the page wakes it
        services.AddHostedService(s => s.GetRequiredService<FeedWorker>());

        // Prospera's own services only: a failure's message can quote what it was about, so it goes neither to the caller nor to the log.
        var grpc = services.AddGrpc();
        Guard<PeopleGrpcService>(grpc);
        Guard<AccountGrpcService>(grpc);
        Guard<TransactionGrpcService>(grpc);
        Guard<CategoryGrpcService>(grpc);
        // Fixed as it starts, so for the largest file there can ever be. The one in force is asked for with each file.
        Guard<ImportGrpcService>(grpc, ImportLimits.Widest.CallBytes);
        Guard<NetWorthGrpcService>(grpc);
        Guard<RecurringGrpcService>(grpc);
        Guard<BudgetGrpcService>(grpc);
        Guard<ChangeGrpcService>(grpc);
        Guard<ForecastGrpcService>(grpc);
        Guard<ScenarioGrpcService>(grpc);
        Guard<ShareGrpcService>(grpc);
        Guard<ShareReportGrpcService>(grpc, ShareReportGrpcService.MaxRequestBytes);
        Guard<GoalGrpcService>(grpc);
        Guard<BankFeedGrpcService>(grpc);
        Guard<ReconciliationGrpcService>(grpc);
        Guard<FlowGrpcService>(grpc);
        Guard<LoanInterestGrpcService>(grpc);
        Guard<LoanGrpcService>(grpc);
        Guard<LoanNotesGrpcService>(grpc);
        Guard<PaidRatesGrpcService>(grpc);
        Guard<SearchGrpcService>(grpc);
        Guard<AssistantGrpcService>(grpc);
        Guard<StartAgainGrpcService>(grpc);

        AddClient(services, configuration);
        services.AddSingleton<HouseholdMoments>();
        services.AddSingleton<AttentionMemory>();
        services.AddScoped<Attention>();
        services.AddScoped<PageState>();
        services.AddSingleton<ExportTurn>();
        services.AddScoped<IAttention, ShellAttention>();
        services.AddScoped<ISearch, ShellSearch>();
        services.AddScoped<IDates, ShellDates>();
        services.AddScoped<IKeepsSettings, ShellSettings>();
        services.AddScoped<ISetup, ShellSetup>();
        services.AddScoped<IMovesHome, ShellMove>();
    }

    public void AddClient(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient<ProsperaApiClient>(c =>
            {
                c.BaseAddress = new Uri(configuration.SelfAddress(), Id + "/");
                // Each request has its own limit (ProsperaApiClient.LimitOf).
                c.Timeout = ProsperaApiClient.Longest;
            })
            // Straight to this same process: a token never goes by way of a proxy, or on to another address.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            .AddHttpMessageHandler<AccessTokenHandler>();

        // What the tools for assistants need, and no more: in the front of a split Foyer nothing else of Prospera's is there.
        services.AddSingleton<HomeChoices>();
        services.AddSingleton<HouseholdClock>();
        services.AddSingleton<RuleQuestion>();
        services.AddSingleton(new AssistantLimit());
        services.AddSingleton<AssistantPace>();
        services.AddSingleton<AssistantTurns>();
        services.AddScoped<AssistantNote>();
        services.AddScoped<AssistantGate>();
    }

    /// <summary>They run in Foyer's front, wherever Prospera does, so they have only what <see cref="AddClient"/> adds. <see cref="AssistantGate"/> stands before every one.</summary>
    public IReadOnlyList<Type> Tools => McpSetup.Tools;
    public string ToolsGuide => McpSetup.Guide;

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGrpcService<PeopleGrpcService>();
        routes.MapGrpcService<AccountGrpcService>();
        routes.MapGrpcService<TransactionGrpcService>();
        routes.MapGrpcService<CategoryGrpcService>();
        routes.MapGrpcService<ImportGrpcService>();
        routes.MapGrpcService<NetWorthGrpcService>();
        routes.MapGrpcService<RecurringGrpcService>();
        routes.MapGrpcService<BudgetGrpcService>();
        routes.MapGrpcService<ChangeGrpcService>();
        routes.MapGrpcService<ForecastGrpcService>();
        routes.MapGrpcService<ScenarioGrpcService>();
        routes.MapGrpcService<ShareGrpcService>();
        routes.MapGrpcService<ShareReportGrpcService>();
        routes.MapGrpcService<GoalGrpcService>();
        routes.MapGrpcService<BankFeedGrpcService>();
        routes.MapGrpcService<ReconciliationGrpcService>();
        routes.MapGrpcService<FlowGrpcService>();
        routes.MapGrpcService<LoanInterestGrpcService>();
        routes.MapGrpcService<LoanGrpcService>();
        routes.MapGrpcService<LoanNotesGrpcService>();
        routes.MapGrpcService<PaidRatesGrpcService>();
        routes.MapGrpcService<SearchGrpcService>();
        routes.MapGrpcService<AssistantGrpcService>();
        routes.MapGrpcService<StartAgainGrpcService>();
        routes.MapGroup("").RequireAuthorization(ProsperaPolicies.Member).MapWebEndpoints();
    }

    public IReadOnlyList<Foyer.KeptBack> KeptBack { get; } =
    [
        new("people", Foyer.KeptBack.SignIn, "issuer", "subject"),
        new("start_agains", Foyer.KeptBack.SignIn, "by_issuer", "by_subject"),
        new("feed_connections", "A key to a bank’s records. Connect it again from the new place.", "secret"),
        new("feed_banks", "What a bank’s connection is asked by.", "ref", "ref_print"),
        new("feed_accounts", "What a bank’s connection is asked by, and a print of an account’s number.", "ref", "ref_print", "number_print", "bsb_print"),
        new("feed_turns", "When each connection is asked next."),
        new("feed_paces", "When each connection is asked next."),
        new("account_numbers", "Prints of account numbers, to know a file by. They can’t be read, and nothing else could use them."),
        new("share_report_numbers", "Prints of account numbers, to know a file by. They can’t be read, and nothing else could use them."),
        new("account_number_keys", "The key those prints were made with."),
        new("imports", "A file that was being looked through, and a print of its account’s number. What was brought in is in transactions.", "content", "file_bsb_print", "file_number_print"),
        new("import_files", "A file that was being looked through. What was brought in is in transactions."),
        new("share_reports", "A report that was being looked through. What was brought in is in holding_entries.", "content"),
        new("sent_forms", "Which forms were sent, so that none is done twice."),
        new("rule_counts", "How many payments each rule would find, worked out again when it’s wanted."),
        new("household_version", "A count that moves as anything changes."),
        new("What “Start again” kept", "The records as they were before somebody started again or put some back. They go by themselves within days. To have them in a copy, put them back first.") { IsElsewhere = true },
    ];

    public async Task MigrateAsync(IServiceProvider services, CancellationToken ct)
    {
        // A time zone that doesn't exist stops the start, not the first page that asks for today.
        _ = services.GetRequiredService<HouseholdClock>().Today();
        await ProsperaDatabase.PrepareAsync(services, ct);
        await ModuleDatabase.MigrateItsOwnAsync<ProsperaDbContext>(services, Id, ct);
        await ProsperaDatabase.WatchAsync(services, ct);
        await services.AddStarterCategoriesAsync();
        await services.AddMissingBudgetsAsync();
    }

    private static void Guard<TService>(Grpc.AspNetCore.Server.IGrpcServerBuilder grpc, int? maxRequestBytes = null) where TService : class =>
        grpc.AddServiceOptions<TService>(o =>
        {
            o.Interceptors.Add<RpcFailureInterceptor>();
            if (maxRequestBytes is { } most) o.MaxReceiveMessageSize = most;
        });
}
