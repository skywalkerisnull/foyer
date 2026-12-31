using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>What money back is called on the pages, in a form and in an address.</summary>
internal static class MoneyBackText
{
    /// <summary>Those there are to choose from.</summary>
    public static readonly IReadOnlyList<MoneyBack> Kinds = [MoneyBack.Refund, MoneyBack.Rebate];

    /// <summary>"Refund" or "Rebate"; empty when it isn't money back.</summary>
    public static string Name(MoneyBack kind) => kind switch { MoneyBack.Refund => "Refund", MoneyBack.Rebate => "Rebate", _ => "" };

    /// <summary>Which is which, in a few words.</summary>
    public static string Meaning(MoneyBack kind) => kind == MoneyBack.Refund ? "A shop gave it back" : "Somebody paid part, such as Medicare";

    /// <summary>Above the categories it may be of.</summary>
    public static string Question(MoneyBack kind) => kind == MoneyBack.Refund ? "Refund of what?" : "Rebate on what?";

    /// <summary>In a form and at the end of an address: "refund".</summary>
    public static string Slug(MoneyBack kind) => Name(kind).ToLowerInvariant();

    /// <summary>What a form or an address said; unspecified for anything else.</summary>
    public static MoneyBack Of(string? slug) => Kinds.FirstOrDefault(k => Slug(k) == slug);

    /// <summary>A category with what the money is before it, as in a list: "Refund, Groceries".</summary>
    public static string Before(MoneyBack kind, string category) => kind == MoneyBack.Unspecified ? category : $"{Name(kind)}, {category}";

    /// <summary>The same in a sentence: "Groceries, a refund".</summary>
    public static string After(string category, MoneyBack kind) => kind == MoneyBack.Unspecified ? category : $"{category}, a {Slug(kind)}";
}
