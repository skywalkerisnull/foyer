using Microsoft.EntityFrameworkCore;

namespace Prospera.Server.Data;

public sealed partial class ProsperaDbContext(DbContextOptions<ProsperaDbContext> options) : PartDbContext(options)
{
    public DbSet<PersonEntity> People => Set<PersonEntity>();
    public DbSet<AccountEntity> Accounts => Set<AccountEntity>();
    public DbSet<RecordedValueEntity> RecordedValues => Set<RecordedValueEntity>();
    public DbSet<TransactionEntity> Transactions => Set<TransactionEntity>();
    public DbSet<TransactionSplitEntity> TransactionSplits => Set<TransactionSplitEntity>();
    public DbSet<CategoryEntity> Categories => Set<CategoryEntity>();
    public DbSet<CategoryRuleEntity> CategoryRules => Set<CategoryRuleEntity>();
    public DbSet<LinkLotEntity> LinkLots => Set<LinkLotEntity>();
    public DbSet<PaymentAnswerEntity> PaymentAnswers => Set<PaymentAnswerEntity>();
    public DbSet<ImportEntity> Imports => Set<ImportEntity>();
    public DbSet<AccountNumberEntity> AccountNumbers => Set<AccountNumberEntity>();
    public DbSet<AccountNumberKeyEntity> AccountNumberKeys => Set<AccountNumberKeyEntity>();
    public DbSet<ImportAnswerEntity> ImportAnswers => Set<ImportAnswerEntity>();
    public DbSet<ImportGivenIdEntity> ImportGivenIds => Set<ImportGivenIdEntity>();
    public DbSet<BankCategoryEntity> BankCategories => Set<BankCategoryEntity>();
    public DbSet<ImportFileEntity> ImportFiles => Set<ImportFileEntity>();
    public DbSet<ImportRecognisedEntity> ImportRecognised => Set<ImportRecognisedEntity>();
    public DbSet<AccountCsvMappingEntity> AccountCsvMappings => Set<AccountCsvMappingEntity>();
    public DbSet<AccountTermsEntity> AccountTerms => Set<AccountTermsEntity>();
    public DbSet<AccountOffsetEntity> AccountOffsets => Set<AccountOffsetEntity>();
    public DbSet<PayDetailEntity> PayDetails => Set<PayDetailEntity>();
    public DbSet<RentalDetailEntity> RentalDetails => Set<RentalDetailEntity>();
    public DbSet<PersonTaxEntity> PersonTax => Set<PersonTaxEntity>();
    public DbSet<AssumptionsEntity> Assumptions => Set<AssumptionsEntity>();
    public DbSet<RecurringItemEntity> RecurringItems => Set<RecurringItemEntity>();
    public DbSet<RecurringExceptionEntity> RecurringExceptions => Set<RecurringExceptionEntity>();
    public DbSet<BillReminderEntity> BillReminders => Set<BillReminderEntity>();
    public DbSet<CalendarHiddenCategoryEntity> CalendarHiddenCategories => Set<CalendarHiddenCategoryEntity>();
    public DbSet<RecurringDismissalEntity> RecurringDismissals => Set<RecurringDismissalEntity>();
    public DbSet<BudgetEntity> Budgets => Set<BudgetEntity>();
    public DbSet<OwedOpeningEntity> OwedOpenings => Set<OwedOpeningEntity>();
    public DbSet<BudgetAccountEntity> BudgetAccounts => Set<BudgetAccountEntity>();
    public DbSet<EnvelopeEntity> Envelopes => Set<EnvelopeEntity>();
    public DbSet<EnvelopeCategoryEntity> EnvelopeCategories => Set<EnvelopeCategoryEntity>();
    public DbSet<EnvelopeAccountEntity> EnvelopeAccounts => Set<EnvelopeAccountEntity>();
    public DbSet<EnvelopeMoveEntity> EnvelopeMoves => Set<EnvelopeMoveEntity>();
    public DbSet<GoalEntity> Goals => Set<GoalEntity>();
    public DbSet<SecurityEntity> Securities => Set<SecurityEntity>();
    public DbSet<SecurityPastCodeEntity> SecurityPastCodes => Set<SecurityPastCodeEntity>();
    public DbSet<SecuritySplitEntity> SecuritySplits => Set<SecuritySplitEntity>();
    public DbSet<SecurityPriceEntity> SecurityPrices => Set<SecurityPriceEntity>();
    public DbSet<HoldingEntryEntity> HoldingEntries => Set<HoldingEntryEntity>();
    public DbSet<ShareReportEntity> ShareReports => Set<ShareReportEntity>();
    public DbSet<ShareReportNumberEntity> ShareReportNumbers => Set<ShareReportNumberEntity>();
    public DbSet<ShareReportRecognisedEntity> ShareReportRecognised => Set<ShareReportRecognisedEntity>();
    public DbSet<MovementWordEntity> MovementWords => Set<MovementWordEntity>();
    public DbSet<ScenarioEntity> Scenarios => Set<ScenarioEntity>();
    public DbSet<ScenarioChangeEntity> ScenarioChanges => Set<ScenarioChangeEntity>();
    public DbSet<ReconciliationEntity> Reconciliations => Set<ReconciliationEntity>();
    public DbSet<ReconciliationTickEntity> ReconciliationTicks => Set<ReconciliationTickEntity>();
    public DbSet<AssistantAgreementEntity> AssistantAgreements => Set<AssistantAgreementEntity>();
    public DbSet<AssistantCallEntity> AssistantCalls => Set<AssistantCallEntity>();
    public DbSet<FeedConnectionEntity> FeedConnections => Set<FeedConnectionEntity>();
    public DbSet<FeedBankEntity> FeedBanks => Set<FeedBankEntity>();
    public DbSet<FeedAccountEntity> FeedAccounts => Set<FeedAccountEntity>();
    public DbSet<FeedIdEntity> FeedIds => Set<FeedIdEntity>();
    public DbSet<FeedLeftOutEntity> FeedLeftOut => Set<FeedLeftOutEntity>();
    public DbSet<FeedPendingEntity> FeedPending => Set<FeedPendingEntity>();
    public DbSet<FeedTurnEntity> FeedTurns => Set<FeedTurnEntity>();
    public DbSet<FeedPaceEntity> FeedPaces => Set<FeedPaceEntity>();
    public DbSet<RuleCountEntity> RuleCounts => Set<RuleCountEntity>();
    public DbSet<SentFormEntity> SentForms => Set<SentFormEntity>();
    public DbSet<StartAgainEntity> StartAgains => Set<StartAgainEntity>();
    public DbSet<KeptTableEntity> KeptTables => Set<KeptTableEntity>();
    public DbSet<KeptRowEntity> KeptRows => Set<KeptRowEntity>();
    public DbSet<WeekChangeEntity> WeekChanges => Set<WeekChangeEntity>();
    public DbSet<HouseholdMovesEntity> HouseholdMoves => Set<HouseholdMovesEntity>();
    public DbSet<ChangeEntity> Changes => Set<ChangeEntity>();

    /// <summary>Each entity's mapping is an <see cref="IEntityTypeConfiguration{TEntity}"/> beside it.</summary>
    protected override void OnPartModelCreating(ModelBuilder model)
    {
        model.ApplyConfigurationsFromAssembly(typeof(ProsperaDbContext).Assembly);
        model.HasDbFunction(() => Prospera.Server.Budgets.BudgetLines.WidthBucket(default, default!)).HasName("width_bucket").IsBuiltIn();
        if (IsNarrowed) Narrow(model);
        else model.HasTakenBack();
    }
}
