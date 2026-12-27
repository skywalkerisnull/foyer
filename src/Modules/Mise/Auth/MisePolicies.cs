namespace Mise.Server.Auth;

/// <summary>Mise's names for Foyer's two roles: a parent is an adult.</summary>
public static class MiseRoles
{
    public const string ClaimType = Foyer.Roles.ClaimType;
    public const string Parent = Foyer.Roles.Adult;
    public const string Child = Foyer.Roles.Child;
}

public static class MisePolicies
{
    public const string Member = Foyer.Policies.Member;
    public const string Parent = Foyer.Policies.Adult;
}
