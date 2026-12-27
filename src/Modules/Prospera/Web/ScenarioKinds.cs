using Case = Prospera.Contracts.V1.ScenarioChange.ChangeOneofCase;

namespace Prospera.Server.Web;

/// <summary>A change that can be asked for: what its form is called in an address, and what it does to the scenario.</summary>
/// <param name="Slug">Its name in an address and in a form's "kind".</param>
/// <param name="Group">The choice it is under. Several kinds share one.</param>
/// <param name="Label">What tells it from the others in its group.</param>
public sealed record ScenarioKind(string Slug, Case Case, string Group, string Label);

/// <summary>A question to start a scenario from, which fills in one change from the household's own figures.</summary>
public sealed record ScenarioStart(string Slug, string Kind, string Question, string About);

internal static class ScenarioKinds
{
    public static readonly IReadOnlyList<ScenarioKind> All =
    [
        new("rates", Case.ShiftRates, "Interest rates", "Rates go up or down"),
        new("rate", Case.SetRate, "Interest rates", "One account's rate"),
        new("repayment", Case.SetRepayment, "Loan repayment", "Repay more or less"),
        new("interest-only", Case.SetRepaymentType, "Loan repayment", "Interest only"),
        new("refinance", Case.Refinance, "Loan repayment", "Refinance"),
        new("one-off", Case.OneOff, "Lump sum or one-off", "Lump sum or one-off"),
        new("pay", Case.ChangePay, "Pay, job or leave", "Another salary or fewer hours"),
        new("leave", Case.ChangePay, "Pay, job or leave", "Time off without pay"),
        new("new-pay", Case.AddPay, "Pay, job or leave", "Another job as well"),
        new("spending", Case.ChangeSpending, "Spending", "Spending"),
        new("new-item", Case.AddFlow, "A bill or income", "Add one"),
        new("item", Case.ChangeFlow, "A bill or income", "Change one"),
        new("end-item", Case.EndFlow, "A bill or income", "End one"),
        new("car", Case.BuyCar, "Buy a car", "Buy a car"),
        new("property", Case.BuyProperty, "Buy a property", "Buy a property"),
        new("assumption", Case.SetAssumption, "An assumption", "An assumption"),
    ];

    public static readonly IReadOnlyList<ScenarioStart> Starts =
    [
        new("mortgage", "repayment", "Pay the mortgage faster", "Repay more each time, and see when the loan is gone."),
        new("property", "property", "Buy a property", "A home or an investment, with its loan, costs and rent."),
        new("job", "pay", "Change jobs", "Another salary, or fewer hours, from a day you choose."),
        new("leave", "leave", "Take time off", "Some months without pay, and what that does to your cash."),
        new("car", "car", "Buy a car with a loan", "The deposit, the repayments and what the car loses in value."),
        new("saving", "spending", "Save more", "Spend a little less each week, and see what it adds up to."),
        new("rates", "rates", "Interest rates change", "Your loans and savings if rates go up or down."),
    ];

    public static ScenarioKind? Of(string? slug) => All.FirstOrDefault(k => k.Slug == slug);

    /// <summary>The kind whose form edits a change that is already there.</summary>
    public static ScenarioKind Of(Case change) => All.First(k => k.Case == change);
}
