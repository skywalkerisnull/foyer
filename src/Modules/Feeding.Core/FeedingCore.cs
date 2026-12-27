using Feeding.Services;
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

    /// <summary>Hears and tells of changes made by the other program on this database. Needs an <see cref="Npgsql.NpgsqlDataSource"/>.</summary>
    public static IServiceCollection AddChangeSignal(this IServiceCollection services) => services
        .AddSingleton(sp => new ChangeSignal(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetServices<IKeptInMemory>, sp.GetRequiredService<ILogger<ChangeSignal>>()))
        .AddSingleton<IChangeSignal>(sp => sp.GetRequiredService<ChangeSignal>())
        .AddHostedService(sp => sp.GetRequiredService<ChangeSignal>());
}
