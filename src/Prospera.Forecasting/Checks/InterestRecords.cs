namespace Prospera.Forecasting.Checks;

/// <summary>Money in, or out when negative, on a day.</summary>
public sealed record Entry(DateOnly On, long Cents);

/// <summary>An account as its records have it: a balance at the start of a day, and what has moved since.</summary>
/// <param name="Opened">The first day there are records for.</param>
/// <param name="QuietUntil">The last day that no entry means nothing happened, not that the records stop. Null when that is every day.</param>
/// <param name="Stated">Balances from the bank's statements, each at a day's end.</param>
/// <param name="Linked">For an offset account, the nights it was this loan's, which never overlap. Null for every night.</param>
/// <param name="Elsewhere">For an offset account, the nights it was another loan's.</param>
public sealed record Ledger(Guid Id, DateOnly Opened, long OpeningCents, IReadOnlyList<Entry> Entries, DateOnly? QuietUntil = null, IReadOnlyList<Entry>? Stated = null,
    IReadOnlyList<DaySpan>? Linked = null, IReadOnlyList<DaySpan>? Elsewhere = null)
{
    internal IReadOnlyList<DaySpan> Spans => Linked ?? [DaySpan.Always];

    /// <summary>Whether what it held counts on a night.</summary>
    internal bool CountsOn(DateOnly night) => Spans.Any(s => s.Has(night));

    /// <summary>Whether it counts on any night from one to another, both included. Never when the first is after the last.</summary>
    internal bool CountsIn(DateOnly first, DateOnly last) => first <= last && Spans.Any(s => s.Overlaps(new(first, last)));
}

/// <summary>Everything a loan's interest is checked against.</summary>
/// <param name="Loan">What is owed is negative. Its entries include the interest.</param>
/// <param name="Offsets">The accounts that reduce what the interest is on, or did for a time.</param>
/// <param name="Rates">One or more. The earliest is assumed before its date.</param>
/// <param name="ChargeDay">The day of the month interest is due to be charged.</param>
/// <param name="Charges">The interest the bank charged, positive.</param>
/// <param name="Corrections">What the bank corrected: positive is money back.</param>
/// <param name="Through">The last day the loan's records go to.</param>
/// <param name="FixedUntil">The day the rate is fixed until. Null when it isn't.</param>
public sealed record InterestRecords(Ledger Loan, IReadOnlyList<Ledger> Offsets, IReadOnlyList<RateStep> Rates, int ChargeDay,
    IReadOnlyList<Entry> Charges, IReadOnlyList<Entry> Corrections, DateOnly Through, DateOnly? FixedUntil = null);

public enum ChargeState
{
    /// <summary>Within rounding.</summary>
    Right,
    /// <summary>Out by more than rounding, and nothing is missing that would explain it.</summary>
    Out,
    /// <summary>The records don't say enough to call it wrong.</summary>
    Unknown,
    /// <summary>Right once some days are counted with the next charge, or weekend money on the Monday. It isn't in the total.</summary>
    Timing,
}

/// <summary>Why a charge can't be checked.</summary>
public enum UnknownReason
{
    /// <summary>Some of its days are before the loan's records.</summary>
    BeforeRecords,
    /// <summary>No charge before it is recorded, so nothing says which day it counts from.</summary>
    FirstCharge,
    /// <summary>A charge seems to be missing before it.</summary>
    ChargeMissing,
    /// <summary>It came soon after another, so its days can't be told.</summary>
    ExtraCharge,
    /// <summary>Some of its days are before an offset account's records.</summary>
    OffsetBeforeRecords,
    /// <summary>An offset account's records stop before its last day. It doesn't fit if nothing has moved there since.</summary>
    OffsetRecordsStop,
    /// <summary>No rate was entered for some of its days.</summary>
    NoRate,
    /// <summary>A charge is missing somewhere before it, or an extra one is there, and none has come out right since.</summary>
    RecordsIncomplete,
    /// <summary>A statement balance around it isn't what the records come to.</summary>
    StatementDiffers,
    /// <summary>It fits without the offset, and the rate was fixed: many banks don't count an offset then.</summary>
    FixedRate,
    /// <summary>It fits when the night of the charge's own day is counted, and there are too few charges to say which way this bank does it.</summary>
    CountingUndecided,
    /// <summary>It is part of a <see cref="PatternKind.RecordsOut"/>.</summary>
    RecordsOut,
    /// <summary>It is part of a <see cref="PatternKind.Rate"/>.</summary>
    RateDoubtful,
    /// <summary>With others, it fits if an offset account had become one on another day: its <see cref="Cause"/>.</summary>
    OffsetStart,
}

public enum PatternKind
{
    /// <summary>The charges fit a balance that is out by one amount all along.</summary>
    RecordsOut,
    /// <summary>The charges fit one other rate.</summary>
    Rate,
}

/// <summary>
/// One thing that explains three or more charges in a row. It is as likely in the records or the rates as at the bank, so none
/// of them is called wrong.
/// </summary>
/// <param name="From">The first night of the first of them.</param>
/// <param name="To">The last night of the last.</param>
/// <param name="Charges">How many fit, with any that it began or ended in the middle of.</param>
/// <param name="BalanceCents">How much more was owed, less offsets, than the records say; negative for less.</param>
/// <param name="RateBp">The rate.</param>
/// <param name="EnteredBp">The rate entered for those days; 0 when there was more than one.</param>
/// <param name="DifferenceCents">What those charges are too much by, together, as the records and rates are now. Negative for too little.</param>
public sealed record Pattern(PatternKind Kind, DateOnly From, DateOnly To, int Charges, long BalanceCents = 0, int RateBp = 0, int EnteredBp = 0, long DifferenceCents = 0);

