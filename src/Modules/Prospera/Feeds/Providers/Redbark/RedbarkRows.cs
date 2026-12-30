using System.Text.Json;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using static Prospera.Server.Feeds.Providers.ProviderJson;

namespace Prospera.Server.Feeds.Providers.Redbark;

/// <summary>What Redbark's pages have for some days, put together as they come.</summary>
/// <param name="onlyPending">The answer is asked for what is on its way, and the settled payments in it are another question's.</param>
internal sealed class RedbarkRows(DateOnly from, DateOnly to, bool onlyPending = false) : ProviderRows(RedbarkProvider.Id, from, to)
{
    protected override bool GivesPending => onlyPending;

    public override void Add(JsonElement page)
    {
        foreach (var row in List(page, "data")) Take(row);
    }

    private void Take(JsonElement row)
    {
        Given();
        // Pending ones are asked for apart. One that comes anyway comes again once it is settled, under an id of its own.
        var status = Text(row, "status");
        if (status == (onlyPending ? "posted" : "pending")) return;
        var (cents, direction) = (Inside(row, "amount") is { } money && FileCurrency.Other(Text(money, "currency")) is null ? Cents(money) : null, Text(row, "direction"));
        // The sign says it, and so does this. A note of no money goes no way.
        if (onlyPending)
        {
            if (status != "pending" || (cents != 0 && direction is not ("debit" or "credit"))) LacksPending();
            else TakePending(Text(row, "id"), Day(Text(row, "date")), cents, Words(row), IsDisputed(cents, direction));
            return;
        }

        if (status != "posted" || (cents != 0 && direction is not ("debit" or "credit")))
        {
            CountUnreadable(row, Text(row, "id"));
            return;
        }

        Take(Text(row, "id"), Day(Text(row, "date")), cents, Words(row), IsDisputed(cents, direction));
    }

    private static string?[] Words(JsonElement row) => [Text(row, "description"), Text(row, "extended_description"), Text(row, "reference")];

    private static bool IsDisputed(long? cents, string? direction) => (cents > 0 && direction == "debit") || (cents < 0 && direction == "credit");

    /// <summary>An amount in whole cents that an account can hold; null for anything else, and when no currency is said.</summary>
    internal static long? Cents(JsonElement money) =>
        Text(money, "currency") is not null && money.TryGetProperty("amount", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var cents) && cents is >= -Fields.MaxCents and <= Fields.MaxCents
            ? cents : null;

    /// <summary>Null for everyday accounts, whose name may say more, and for what isn't documented.</summary>
    internal static AccountKind? KindOf(string? type, string? name) => type switch
    {
        "credit-card" => AccountKind.CreditCard,
        // It doesn't say what for. The name does, sometimes.
        "loan" => FileAccount.KindOf(name) is { } kind && kind.IsLoan() ? kind : AccountKind.OtherLoan,
        "savings" => AccountKind.Savings,
        _ => null,
    };
}
