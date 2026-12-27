using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>What the assumptions' panel and the form in the next have in common.</summary>
internal static class Assumed
{
    /// <summary>The rates, with the form's names for them and what each was to begin with.</summary>
    public static IEnumerable<(string Name, string Label, int Now, int Default, string? Hint)> Rates(Assumptions now, Assumptions usual) =>
    [
        ("inflation_bp", "Inflation", now.InflationBp, usual.InflationBp, "Bills, rent and spending rise by this."),
        ("wage_growth_bp", "Wage growth", now.WageGrowthBp, usual.WageGrowthBp, "Pay rises by this."),
        ("property_growth_bp", "Property", now.PropertyGrowthBp, usual.PropertyGrowthBp, null),
        ("shares_growth_bp", "Shares", now.SharesGrowthBp, usual.SharesGrowthBp, "Without dividends."),
        ("super_growth_bp", "Super", now.SuperGrowthBp, usual.SuperGrowthBp, "After fees and the fund's tax."),
        ("vehicle_growth_bp", "Vehicles", now.VehicleGrowthBp, usual.VehicleGrowthBp, "A minus, because they lose value."),
    ];

    /// <summary>The form for a person's deductions.</summary>
    public static string Deductions(string personId) => $"{ForecastForms.AssumptionsPage}/people/{personId}/deductions";

    public static string Month(int month) => CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month);
}
