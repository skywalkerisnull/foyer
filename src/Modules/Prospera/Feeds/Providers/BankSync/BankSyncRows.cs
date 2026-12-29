using System.Globalization;
using System.Text.Json;
using Prospera.Contracts.V1;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Feeds.Providers.BankSync;

/// <summary>What BankSync's pages have for some days, put together as they come.</summary>
internal sealed class BankSyncRows(DateOnly from, DateOnly to)
{
    private readonly List<FeedRow> rows = [];
    private readonly HashSet<FeedRow> taken = [];
    private readonly HashSet<string> removed = new(StringComparer.Ordinal);
    private DateOnly from = from, to = to;
    private bool isWhole = true, signsDisputed;
    private int unreadable;

    public void Add(JsonElement page)
    {
        if (!page.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw BankSyncProvider.NotUnderstood();
        foreach (var row in data.EnumerateArray()) Add(row, instead: false);
        // Only answers without dates should have these two, but what they say still holds.
        if (page.TryGetProperty("modified", out var modified) && modified.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in modified.EnumerateArray()) Add(row, instead: true);
        }

        if (page.TryGetProperty("removed", out var gone) && gone.ValueKind == JsonValueKind.Array)
        {
            removed.UnionWith(gone.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.String).Select(g => FeedIds.Of(BankSyncProvider.Id, g.GetString())).OfType<string>());
        }

        if (!page.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object) return;
        if (meta.TryGetProperty("partial", out var partial) && partial.ValueKind == JsonValueKind.True) isWhole = false;
        // It goes back less far than was asked, or stops short.
        if (Day(BankSyncProvider.Text(meta, "from")) is { } first && first > from) from = first;
        if (Day(BankSyncProvider.Text(meta, "to")) is { } last && last < to) to = last;
    }

    /// <summary>With the days after these, asked for apart from <paramref name="middle"/> on. Days that neither has make it less than whole.</summary>
    public BankSyncRows And(BankSyncRows later, DateOnly middle)
    {
        if (to < middle || later.from > middle.AddDays(1)) isWhole = false;
        foreach (var row in later.rows) Take(row);
        removed.UnionWith(later.removed);
        (to, isWhole, signsDisputed, unreadable) = (later.to, isWhole && later.isWhole, signsDisputed || later.signsDisputed, unreadable + later.unreadable);
        return this;
    }

    public FeedRead Of(DateOnly first, DateOnly last) =>
        new([.. rows.Where(r => r.Date >= first && r.Date <= last && (r.Id is null || !removed.Contains(r.Id)))], from, to, isWhole && from <= to, unreadable, signsDisputed);

    private void Add(JsonElement row, bool instead)
    {
        if (row.ValueKind != JsonValueKind.Object) throw BankSyncProvider.NotUnderstood();
        var id = FeedIds.Of(BankSyncProvider.Id, BankSyncProvider.Text(row, "id"));
        if (instead && id is not null) rows.RemoveAll(r => r.Id == id);
        // A payment that is on its way comes again once it is settled, under an id of its own. One that doesn't say may be either.
        var isPending = row.TryGetProperty("pending", out var pending) ? pending.ValueKind : JsonValueKind.Undefined;
        if (isPending == JsonValueKind.True) return;
        var words = BankSyncProvider.Text(row, "originalDescription") is { } original && !string.IsNullOrWhiteSpace(original) ? original : BankSyncProvider.Text(row, "description");
        if (isPending != JsonValueKind.False || Day(BankSyncProvider.Text(row, "date")) is not { } date || Cents(row, "amount") is not { } cents
            || FileCurrency.Other(BankSyncProvider.Text(row, "currency")) is not null || ImportText.Description(words) is not { } description)
        {
            unreadable++;
            return;
        }

        // It names each side of the money as well as signing the amount, and both have to say the same.
        var (credit, debit) = (Cents(row, "creditAmount") ?? 0, Cents(row, "debitAmount") ?? 0);
        if ((cents > 0 && credit == 0 && Math.Abs(debit) == cents) || (cents < 0 && debit == 0 && Math.Abs(credit) == -cents)) signsDisputed = true;
        Take(new(id, date, cents, description));
    }

    /// <summary>Pages can overlap when something came in between them. The same id with something else in it is kept, for whoever plans them to see.</summary>
    private void Take(FeedRow row)
    {
        if (row.Id is null || taken.Add(row)) rows.Add(row);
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

    /// <summary>The bank's own day, only as it was written. A time is never made a day of: which one depends on where.</summary>
    private static DateOnly? Day(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>What the Consumer Data Right calls each kind, or plainer words for it. Null for everyday accounts, which it puts together with savings.</summary>
    internal static AccountKind? KindOf(string? type) => (type ?? "").ToUpperInvariant().Replace(' ', '_') switch
    {
        "CRED_AND_CHRG_CARDS" or "CREDIT" or "CREDIT_CARD" => AccountKind.CreditCard,
        "RESIDENTIAL_MORTGAGES" or "MORTGAGE" or "HOME_LOAN" => AccountKind.Mortgage,
        _ => null,
    };
}
