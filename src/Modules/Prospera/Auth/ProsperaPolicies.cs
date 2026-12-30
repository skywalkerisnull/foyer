namespace Prospera.Server.Auth;

/// <summary>
/// Whether people are offered to let AI assistants in (ADR-0004). On, and in no settings: Foyer's server for assistants has Prospera's tools, which answer nothing until everyone in the
/// household agrees. While it's off nobody can see or stop an agreement, so none counts.
/// </summary>
public sealed class AssistantOptions
{
    public bool Offered { get; set; } = true;
}

/// <summary>Prospera's names for Foyer's roles. It is for adults, and both may do everything.</summary>
public static class ProsperaRoles
{
    public const string ClaimType = Foyer.Roles.ClaimType;
    public const string Member = Foyer.Roles.Adult;
}

public static class ProsperaPolicies
{
    /// <summary>An adult of the household. A child is refused even if Settings opens Prospera to everyone.</summary>
    public const string Member = "prospera";
    /// <summary>What an adult can give someone or take away (ADR-0007): on every method that changes a record, and every page and form for one. Beside <see cref="Member"/>.</summary>
    public const string Change = "prospera.change";
    /// <summary>
    /// An assistant can be given it, while its person has it, and it then opens only the methods marked <see cref="AssistantMayChangeAttribute"/>: <see cref="MemberHandler"/> refuses
    /// every other (Prospera's ADR-0006).
    /// </summary>
    public static IReadOnlyList<Permission> Permissions { get; } =
        [new(Change, "Add and change records", "Accounts, transactions, budgets, bills, goals and the forecast. Without it, they can still look at everything.")];
}
