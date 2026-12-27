using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;
using AssumptionKey = Prospera.Contracts.V1.AssumptionKey;
using Frequency = Prospera.Forecasting.Frequency;
using Indexation = Prospera.Contracts.V1.Indexation;
using RateScope = Prospera.Contracts.V1.RateScope;
using RepaymentType = Prospera.Contracts.V1.RepaymentType;

namespace Prospera.Server.Data;

/// <summary>A named list of changes to the forecast. Adding, changing or moving one of them locks this row first.</summary>
public sealed class ScenarioEntity
{
    public const int NameMax = 60;
    public const int NoteMax = 500;
    public const int ChangesMax = 100;

    public Guid Id { get; set; }
    public required string Name { get; set; }
    public string Note { get; set; } = "";
    /// <summary>Who added it; null once they have been deleted.</summary>
    public Guid? CreatedBy { get; set; }
    public List<ScenarioChangeEntity> Changes { get; set; } = [];
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>What a change does. The names are those of the contract's messages, and are stored.</summary>
public enum ChangeKind
{
    SetRate, ShiftRates, SetRepayment, SetRepaymentType, Refinance, OneOff, AddFlow, ChangeFlow, EndFlow, ChangeSpending, ChangePay, AddPay, BuyCar, BuyProperty, SetAssumption,
}

/// <summary>
/// One change of a scenario. A column is used by every kind that has that figure, and is null for the others. Accounts, items,
/// envelopes and people are named by id without a foreign key: one that is deleted leaves the change in place, to be left out of
/// a run and reported.
/// </summary>
public sealed class ScenarioChangeEntity
{
    public Guid Id { get; set; }
    public Guid ScenarioId { get; set; }
    /// <summary>From 1.</summary>
    public int Position { get; set; }
    public ChangeKind Kind { get; set; }

    /// <summary>The account, flow, pay or spending it changes; null for all spending, and for a change that isn't about one.</summary>
    public Guid? SubjectId { get; set; }
    /// <summary>What that was called when this was saved, for when it is gone.</summary>
    public string? SubjectName { get; set; }
    /// <summary>What to call something new.</summary>
    public string? Name { get; set; }
    /// <summary>The day it happens, or the first day of it.</summary>
    public DateOnly? From { get; set; }
    /// <summary>The last day of it; null when it lasts.</summary>
    public DateOnly? To { get; set; }

    public int? RateBp { get; set; }
    public int? DeltaBp { get; set; }
    public RateScope? Scope { get; set; }
    /// <summary>The new amount: a repayment, a one-off, each payment of a flow, or a week's spending.</summary>
    public long? AmountCents { get; set; }
    /// <summary>The new amount as a part of the old one.</summary>
    public int? PercentBp { get; set; }
    public Frequency? Frequency { get; set; }
    public RepaymentType? RepaymentType { get; set; }
    public DateOnly? InterestOnlyUntil { get; set; }
    public DateOnly? TermEnds { get; set; }
    public long? CostsCents { get; set; }

    /// <summary>Where money leaves: a one-off, a bill or transfer, a deposit, or the costs of a refinance.</summary>
    public Guid? FromAccountId { get; set; }
    /// <summary>Where money arrives: a one-off, income or a transfer, or a pay.</summary>
    public Guid? ToAccountId { get; set; }
    /// <summary>What repays a loan taken out for a purchase, and runs what was bought.</summary>
    public Guid? PaidFromAccountId { get; set; }

    public RecurringKind? FlowKind { get; set; }
    public Indexation? Indexation { get; set; }
    public int? OwnRateBp { get; set; }
    public bool? Taxable { get; set; }

    public Guid? PersonId { get; set; }
    public long? GrossYearlyCents { get; set; }
    public long? NetPerPayCents { get; set; }
    public long? SacrificePerPayCents { get; set; }
    public Guid? SuperAccountId { get; set; }

