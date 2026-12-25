namespace Prospera.DemoData;

/// <summary>
/// What the loaded accounts are called. Later stages find a household by these names, so they must never change: there are
/// households out there that were loaded with them.
/// </summary>
internal static class AccountNames
{
    public const string Joint = "Joint everyday";
    /// <summary>After each person's first name, as it was when the household was loaded.</summary>
    public const string EverydayOf = " everyday";
    public const string Rainy = "Rainy day";
    public const string Card = "Rewards card";
    public const string HomeLoan = "Home loan";
    public const string Offset = "Home offset";
    public const string UnitLoan = "Unit loan";
    public const string CarLoan = "Car loan";
    public const string Funds = "Index funds";

    /// <summary>The joint accounts' and the first person's bank, and the second person's: how their everyday accounts are told apart.</summary>
    public const string FirstBank = "Harbour Bank";
    public const string SecondBank = "Wattle Mutual";
}