/// <summary>Days in a row with the same balances and rate.</summary>
/// <param name="From">The first night counted.</param>
/// <param name="To">The last.</param>
/// <param name="OwedCents">What was owed when each of those days closed.</param>
/// <param name="OffsetCents">What the offset accounts held then.</param>
/// <param name="DaysInYear">What the yearly rate is divided by: 365, or 366 for a leap year's days when the bank does.</param>
/// <param name="Units">The interest, exactly: 10,000 times <paramref name="DaysInYear"/> to a cent.</param>
public sealed record Stretch(DateOnly From, DateOnly To, int Days, long OwedCents, long OffsetCents, int RateBp, int DaysInYear, long Units);

public enum CauseKind
{
    /// <summary>A rate that started on another day than the one entered.</summary>
    RateDate,
    /// <summary>Offset accounts that weren't counted.</summary>
    OffsetIgnored,
    /// <summary>A leap year's days divided by 366, or by 365 when the bank's other charges are by 366.</summary>
    LeapYear,
    /// <summary>Interest for other days.</summary>
    OtherDays,
    /// <summary>One transaction counted a day earlier or later.</summary>
    TransactionDay,
    /// <summary>Another rate for all of its days.</summary>
    OtherRate,
    /// <summary>What moved in the offset accounts on a weekend, counted on the Monday.</summary>
    Weekend,
    /// <summary>An offset account that became one on another day than the one entered, or on a day when none is.</summary>
    OffsetStart,
}

/// <summary>What would explain a charge: with it, the interest comes to within rounding of what was charged.</summary>
/// <param name="ExpectedCents">What the interest comes to with it.</param>
/// <param name="RateBp">The rate, for the two that are about one.</param>
/// <param name="From">The day that rate started, the first night of the other days, or the first night of the offset.</param>
/// <param name="To">The last night of the other days.</param>
/// <param name="Accounts">The offset accounts not counted, the account the transaction is in, or the offset that began.</param>
/// <param name="Moved">The transaction.</param>
/// <param name="Days">1 when it was counted a day later, -1 for a day earlier.</param>
/// <param name="DaysInYear">What a leap year would have been divided by.</param>
public sealed record Cause(CauseKind Kind, long ExpectedCents, int RateBp = 0, DateOnly? From = null, DateOnly? To = null, IReadOnlyList<Guid>? Accounts = null, Entry? Moved = null, int Days = 0, int DaysInYear = 0);

/// <summary>An offset account with nothing recorded after a day.</summary>
public sealed record QuietOffset(Guid Account, DateOnly Since);

/// <summary>One charge beside what it should have been.</summary>
/// <param name="From">The first night it covers, of as many in a row as there are days.</param>
/// <param name="Count">How many entries on that day make it up.</param>
/// <param name="CorrectedCents">What the bank gave back for it later; negative when it took more.</param>
/// <param name="ExpectedCents">Null when it can't be told.</param>
/// <param name="ToleranceCents">How far out it may be from rounding alone.</param>
/// <param name="ImpliedRateBp">The single rate that would give what was charged. Null when it was charged on nothing.</param>
/// <param name="QuietOffsets">For <see cref="UnknownReason.OffsetRecordsStop"/>, the accounts whose records stop before its last night.</param>
public sealed record CheckedCharge(DateOnly On, DateOnly From, int Days, long ChargedCents, int Count, long CorrectedCents, DateOnly? CorrectedOn, long? ExpectedCents,
    long ToleranceCents, ChargeState State, UnknownReason? Reason, bool RateAssumed, int? ImpliedRateBp, IReadOnlyList<Stretch> Stretches, Cause? Cause,
    IReadOnlyList<QuietOffset> QuietOffsets)
{
    /// <summary>What was charged too much, after corrections; negative when too little.</summary>
    public long? DifferenceCents => ChargedCents - CorrectedCents - ExpectedCents;
}

/// <summary>Days that interest was due for and no charge is recorded for.</summary>
public sealed record ChargeGap(DateOnly From, DateOnly To);

/// <param name="Charges">In date order.</param>
/// <param name="Corrections">Those that don't put one charge right.</param>
/// <param name="CountsOwnNight">Whether this bank counts the night of the day it charges, and not that of the charge before.</param>
/// <param name="CountsLeapYears">Whether this bank divides a leap year by 366.</param>
/// <param name="Patterns">In date order.</param>
/// <param name="HasTotal">Whether there is a total: something is out, and no pattern puts the rate in doubt.</param>
/// <param name="OverchargedCents">
/// The charges that are out, added up, less money given back since the first of them, but not below zero for that. Negative when too
/// little was charged. Zero without a total.
/// </param>
public sealed record InterestCheck(IReadOnlyList<CheckedCharge> Charges, IReadOnlyList<ChargeGap> Gaps, IReadOnlyList<Entry> Corrections, IReadOnlyList<Pattern> Patterns,
    bool CountsOwnNight, bool CountsLeapYears, bool HasTotal, long OverchargedCents);