    public long? PriceCents { get; set; }
    public long? DepositCents { get; set; }
    /// <summary>A loan's term, in months for a car and in years for a property.</summary>
    public int? Months { get; set; }
    public int? Years { get; set; }
    public int? InterestOnlyYears { get; set; }
    /// <summary>What is bought gains this in value a year: negative for a car.</summary>
    public int? GrowthBp { get; set; }
    public long? YearlyCostsCents { get; set; }
    public bool? Investment { get; set; }
    public long? WeeklyRentCents { get; set; }
    public long? CapitalWorksYearlyCents { get; set; }
    public bool? NewBuild { get; set; }
    public List<ScenarioChangeOwnerEntity> Owners { get; set; } = [];

    public AssumptionKey? Assumption { get; set; }
    public int? ValueBp { get; set; }

    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>Who owns what a change buys.</summary>
public sealed class ScenarioChangeOwnerEntity
{
    public Guid ChangeId { get; set; }
    public Guid PersonId { get; set; }
    public int BasisPoints { get; set; }
}

internal sealed class ScenarioConfiguration : IEntityTypeConfiguration<ScenarioEntity>
{
    public void Configure(EntityTypeBuilder<ScenarioEntity> e)
    {
        e.ToTable("scenarios");
        e.HasKey(s => s.Id);
        e.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(s => s.Name).HasColumnName("name").HasMaxLength(ScenarioEntity.NameMax);
        e.Property(s => s.Note).HasColumnName("note").HasMaxLength(ScenarioEntity.NoteMax);
        e.Property(s => s.CreatedBy).HasColumnName("created_by");
        e.Property(s => s.Version).IsRowVersion();
        e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        e.HasMany(s => s.Changes).WithOne().HasForeignKey(c => c.ScenarioId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ScenarioChangeConfiguration : IEntityTypeConfiguration<ScenarioChangeEntity>
{
    public void Configure(EntityTypeBuilder<ScenarioChangeEntity> e)
    {
        e.ToTable("scenario_changes", t =>
        {
            Needs("rate", "'SetRate', 'Refinance', 'BuyCar', 'BuyProperty'", "rate_bp");
            Needs("subject", "'SetRate', 'SetRepayment', 'SetRepaymentType', 'Refinance', 'ChangeFlow', 'EndFlow', 'ChangePay'", "subject_id");
            Needs("from", "'SetRate', 'ShiftRates', 'SetRepayment', 'SetRepaymentType', 'Refinance', 'OneOff', 'AddFlow', 'ChangeFlow', 'EndFlow', 'ChangeSpending', 'ChangePay', 'AddPay', 'BuyCar', 'BuyProperty'", "from_date");
            Needs("shift", "'ShiftRates'", "delta_bp, rate_scope");
            Needs("repayment_type", "'SetRepaymentType', 'BuyProperty'", "repayment_type");
            Needs("refinance", "'Refinance'", "term_ends, costs_cents");
            Needs("named", "'OneOff', 'AddFlow', 'AddPay', 'BuyCar', 'BuyProperty'", "name");
            Needs("amount", "'SetRepayment', 'OneOff', 'AddFlow'", "amount_cents");
            Needs("flow", "'AddFlow'", "flow_kind, frequency, indexation, taxable");
            Needs("pay", "'AddPay'", "person_id, to_account_id, gross_yearly_cents, sacrifice_per_pay_cents, frequency");
            Needs("bought", "'BuyCar', 'BuyProperty'", "price_cents, deposit_cents, growth_bp");
            Needs("car", "'BuyCar'", "months, frequency");
            Needs("property", "'BuyProperty'", "years, interest_only_years, costs_cents, yearly_costs_cents, investment, weekly_rent_cents, capital_works_yearly_cents, new_build");
            Needs("assumption", "'SetAssumption'", "assumption, value_bp");
            t.HasCheckConstraint("ck_scenario_changes_new_amount", "kind NOT IN ('ChangeFlow', 'ChangeSpending') OR num_nonnulls(amount_cents, percent_bp) = 1");
            t.HasCheckConstraint("ck_scenario_changes_new_pay", "kind <> 'ChangePay' OR num_nonnulls(gross_yearly_cents, percent_bp) > 0");

            void Needs(string name, string kinds, string columns) => t.HasCheckConstraint($"ck_scenario_changes_{name}", $"kind NOT IN ({kinds}) OR num_nulls({columns}) = 0");
        });
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(c => c.ScenarioId).HasColumnName("scenario_id");
        e.Property(c => c.Position).HasColumnName("position");
        e.Property(c => c.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.SubjectId).HasColumnName("subject_id");
        e.Property(c => c.SubjectName).HasColumnName("subject_name").HasMaxLength(200);
        e.Property(c => c.Name).HasColumnName("name").HasMaxLength(RecurringItemEntity.NameMax);
        e.Property(c => c.From).HasColumnName("from_date");
        e.Property(c => c.To).HasColumnName("to_date");
        e.Property(c => c.RateBp).HasColumnName("rate_bp");
        e.Property(c => c.DeltaBp).HasColumnName("delta_bp");
        e.Property(c => c.Scope).HasColumnName("rate_scope").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.AmountCents).HasColumnName("amount_cents");
        e.Property(c => c.PercentBp).HasColumnName("percent_bp");
        e.Property(c => c.Frequency).HasColumnName("frequency").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.RepaymentType).HasColumnName("repayment_type").HasConversion<string>().HasMaxLength(30);
        e.Property(c => c.InterestOnlyUntil).HasColumnName("interest_only_until");
        e.Property(c => c.TermEnds).HasColumnName("term_ends");
        e.Property(c => c.CostsCents).HasColumnName("costs_cents");
        e.Property(c => c.FromAccountId).HasColumnName("from_account_id");
        e.Property(c => c.ToAccountId).HasColumnName("to_account_id");
        e.Property(c => c.PaidFromAccountId).HasColumnName("paid_from_account_id");
        e.Property(c => c.FlowKind).HasColumnName("flow_kind").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.Indexation).HasColumnName("indexation").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.OwnRateBp).HasColumnName("own_rate_bp");
        e.Property(c => c.Taxable).HasColumnName("taxable");
        e.Property(c => c.PersonId).HasColumnName("person_id");
        e.Property(c => c.GrossYearlyCents).HasColumnName("gross_yearly_cents");
        e.Property(c => c.NetPerPayCents).HasColumnName("net_per_pay_cents");
        e.Property(c => c.SacrificePerPayCents).HasColumnName("sacrifice_per_pay_cents");
        e.Property(c => c.SuperAccountId).HasColumnName("super_account_id");
        e.Property(c => c.PriceCents).HasColumnName("price_cents");
        e.Property(c => c.DepositCents).HasColumnName("deposit_cents");
        e.Property(c => c.Months).HasColumnName("months");
        e.Property(c => c.Years).HasColumnName("years");
        e.Property(c => c.InterestOnlyYears).HasColumnName("interest_only_years");
        e.Property(c => c.GrowthBp).HasColumnName("growth_bp");
        e.Property(c => c.YearlyCostsCents).HasColumnName("yearly_costs_cents");
        e.Property(c => c.Investment).HasColumnName("investment");
        e.Property(c => c.WeeklyRentCents).HasColumnName("weekly_rent_cents");
        e.Property(c => c.CapitalWorksYearlyCents).HasColumnName("capital_works_yearly_cents");
        e.Property(c => c.NewBuild).HasColumnName("new_build");
        e.Property(c => c.Assumption).HasColumnName("assumption").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.ValueBp).HasColumnName("value_bp");
        e.Property(c => c.Version).IsRowVersion();
        e.HasIndex(c => new { c.ScenarioId, c.Position });
        e.HasMany(c => c.Owners).WithOne().HasForeignKey(o => o.ChangeId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ScenarioChangeOwnerConfiguration : IEntityTypeConfiguration<ScenarioChangeOwnerEntity>
{
    public void Configure(EntityTypeBuilder<ScenarioChangeOwnerEntity> e)
    {
        e.ToTable("scenario_change_owners", t => t.HasCheckConstraint("ck_scenario_change_owners_share", "basis_points BETWEEN 1 AND 10000"));
        e.HasKey(o => new { o.ChangeId, o.PersonId });
        e.Property(o => o.ChangeId).HasColumnName("change_id");
        e.Property(o => o.PersonId).HasColumnName("person_id");
        e.Property(o => o.BasisPoints).HasColumnName("basis_points");
    }
}
