using System.Globalization;
using Prospera.Server.Loans;

namespace Prospera.UnitTests;

/// <summary>Rates as the change record keeps them, which undoing and dismissing the bank's rates read back.</summary>
public sealed class RecordedRatesTests
{
    private static readonly EnteredRate[] Rates = [new(new(2030, 2, 3), 535), new(new(2030, 6, 9), 600), new(new(2031, 1, 17), 510), new(new(2031, 9, 30), 1), new(new(2031, 10, 1), 0), new(new(2032, 12, 31), 5000)];

    [Theory]
    [InlineData("en-AU")]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    public void What_is_written_is_read_back_in_any_language(string language)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(Rates, RecordedRates.Read(RecordedRates.Write(Rates.Reverse())));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    /// <summary>
    /// Homes have records in this form. If this fails because the wording changed, <see cref="RecordedRates.Read"/> has to go on reading this one:
    /// otherwise nobody can undo what they accepted before, and what they dismissed is offered again.
    /// </summary>
    [Fact]
    public void The_form_in_records_already_kept_is_this_one()
    {
        const string kept = "5.35% from 3 Feb 2030, 6% from 9 Jun 2030, 5.1% from 17 Jan 2031, 0.01% from 30 Sep 2031, 0% from 1 Oct 2031, 50% from 31 Dec 2032";

        Assert.Equal(kept, RecordedRates.Write(Rates));
        Assert.Equal(Rates, RecordedRates.Read(kept));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("5.35%")]
    [InlineData("5.35% from 3 Feb 2030, ")]
    [InlineData("5.35% from 3 Feb 2030, 6%")]
    [InlineData("5.35% from 3 Feb 2030; 6% from 9 Jun 2030")]
    [InlineData("5.350% from 3 Feb 2030")]
    [InlineData("5.30% from 3 Feb 2030")]
    [InlineData("5,35% from 3 Feb 2030")]
    [InlineData("5.35% from 03 Feb 2030")]
    [InlineData("5.35% from 31 Feb 2030")]
    [InlineData("5.35% from 3 February 2030")]
    [InlineData("6% from 9 Jun 2030, 5.35% from 3 Feb 2030")]
    [InlineData("5.35% from 3 Feb 2030 and more")]
    public void Anything_else_is_not_read_at_all(string? text) => Assert.Null(RecordedRates.Read(text));
}
