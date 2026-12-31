using System.Text.RegularExpressions;

namespace Foyer.UnitTests;

/// <summary>The parts speak to the database through EF Core (ADR-0021). What SQL there is, is here with its reason.</summary>
public sealed partial class RawSqlTests
{
    private static readonly Dictionary<string, string> Kept = new()
    {
        ["Foyer.Shared/Data/TurnTaking.cs"] = "a turn is a PostgreSQL function",
        ["Foyer.Shared/Data/Upserts.cs"] = "what the parts use in place of their own",
        ["Foyer.Shared/ModuleDatabase.cs"] = "schemas and the migrations' turn come before any model",
    };

    // Written before ADR-0021, and to be moved to EF Core. Only ever shorter.
    private static readonly string[] Owing =
    [
        "Foyer.Host/Assistants/AssistantStore.cs",
        "Foyer.Host/Auth/KeptSignIns.cs",
        "Foyer.Host/Calendar/CalendarGrpcService.cs",
        "Foyer.Host/Calendar/CalendarReader.cs",
        "Foyer.Host/Calendar/WebCalendars.cs",
        "Foyer.Host/Connections/ConnectionStore.cs",
        "Foyer.Host/FoyerApp.cs",
        "Foyer.Host/Home/AccessGrpcService.cs",
        "Foyer.Host/Home/ClearedAttention.cs",
        "Foyer.Host/Home/HouseholdSettings.cs",
        "Foyer.Host/Home/LettingIn.cs",
        "Foyer.Host/Home/OldPlaces.cs",
        "Foyer.Host/Home/People.cs",
        "Foyer.Host/Home/PersonDirectory.cs",
        "Foyer.Host/Home/SettingChanges.cs",
        "Foyer.Host/Home/ShellData.cs",
        "Foyer.Host/Infrastructure/BeforeReplaced.cs",
        "Foyer.Host/Infrastructure/SentChanges.cs",
        "Foyer.Host/Lumen/LumenGrpcService.cs",
        "Foyer.Host/Models/ModelCount.cs",
        "Foyer.Host/Notifications/HeardBackQueue.cs",
        "Foyer.Host/Notifications/Notices.cs",
        "Foyer.Host/Notifications/Notifier.cs",
        "Foyer.Host/Notifications/QuietHours.cs",
        "Foyer.Host/Notifications/VapidKeys.cs",
        "Foyer.Host/Parts/PartsStore.cs",
        "Foyer.Host/Weather/WeatherStore.cs",

        "Modules/Feeding.Core/Data/FeedingContext.cs",
        "Modules/Feeding.Core/Services/ChangeSignal.cs",

        "Modules/Feeding.Module/Api/Clearing.cs",
        "Modules/Feeding.Module/Api/FileGrpcService.cs",
        "Modules/Feeding.Module/Api/Kept.cs",
        "Modules/Feeding.Module/Api/PlanGrpcService.cs",
        "Modules/Feeding.Module/Api/Records.cs",
        "Modules/Feeding.Module/Api/RoomReadings.cs",
        "Modules/Feeding.Module/Api/Sittings.cs",
        "Modules/Feeding.Module/Api/Turns.cs",

        "Modules/Mise/Coles/ProductCache.cs",
        "Modules/Mise/Cooking/CookSessionStore.cs",
        "Modules/Mise/Cooking/Help/CookHelpGrpcService.cs",
        "Modules/Mise/Cooking/Help/CookHelpStore.cs",
        "Modules/Mise/Cooking/KitchenTimerGrpcService.cs",
        "Modules/Mise/Cooking/KitchenTimerNews.cs",
        "Modules/Mise/Household/PeopleGrpcService.cs",
        "Modules/Mise/Household/PersonDirectory.cs",
        "Modules/Mise/Plans/MealPlanGrpcService.cs",
        "Modules/Mise/Plans/MealServings.cs",
        "Modules/Mise/Plans/WeekRule.cs",
        "Modules/Mise/Plans/WeekStartGrpcService.cs",
        "Modules/Mise/Products/ProductLinkGrpcService.cs",

        "Modules/Potager/Api/BedGrpcService.cs",
        "Modules/Potager/Api/Boxes.cs",
        "Modules/Potager/Api/GardenGrpcService.cs",
        "Modules/Potager/Api/HarvestGrpcService.cs",
        "Modules/Potager/Api/JobGrpcService.cs",
        "Modules/Potager/Api/MapPlaces.cs",
        "Modules/Potager/Api/PlantGrpcService.cs",
        "Modules/Potager/Api/PlantingGrpcService.cs",
        "Modules/Potager/Api/SprayGrpcService.Diary.cs",
        "Modules/Potager/Api/Sprayings.cs",
        "Modules/Potager/Api/SupportGrpcService.cs",
        "Modules/Potager/Notifications/FillNotices.cs",
        "Modules/Potager/Notifications/FrostNotices.cs",
        "Modules/Potager/Notifications/SowNotices.cs",

        "Modules/Prospera/Accounts/AccountGrpcService.cs",
        "Modules/Prospera/Assistant/AssistantAgreements.cs",
        "Modules/Prospera/Auth/RuleQuestion.cs",
        "Modules/Prospera/Budgets/BudgetGrpcService.WeekStart.cs",
        "Modules/Prospera/Budgets/BudgetGrpcService.cs",
        "Modules/Prospera/Budgets/BudgetSetup.cs",
        "Modules/Prospera/Budgets/WeekRule.cs",
        "Modules/Prospera/Categories/CategoryGrpcService.cs",
        "Modules/Prospera/Categories/StarterCategories.cs",
        "Modules/Prospera/Data/AccountLocks.cs",
        "Modules/Prospera/Data/HouseholdVersion.cs",
        "Modules/Prospera/Data/ProsperaDatabase.cs",
        "Modules/Prospera/Feeds/BankFeedGrpcService.cs",
        "Modules/Prospera/Feeds/FeedPace.cs",
        "Modules/Prospera/Feeds/FeedRounds.cs",
        "Modules/Prospera/Feeds/PendingPayments.cs",
        "Modules/Prospera/Forecasts/ForecastGrpcService.Details.cs",
        "Modules/Prospera/Forecasts/ScenarioGrpcService.cs",
        "Modules/Prospera/Goals/GoalGrpcService.cs",
        "Modules/Prospera/Holdings/Reports/ShareReportGrpcService.cs",
        "Modules/Prospera/Holdings/ShareGrpcService.Securities.cs",
        "Modules/Prospera/Imports/ImportDraftCleaner.cs",
        "Modules/Prospera/Imports/ImportGrpcService.Feeds.cs",
        "Modules/Prospera/Imports/ImportGrpcService.Together.cs",
        "Modules/Prospera/Imports/ImportGrpcService.cs",
        "Modules/Prospera/Imports/ImportSecrets.cs",
        "Modules/Prospera/Imports/MovedOpenings.cs",
        "Modules/Prospera/Recurring/BillReminders.cs",
        "Modules/Prospera/Recurring/RecurringGrpcService.cs",
        "Modules/Prospera/StartAgain/KeptCopies.cs",
        "Modules/Prospera/Transactions/PaymentLinker.cs",
        "Modules/Prospera/Transactions/StraightThrough.cs",
        "Modules/Prospera/Transactions/TransactionGrpcService.Learnt.cs",
        "Modules/Prospera/Transactions/TransferCandidates.cs",
        "Modules/Prospera/Web/Forms/SentForms.cs",

        "Modules/Tablinum/Data/TablinumDbContext.cs",
        "Modules/Tablinum/Things/PaperGrpcService.cs",
        "Modules/Tablinum/Things/ThingGrpcService.cs",
        "Modules/Tablinum/Upkeep/ConsumableGrpcService.cs",
        "Modules/Tablinum/Upkeep/TradeGrpcService.cs",
        "Modules/Tablinum/Upkeep/UpkeepGrpcService.cs",
    ];

    [Fact]
    public void A_part_has_no_sql_of_its_own()
    {
        var src = Path.Combine(Root(), "src");
        var with = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .Where(f => !f.Split('/').Any(d => d is "obj" or "bin" or "Migrations") && Sql().IsMatch(File.ReadAllText(Path.Combine(src, f)))).Order(StringComparer.Ordinal).ToList();
        Assert.Empty(with.Except(Kept.Keys).Except(Owing));
        // One that has none now comes off the list.
        Assert.Empty(Kept.Keys.Concat(Owing).Except(with));
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        return at.FullName;
    }

    [GeneratedRegex(@"\.(SqlQuery|FromSql|ExecuteSql)\w*[(<]|\bNpgsqlCommand\b|\.CreateCommand\(\S")]
    private static partial Regex Sql();
}
