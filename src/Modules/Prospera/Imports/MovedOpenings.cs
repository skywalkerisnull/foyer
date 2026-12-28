using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Imports;

/// <summary>
/// The openings that an account's imports moved, as they stand once what a person changed since is taken in. What a person says a balance is always wins: an import that goes takes its own
/// transactions and its own move with it, and never the correction.
/// </summary>
internal static class MovedOpenings
{
    /// <summary>An opening an import moved, from what to what.</summary>
    /// <param name="Previous">What it goes back to.</param>
    /// <param name="New">What it moved it to, or what a person made of that since.</param>
    /// <param name="Corrected">Whether a person changed its balance since, so that neither is what the import wrote down.</param>
    public sealed record Move((DateOnly Date, long Cents) Previous, (DateOnly Date, long Cents) New, bool Corrected);

    /// <summary>
    /// Goes back from the opening there is now, one confirmed import at a time. As long as each finds the opening it left, what was written down is right. From the first that finds its date with
    /// another balance, a person corrected it, and the opening before it is on its own date with the balance the account has there now. One whose date a person changed is as it was written
    /// down, and so is everything before it: that opening is the person's own, and stays.
    /// </summary>
    public static async Task<Dictionary<Guid, Move>> ReadAsync(ProsperaDbContext db, AccountEntity account, CancellationToken ct)
    {
        var left = await db.Imports.AsNoTracking()
            .Where(i => i.AccountId == account.Id && i.State == ImportState.Confirmed && i.NewOpeningDate != null)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id)
            .Select(i => new Written(i.Id, i.PreviousOpeningDate!.Value, i.PreviousOpeningBalanceCents!.Value, i.NewOpeningDate!.Value, i.NewOpeningBalanceCents!.Value))
            .ToListAsync(ct);
        var moves = new Dictionary<Guid, Move>(left.Count);
        var now = (Date: account.OpeningDate, Cents: account.OpeningBalanceCents);
        // Those that came after the correction: it was made without their transactions.
        List<Guid> since = [];
        var corrected = false;
        while ((left.Find(i => i.New == now) ?? left.Find(i => i.New.Date == now.Date)) is { } next)
        {
            left.Remove(next);
            corrected |= next.New != now;
            if (!corrected) since.Add(next.Id);
            var previous = next.Previous;
            if (corrected)
            {
                var (from, to) = (now.Date, previous.Date);
                previous.Cents = now.Cents + await db.Transactions
                    .Where(t => t.AccountId == account.Id && t.Date >= from && t.Date < to && (t.ImportId == null || !since.Contains(t.ImportId.Value)))
                    .SumAsync(t => t.AmountCents, ct);
            }

            moves[next.Id] = new(previous, now, corrected);
            now = previous;
        }

        foreach (var other in left) moves[other.Id] = new(other.Previous, other.New, false);
        return moves;
    }

    /// <summary>
    /// Writes a correction down on the imports it reaches, which are locked, before any transaction goes: afterwards nothing says what they came to, and the last import out would go back to
    /// another balance than the first would have.
    /// </summary>
    public static async Task KeepAsync(ProsperaDbContext db, IReadOnlyDictionary<Guid, Move> moves, CancellationToken ct)
    {
        var ids = moves.Where(m => m.Value.Corrected).Select(m => m.Key).ToList();
        if (ids.Count == 0) return;
        foreach (var import in await db.Imports.Where(i => ids.Contains(i.Id)).ToListAsync(ct))
        {
            (import.PreviousOpeningDate, import.PreviousOpeningBalanceCents) = moves[import.Id].Previous;
            (import.NewOpeningDate, import.NewOpeningBalanceCents) = moves[import.Id].New;
        }
    }

    private sealed record Written(Guid Id, DateOnly PreviousDate, long PreviousCents, DateOnly NewDate, long NewCents)
    {
        public (DateOnly Date, long Cents) Previous => (PreviousDate, PreviousCents);

        public (DateOnly Date, long Cents) New => (NewDate, NewCents);
    }
}
