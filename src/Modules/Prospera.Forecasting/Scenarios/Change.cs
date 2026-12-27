namespace Prospera.Forecasting;

/// <summary>One thing a scenario does to a plan. What it adds or alters carries its id. Percentages are of what there was before: 10000 leaves it as it is.</summary>
public abstract record Change(Guid Id);

/// <summary>A loan's or a savings account's own rate from a date on, whatever it was to be.</summary>
public sealed record SetRate(Guid Id, Guid Account, DateOnly From, int RateBp) : Change(Id);

public sealed record ShiftRates(Guid Id, RateScope Scope, DateOnly From, int DeltaBp) : Change(Id);

/// <param name="Frequency">Null keeps how often it is paid. Another begins on the next repayment date.</param>
public sealed record SetRepayment(Guid Id, Guid Loan, DateOnly From, long SetRepaymentCents, Frequency? Frequency) : Change(Id);

/// <param name="InterestOnlyUntil">The last day of interest only. Null lasts for the rest of the term.</param>
public sealed record SetRepaymentType(Guid Id, Guid Loan, DateOnly From, RepaymentType Type, DateOnly? InterestOnlyUntil) : Change(Id);

/// <summary>A new deal on a loan: from its day the rate is the one given, and is no longer fixed.</summary>
public sealed record Refinance(Guid Id, Guid Loan, DateOnly On, int RateBp, DateOnly TermEnds, long CostsCents, Guid CostsFrom) : Change(Id);

/// <summary>Money moved once. Without a "from" it comes from outside; without a "to" it is spent.</summary>
public sealed record OneOff(Guid Id, DateOnly On, Guid? From, Guid? To, long AmountCents, string Name) : Change(Id);

/// <summary>A new flow. It keeps its own id, so that later changes can name it.</summary>
public sealed record AddFlow(Guid Id, Flow Flow) : Change(Id);

public sealed record ChangeFlow(Guid Id, Guid Flow, DateOnly From, long? AmountCents, int? PercentBp) : Change(Id);

/// <param name="On">The first day without it.</param>
public sealed record EndFlow(Guid Id, Guid Flow, DateOnly On) : Change(Id);

/// <param name="Spending">Null for every line, which only a percentage can change.</param>
/// <param name="To">The last day of the change. Null lasts.</param>
public sealed record ChangeSpending(Guid Id, Guid? Spending, DateOnly From, DateOnly? To, long? WeeklyCents, int? PercentBp) : Change(Id);

/// <summary>Another salary, whose pay after tax is then estimated, or a part of the pay: 0 for unpaid leave.</summary>
/// <param name="To">The last day of the change. Null lasts.</param>
public sealed record ChangePay(Guid Id, Guid Pay, DateOnly From, DateOnly? To, long? GrossYearlyCents, int? PercentOfPayBp) : Change(Id);

/// <summary>A new pay. It keeps its own id, so that later changes can name it.</summary>
public sealed record AddPay(Guid Id, Pay Pay) : Change(Id);

/// <param name="DepreciationBp">What it loses a year, as a positive rate.</param>
public sealed record BuyCar(Guid Id, DateOnly On, string Name, long PriceCents, long DepositCents, Guid DepositFrom, int RateBp, int Months,
    Frequency Frequency, Guid PaidFrom, int DepreciationBp, IReadOnlyList<Owner> Owners) : Change(Id);

/// <param name="CostsCents">Of buying, stamp duty included; paid from where the deposit is.</param>
/// <param name="YearlyCostsCents">Of owning it, a home too; paid monthly.</param>
/// <param name="NewBuild">Whether an investment's losses can reduce other income.</param>
public sealed record BuyProperty(Guid Id, DateOnly On, string Name, long PriceCents, long DepositCents, Guid DepositFrom, long CostsCents,
    int RateBp, int Years, RepaymentType Type, int InterestOnlyYears, Guid PaidFrom, IReadOnlyList<Owner> Owners, bool Investment,
    long WeeklyRentCents, long YearlyCostsCents, long CapitalWorksYearlyCents, bool NewBuild, int GrowthBp) : Change(Id);

public enum AssumptionKey { Inflation, WageGrowth, PropertyGrowth, SharesGrowth, SuperGrowth, VehicleGrowth }

/// <summary>An assumption for the whole run. A growth rate replaces that of every account of its type.</summary>
public sealed record SetAssumption(Guid Id, AssumptionKey Key, int ValueBp) : Change(Id);

/// <summary>A change that could not be made, and why.</summary>
public sealed record LeftOut(Guid ChangeId, string Reason);

public sealed record Applied(Plan Plan, IReadOnlyList<LeftOut> LeftOut);
