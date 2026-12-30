using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using AssistantCall = Prospera.Contracts.V1.AssistantCall;

namespace Prospera.Server.Web;

/// <summary>The forms of the panel about AI assistants, which opens from the profile page, and how it says what they looked at.</summary>
internal static class AssistantForms
{
    public const string Page = "/prospera/profile/assistant";
    public const string Allow = "/prospera/profile/assistant/allow";
    public const string Stop = "/prospera/profile/assistant/stop";

    public static void MapAssistantForms(this IEndpointRouteBuilder app)
    {
        app.MapForm(Allow, Page, ([FromForm] int? days, ProsperaApiClient api, CancellationToken ct) => (Task)api.AllowAssistantAsync(days ?? 0, ct), changes: false);
        app.MapForm(Stop, Page, (ProsperaApiClient api, CancellationToken ct) => (Task)api.StopAssistantAsync(ct), changes: false);
    }

    /// <summary>What a tool gives, in words. One this doesn't know is still described.</summary>
    public static string Looked(string tool) => tool switch
    {
        "get_overview" => "Names and budgets",
        "get_budget" => "A budget",
        "list_bills" => "Bills and income",
        "list_goals" => "Goals",
        "list_accounts" => "Accounts and balances",
        "get_net_worth" => "Net worth",
        "get_spending" => "Spending by category",
        "get_forecast" => "The forecast",
        "list_what_ifs" => "The saved what-ifs",
        "compare_what_ifs" => "Saved what-ifs, compared",
        "try_what_if" => "A what-if of its own",
        "list_categories" => "Categories",
        "add_category" => "Added a category",
        "change_category" => "Changed a category",
        "add_rule" => "Added a rule",
        "" => "Something Prospera doesn't have",
        var other => other.Replace('_', ' '),
    };

    /// <summary>"1 Dec 2026 to 31 Dec 2026"; empty when it asked about no dates.</summary>
    public static string Dates(AssistantCall call) => (call.From, call.To) switch
    {
        ({ } from, { } to) when !from.Equals(to) => $"{DayText.Short(from)} to {DayText.Short(to)}",
        ({ } day, _) => DayText.Short(day),
        _ => "",
    };
}
