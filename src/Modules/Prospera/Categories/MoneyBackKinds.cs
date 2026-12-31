using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Categories;

/// <summary><see cref="MoneyBackKind"/> in the contract's words, and what it may be said of.</summary>
internal static class MoneyBackKinds
{
    public const string Field = "money_back";

    /// <summary>Money back is on something that is spent on, so on no income.</summary>
    public const string NeedsSpending = "Choose the spending category it is money back on.";

    public static MoneyBackKind Read(Fields read, MoneyBack value)
    {
        if (!Enum.IsDefined(value)) read.Wrong(Field, "Choose a refund or a rebate.");
        return value switch { MoneyBack.Refund => MoneyBackKind.Refund, MoneyBack.Rebate => MoneyBackKind.Rebate, _ => MoneyBackKind.None };
    }

    public static MoneyBack ToProto(this MoneyBackKind kind) =>
        kind switch { MoneyBackKind.Refund => MoneyBack.Refund, MoneyBackKind.Rebate => MoneyBack.Rebate, _ => MoneyBack.Unspecified };

    /// <summary>For the change record, which leaves out what it isn't.</summary>
    public static string? Recorded(this MoneyBackKind kind) => kind == MoneyBackKind.None ? null : kind.ToString();
}
