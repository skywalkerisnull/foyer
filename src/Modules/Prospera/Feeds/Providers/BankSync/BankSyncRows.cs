using System.Text.Json;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using static Prospera.Server.Feeds.Providers.ProviderJson;

namespace Prospera.Server.Feeds.Providers.BankSync;

/// <summary>What BankSync's pages have for some days, put together as they come.</summary>
internal sealed class BankSyncRows(DateOnly from, DateOnly to) : ProviderRows(BankSyncProvider.Id, from, to)
{
    public override void Add(JsonElement page)
    {
        foreach (var row in List(page, "data")) Add(row, instead: false);
        // Only answers without dates should have these two, but what they say still holds.
        if (page.TryGetProperty("modified", out var modified) && modified.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in modified.EnumerateArray().Select(Object)) Add(row, instead: true);
        }

        if (page.TryGetProperty("removed", out var gone) && gone.ValueKind == JsonValueKind.Array)
        {
            foreach (var id in gone.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.String))
            {
                Given();
                Remove(id.GetString());
            }
        }

        if (Inside(page, "meta") is not { } meta) return;
        if (meta.TryGetProperty("partial", out var partial) && partial.ValueKind == JsonValueKind.True) IsWhole = false;
        // It goes back less far than was asked, or stops short.
        if (Day(Text(meta, "from")) is { } first && first > From) From = first;
        if (Day(Text(meta, "to")) is { } last && last < To) To = last;
    }

    private void Add(JsonElement row, bool instead)
    {
        Given();
        var id = Text(row, "id");
        if (instead) Replace(id);
        // A payment that is on its way comes again once it is settled, under an id of its own. One that doesn't say may be either.
        var isPending = row.TryGetProperty("pending", out var pending) ? pending.ValueKind : JsonValueKind.Undefined;
        if (isPending == JsonValueKind.True) return;
        if (isPending != JsonValueKind.False || FileCurrency.Other(Text(row, "currency")) is not null)
        {
            CountUnreadable(row, id);
            return;
        }

        // It names each side of the money as well as signing the amount, and both have to say the same.
        var (cents, credit, debit) = (Cents(row, "amount"), Cents(row, "creditAmount") ?? 0, Cents(row, "debitAmount") ?? 0);
        Take(id, Day(Text(row, "date")), cents, [Text(row, "originalDescription"), Text(row, "description")],
            (cents > 0 && credit == 0 && Math.Abs(debit) == cents) || (cents < 0 && debit == 0 && Math.Abs(credit) == -cents));
    }

    /// <summary>
    /// Null unless it is whole cents that an account can hold. JSON has only one kind of number, which a sender may have worked out in binary, so a hair's breadth is let pass: 84.19999999999999 is $84.20.
    /// </summary>
    internal static long? Cents(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var amount) || Math.Abs(amount) > Fields.MaxCents / 100) return null;
        var (cents, whole) = (amount * 100, Math.Round(amount * 100));
        return Math.Abs(cents - whole) <= 0.0001m ? (long)whole : null;
    }

    /// <summary>What the Consumer Data Right calls each kind, or plainer words for it. Null for everyday accounts, which it puts together with savings.</summary>
    internal static AccountKind? KindOf(string? type, string? name) => (type ?? "").ToUpperInvariant().Replace(' ', '_') switch
    {
        "CRED_AND_CHRG_CARDS" or "CREDIT" or "CREDIT_CARD" => AccountKind.CreditCard,
        "RESIDENTIAL_MORTGAGES" or "MORTGAGE" or "HOME_LOAN" => AccountKind.Mortgage,
        // A loan for something else. The name says for what, sometimes.
        var other when other.Contains("LOAN", StringComparison.Ordinal) => FileAccount.KindOf(name) is { } kind && kind.IsLoan() ? kind : AccountKind.OtherLoan,
        _ => FileAccount.KindOf(name),
    };
}
