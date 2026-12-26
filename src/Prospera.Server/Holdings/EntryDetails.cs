using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Holdings;

/// <summary>What an entry asks for, once every field is known to be right for its kind.</summary>
internal sealed record EntryDetails(
    DateOnly Date, DateOnly? SettlesOn, long UnitsE8, long AmountCents, long BrokerageCents, CostBasis CostBasis,
    long? FrankingCreditCents, long? FrankedCents, long? UnfrankedCents, long? WithheldCents, long? CarriedForwardCents, string? Reference)
{
    private const int SettlesWithin = 60;

    /// <summary>Reads what is asked, as an update's message has it. What is wrong is kept in <paramref name="read"/>.</summary>
    public static EntryDetails Read(Fields read, HoldingEntryKind kind, UpdateEntryRequest asked, DateOnly today)
    {
        var date = read.PastDay("date", asked.Date, today, "Enter a date.");
        var settles = read.Day("settles_on", asked.SettlesOn);
        if (settles < date) read.Wrong("settles_on", "This is before the trade.");
        else if (settles > date?.AddDays(SettlesWithin)) read.Wrong("settles_on", "This is long after the trade.");
        var reference = read.Line("reference", asked.Reference, HoldingEntryEntity.ReferenceMax);

        var (hasUnits, hasAmount, isTrade, isDividend, came) = (
            kind != HoldingEntryKind.Dividend,
            kind is not (HoldingEntryKind.TransferOut or HoldingEntryKind.Correction),
            kind is HoldingEntryKind.Buy or HoldingEntryKind.Sell,
            kind is HoldingEntryKind.Dividend or HoldingEntryKind.Reinvested,
            kind is HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn);

        if (!hasUnits && asked.UnitsE8 != 0) read.Wrong("units_e8", "A dividend in cash has no units.");
        else if (hasUnits && (asked.UnitsE8 < 0 || (asked.UnitsE8 == 0 && kind != HoldingEntryKind.Correction))) read.Wrong("units_e8", "Enter the units, above zero.");
        else if (asked.UnitsE8 > Whole.MostUnits) read.Wrong("units_e8", "That is more units than can be kept.");

        read.Cents("amount_cents", asked.AmountCents);
        if (!hasAmount && asked.AmountCents != 0) read.Wrong("amount_cents", "This kind of entry has no amount.");
        else if (asked.AmountCents < 0 || (asked.AmountCents == 0 && (kind == HoldingEntryKind.Buy || isDividend))) read.Wrong("amount_cents", "Enter an amount above zero.");

        if (asked.BrokerageCents != 0 && !isTrade) read.Wrong("brokerage_cents", "Only a buy or a sale has brokerage.");
        else if (asked.BrokerageCents < 0) read.Wrong("brokerage_cents", "Enter brokerage without a minus sign.");
        else if (kind == HoldingEntryKind.Buy && asked.BrokerageCents > asked.AmountCents) read.Wrong("brokerage_cents", "This is more than was paid in all. Brokerage is a part of that.");
        read.Cents("brokerage_cents", asked.BrokerageCents);

        var basis = CostBasis.Exact;
        if (came)
        {
            basis = asked.CostBasis != CostBasis.Unspecified ? asked.CostBasis : asked.AmountCents == 0 ? CostBasis.NotKnown : CostBasis.Estimate;
            if (!Enum.IsDefined(basis)) read.Wrong("cost_basis", "Choose how well the cost is known.");
            else if (basis == CostBasis.NotKnown && asked.AmountCents != 0) read.Wrong("amount_cents", "Leave this empty when the cost isn't known.");
        }
        else if (asked.CostBasis is not (CostBasis.Unspecified or CostBasis.Exact)) read.Wrong("cost_basis", "Only units that came without being bought can have a cost that isn't exact.");

        return new(date ?? today, settles, asked.UnitsE8, asked.AmountCents, asked.BrokerageCents, basis,
            Tax("franking_credit_cents", asked.HasFrankingCreditCents, asked.FrankingCreditCents), Tax("franked_cents", asked.HasFrankedCents, asked.FrankedCents),
            Tax("unfranked_cents", asked.HasUnfrankedCents, asked.UnfrankedCents), Tax("withheld_cents", asked.HasWithheldCents, asked.WithheldCents),
            Tax("carried_forward_cents", asked.HasCarriedForwardCents, asked.CarriedForwardCents, isDividend: kind == HoldingEntryKind.Reinvested), reference.Length == 0 ? null : reference);

        long? Tax(string field, bool given, long cents, bool? isDividend = null)
        {
            if (!given) return null;
            if (!(isDividend ?? kind is HoldingEntryKind.Dividend or HoldingEntryKind.Reinvested)) read.Wrong(field, field == "carried_forward_cents" ? "Only a dividend that is reinvested has this." : "Only a dividend has this.");
            else if (cents < 0) read.Wrong(field, "Enter an amount without a minus sign.");
            return read.Cents(field, cents);
        }
    }

    /// <summary>What an entry to add asks for, as one to change would.</summary>
    public static UpdateEntryRequest AsUpdate(CreateEntryRequest request)
    {
        var asked = new UpdateEntryRequest
        {
            Date = request.Date, SettlesOn = request.SettlesOn, UnitsE8 = request.UnitsE8, AmountCents = request.AmountCents, BrokerageCents = request.BrokerageCents,
            CostBasis = request.CostBasis, Reference = request.Reference,
        };
        if (request.HasFrankingCreditCents) asked.FrankingCreditCents = request.FrankingCreditCents;
        if (request.HasFrankedCents) asked.FrankedCents = request.FrankedCents;
        if (request.HasUnfrankedCents) asked.UnfrankedCents = request.UnfrankedCents;
        if (request.HasWithheldCents) asked.WithheldCents = request.WithheldCents;
        if (request.HasCarriedForwardCents) asked.CarriedForwardCents = request.CarriedForwardCents;
        return asked;
    }

    public void Apply(HoldingEntryEntity entry)
    {
        (entry.Date, entry.SettlesOn, entry.UnitsE8, entry.AmountCents, entry.BrokerageCents, entry.CostBasis) = (Date, SettlesOn, UnitsE8, AmountCents, BrokerageCents, CostBasis);
        (entry.FrankingCreditCents, entry.FrankedCents, entry.UnfrankedCents, entry.WithheldCents, entry.CarriedForwardCents, entry.Reference) =
            (FrankingCreditCents, FrankedCents, UnfrankedCents, WithheldCents, CarriedForwardCents, Reference);
    }
}
