using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Recurring;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests.Recurring;

/// <summary>Which payment may have been for a bill that isn't marked as paid. Invented bills.</summary>
public class EarlyPaymentsTests
{
    private static readonly DateOnly Due = new(2027, 1, 14);
    private static readonly Guid Everyday = Guid.NewGuid();

    private static OwingDue Owing(long cents = -1240_00, bool varies = false, string text = "INSURANCE", LastPayment? last = null, Frequency frequency = Frequency.Yearly, bool settled = true) =>
        new(new(Guid.NewGuid(), Due, cents, varies, Everyday, text), EarlyPayments.Since(frequency, Due, settled, PaymentMatch.Usually), last);

    private static Candidate Paid(int month, int day, long cents = -1240_00, string text = "CAR INSURANCE CO", Guid? from = null) =>
        new(Guid.NewGuid(), from ?? Everyday, new(month == 1 ? 2027 : 2026, month, day), cents, text);

    private static Guid? Found(OwingDue owing, params Candidate[] payments) => EarlyPayments.Find([owing], payments).GetValueOrDefault((owing.Due.ItemId, owing.Due.Due))?.TransactionId;

    [Fact]
    public void A_payment_weeks_early_with_its_words_and_about_its_amount_may_be_it()
    {
        var early = Paid(12, 27);
        Assert.Equal(new LastPayment(early.Id, new(2026, 12, 27), -1240_00), Assert.Single(EarlyPayments.Find([Owing()], [early])).Value);
        Assert.Null(Found(Owing(), Paid(12, 27, text: "WATER CO")));
        Assert.Null(Found(Owing(), Paid(12, 27, from: Guid.NewGuid())));
        Assert.Null(Found(Owing(), Paid(12, 27, cents: 1240_00)));
        Assert.Null(Found(Owing(), Paid(12, 27, cents: -45_00)));
        // As long before as anyone can be told of it.
        Assert.NotNull(Found(Owing(), Paid(12, 17)));
        Assert.Null(Found(Owing(), Paid(12, 16)));
    }

    [Fact]
    public void One_that_varies_is_about_what_was_planned_or_what_it_was_last_time()
    {
        var last = new LastPayment(Guid.NewGuid(), new(2026, 10, 14), -900_00);
        Assert.NotNull(Found(Owing(-400_00, varies: true, last: last), Paid(12, 27, -880_00)));
        Assert.NotNull(Found(Owing(-400_00, varies: true, last: last), Paid(12, 27, -390_00)));
        Assert.Null(Found(Owing(-400_00, varies: true, last: last), Paid(12, 27, -45_00)));
    }

    [Fact]
    public void One_that_can_still_be_for_the_date_before_is_not_taken_for_the_next()
    {
        // Every month on the 14th: six days late is still December's, and until the middle while nothing has paid that.
        Assert.Equal([false, true], new[] { 20, 21 }.Select(day => Found(Owing(frequency: Frequency.Monthly), Paid(12, day)) is not null));
        Assert.Equal([false, true], new[] { 29, 30 }.Select(day => Found(Owing(frequency: Frequency.Monthly, settled: false), Paid(12, day)) is not null));
    }

    [Fact]
    public void One_payment_is_for_one_bill_and_the_nearest_in_amount()
    {
        var (car, house) = (Owing(-1200_00), Owing(-1700_00));
        var payment = Paid(12, 27, -1690_00);

        Assert.Equal([(house.Due.ItemId, payment.Id)], EarlyPayments.Find([car, house], [payment]).Select(f => (f.Key.ItemId, f.Value.TransactionId)));

        var second = Paid(12, 28, -1240_00);
        Assert.Equal(new HashSet<(Guid, Guid)> { (house.Due.ItemId, payment.Id), (car.Due.ItemId, second.Id) },
            EarlyPayments.Find([car, house], [second, payment]).Select(f => (f.Key.ItemId, f.Value.TransactionId)).ToHashSet());
    }

    [Fact]
    public void Another_bills_payment_is_not_last_time_unless_somebody_said_so()
    {
        var item = new RecurringItemEntity { Id = Guid.NewGuid(), Name = "Insurance", MatchText = "INSURANCE", Kind = RecurringKind.Bill, Frequency = Frequency.Yearly, FirstDue = new(2025, 1, 14) };
        ItemOccurrence On(int year, long cents, bool byHand = false) => new(item, new(item.Id, new(year, 1, 14), -1200_00, OccurrenceState.Paid, Guid.NewGuid(), cents, new(year, 1, 12), byHand));
        long? Last(params ItemOccurrence[] payments) => RecurringOccurrences.LastPayments(payments, new(2026, 12, 25)).GetValueOrDefault(item.Id)?.Cents;

        Assert.Equal(-1100_00, Last(On(2025, -1100_00), On(2026, -45_00)));
        Assert.Null(Last(On(2026, -45_00)));
        Assert.Equal(-600_00, Last(On(2026, -600_00)));
        Assert.Equal(-45_00, Last(On(2025, -1100_00), On(2026, -45_00, byHand: true)));
    }
}
