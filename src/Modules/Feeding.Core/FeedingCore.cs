using Feeding.Services;
using Feeding.Services.Lumen;
using Feeding.Services.Lumen.Proposals;
using Feeding.Services.Lumen.Tools;
using Feeding.Services.Ui;

namespace Feeding;

public static class FeedingCore
{
    /// <summary>
    /// The services behind everyday logging and charts. Whoever runs them adds a context factory, an <see cref="IRealTimeService"/>
    /// and an <see cref="ITimezoneSessionService"/> of their own. Background work isn't here: only one program may do it.
    /// </summary>
    public static IServiceCollection AddFeedingCore(this IServiceCollection services)
    {
        // Server-side nonce guard against tap-twice and network-retry duplicates on Create calls.
        services.AddMemoryCache();
        services.AddSingleton<SubmissionDedupService>();
        services.AddSingleton<SleepStateSingleton>();
        services.AddSingleton<IKeptInMemory>(sp => sp.GetRequiredService<SleepStateSingleton>());
        services.AddSingleton<WhoGrowthChartService>();

        services.AddScoped<FeedingService>();
        services.AddScoped<MeasurementService>();
        services.AddScoped<FormulaEstimationService>();
        services.AddScoped<FormulaSettingsService>();
        services.AddScoped<ExportService>();
        services.AddScoped<ImportService>();
        services.AddScoped<DatabaseManagementService>();
        services.AddScoped<PumpSessionService>();
        services.AddScoped<SleepSessionService>();
        services.AddScoped<SleepAnalyticsService>();
        services.AddScoped<SolidsService>();
        services.AddScoped<MealService>();
        services.AddScoped<MedicationService>();
        services.AddScoped<FoodReactionService>();
        services.AddScoped<EventService>();
        services.AddScoped<FoodPlanService>();
        services.AddScoped<TimelineDataService>();
        services.AddScoped<UserPreferencesService>();
        services.AddScoped<BabyProfileService>();
        services.AddScoped<ChartDataService>();
        services.AddScoped<ManageFoodsViewModel>();
        return services;
    }

    /// <summary>The assistant, but for who decides what it may do: an <see cref="Services.FeatureFlags.IChatbotCapabilities"/>.</summary>
    public static IServiceCollection AddLumen(this IServiceCollection services, IConfiguration configuration)
    {
        // ── Lumen LLM gateway client (ADR-0001 / ADR-0007) ────────────────────────
        // Typed HttpClient over LiteLLM; the app is the only caller and the key stays
        // server-side. Long timeout for streaming + tool-call loops.
        services.Configure<LiteLlmOptions>(configuration.GetSection(LiteLlmOptions.SectionName));
        services.AddHttpClient<ILiteLlmClient, LiteLlmClient>(c => c.Timeout = TimeSpan.FromMinutes(5));

        // Lumen chat: context/preview builder, read-only tools, registry, orchestrator.
        services.AddScoped<LumenContextService>();
        services.AddScoped<ILumenTool, GetFeedsTool>();
        services.AddScoped<ILumenTool, GetSleepTool>();
        services.AddScoped<ILumenTool, GetMedicationsTool>();
        services.AddScoped<ILumenTool, GetDailySummaryTool>();
        services.AddScoped<ILumenTool, GetMeasurementsTool>();
        services.AddScoped<ILumenTool, GetSolidsTool>();
        services.AddScoped<ILumenTool, GetReactionsTool>();
        services.AddScoped<ILumenTool, GetEventsTool>();
        services.AddScoped<ILumenTool, GetStatusTool>();
        services.AddScoped<Services.Ambient.EnvironmentService>();
        services.AddScoped<ILumenTool, GetEnvironmentTool>();
        // Analytics compute tools (ADR-0009 Wave 1) — server-side rollups + WHO centiles + health summary.
        services.AddScoped<LumenAnalyticsService>();
        services.AddScoped<ILumenTool, GetDayRollupTool>();
        services.AddScoped<ILumenTool, GetGrowthPercentilesTool>();
        services.AddScoped<ILumenTool, GetHealthSummaryTool>();
        // Forecasting tools (ADR-0009 Wave 2) — deterministic predictions from own history.
        services.AddScoped<LumenForecastService>();
        services.AddScoped<ILumenTool, ForecastTool>();
        services.AddScoped<ILumenTool, GetRhythmTool>();
        // Food-catalog insight tools (ADR-0009 Wave 2) — ground meal ideas + recommendations.
        services.AddScoped<LumenFoodService>();
        services.AddScoped<ILumenTool, GetCatalogTool>();
        services.AddScoped<ILumenTool, GetFoodIntroductionsTool>();
        services.AddScoped<ILumenTool, GetPlanTool>();
        services.AddScoped<ILumenTool, GetPlanAdherenceTool>();
        // Write staging tools (ADR-0008) — propose-confirm; gated per-capability at request time.
        services.AddScoped<LumenProposalService>();
        services.AddScoped<ILumenTool, ProposeEventTool>();
        services.AddScoped<ILumenTool, ProposeCatalogChangeTool>();
        services.AddScoped<ILumenTool, ProposeMealPlanTool>();
        services.AddScoped<ILumenToolRegistry, LumenToolRegistry>();
        services.AddScoped<ChatService>();
        return services;
    }

    /// <summary>Hears and tells of changes made by the other program on this database. Needs an <see cref="Npgsql.NpgsqlDataSource"/>.</summary>
    public static IServiceCollection AddChangeSignal(this IServiceCollection services) => services
        .AddSingleton(sp => new ChangeSignal(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetServices<IKeptInMemory>, sp.GetRequiredService<ILogger<ChangeSignal>>()))
        .AddSingleton<IChangeSignal>(sp => sp.GetRequiredService<ChangeSignal>())
        .AddHostedService(sp => sp.GetRequiredService<ChangeSignal>());
}
