namespace Prospera.Forecasting.Behaviours;

/// <summary>A run as it stands on one day: the balances, and where events and warnings go.</summary>
internal sealed class DayContext
{
    private readonly Dictionary<Guid, Standing> _accounts = [];
    private readonly List<Event> _events;
    private readonly List<Warning> _warnings = [];

    public DayContext(Plan plan)
    {
        Plan = plan;
        Date = plan.Start;
        // Room for a busy household, so that a long run doesn't copy its list again and again.
        _events = new(Math.Clamp(plan.End.DayNumber - plan.Start.DayNumber, 0, 40 * 366) * 24);
        foreach (var account in plan.Accounts)
        {
            if (!_accounts.TryAdd(account.Id, new() { Balance = account.OpeningCents }))
                throw new ArgumentException($"The account '{account.Name}' is in the plan twice.", nameof(plan));
        }

        Tax = new(plan);
    }

    public Plan Plan { get; }

    /// <summary>The plan as the records have it, without a scenario's changes. What came before the start goes by it.</summary>
    public Plan Records => Plan.Records ?? Plan;

    /// <summary>An account as the records have it; one that a scenario adds is as it is.</summary>
    public PlanAccount Recorded(PlanAccount account) => Plan.Records?.Accounts.FirstOrDefault(a => a.Id == account.Id) ?? account;

    /// <summary>Where the tax year's income and deductions are gathered.</summary>
    public TaxLedger Tax { get; }

    public DateOnly Date { get; set; }

    public bool IsMonthEnd => Date.Day == DateTime.DaysInMonth(Date.Year, Date.Month);

    public IReadOnlyList<Event> Events => _events;

    /// <summary>The warnings by date; those of one date in the order they were found.</summary>
    public IReadOnlyList<Warning> Warnings => [.. _warnings.OrderBy(w => w.Date)];

    public bool Has(Guid account) => _accounts.ContainsKey(account);

    public long Balance(Guid account) => _accounts[account].Balance;

    /// <summary>Changes a balance and records why. Nothing is recorded for an amount of zero.</summary>
    public void Post(EventKind kind, Guid account, long cents, SourceKind source, Guid sourceId, Guid? changeId, string label, Guid? other = null)
    {
        if (cents == 0) return;
        var balance = _accounts[account].Balance += cents;
        _events.Add(new(_events.Count, Date, kind, account, cents, balance, source, sourceId, changeId, label, other));
        if (source == SourceKind.Account) Tax.Posted(this, kind, sourceId, cents);
    }

    public void Warn(WarningKind kind, DateOnly date, Guid? account, long cents, string label, long of = 0) => _warnings.Add(new(kind, date, account, cents, label, of));

    /// <summary>What a behaviour remembers about an account during this run. It is made when first asked for.</summary>
    public T State<T>(PlanAccount account) where T : class, new() => (T)(_accounts[account.Id].State ??= new T());

    /// <summary>Whether a day of the month falls today; one past the month's end falls on its last day.</summary>
    public bool IsDayOfMonth(int day) => Date.Day == Math.Clamp(day, 1, DateTime.DaysInMonth(Date.Year, Date.Month));

    /// <summary>
    /// How many days of interest are waiting at the start: those from the last charge day up to today. None when today is the
    /// charge day itself, because a balance taken that day may already include the charge.
    /// </summary>
    public int DaysSinceLast(int chargeDay) => Date.DayNumber - LastOnOrBefore(Date, chargeDay).DayNumber;

    /// <summary>The latest charge day up to a date. One past a month's end falls on its last day.</summary>
    public static DateOnly LastOnOrBefore(DateOnly date, int dayOfMonth)
    {
        var inMonth = In(date);
        if (inMonth <= date) return inMonth;
        return date is { Year: 1, Month: 1 } ? date : In(date.AddMonths(-1));

        DateOnly In(DateOnly month) => new(month.Year, month.Month, Math.Clamp(dayOfMonth, 1, DateTime.DaysInMonth(month.Year, month.Month)));
    }

    private sealed class Standing
    {
        public long Balance;
        public object? State;
    }
}
