namespace Prospera.Forecasting;

/// <summary>An amount that steps on <see cref="Assumptions.Rises"/> each year after the date it is as at.</summary>
internal sealed class Indexed
{
    private readonly int _rateBp;
    private readonly DateOnly _asAt;

    public Indexed(long cents, Indexation index, int ownRateBp, DateOnly? asAt, Plan plan)
    {
        Cents = cents;
        _asAt = asAt ?? plan.Start;
        _rateBp = index switch
        {
            Indexation.Inflation => plan.Assumptions.InflationBp,
            Indexation.Wages => plan.Assumptions.WageGrowthBp,
            Indexation.Own => ownRateBp,
            _ => 0,
        };

        // Those before the run have already happened.
        for (var year = _asAt.Year; year <= plan.Start.Year; year++)
        {
            if (plan.Assumptions.Rises.In(year) is var day && day <= plan.Start) Step(day);
        }
    }

    public long Cents { get; private set; }

    public void Step(DateOnly day)
    {
        if (day > _asAt) Cents = Rates.Index(Cents, _rateBp);
    }
}
