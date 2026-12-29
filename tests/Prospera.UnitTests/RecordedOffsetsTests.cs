using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Loans;

namespace Prospera.UnitTests;

/// <summary>Offsets as the change record keeps them, which undoing and dismissing what a bank's notes give read back.</summary>
public sealed class RecordedOffsetsTests
{
    private const string One = "019b0000-0000-7000-8000-00000000000a", Two = "019b0000-0000-7000-8000-00000000000b";

    private static readonly OffsetNights[] Times =
        [new(new(One), null, new(2030, 2, 3)), new(new(One), new(2030, 6, 9), new(2031, 1, 17)), new(new(One), new(2031, 3, 1), null), new(new(Two), null, null)];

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
            Assert.Equal(Times, RecordedOffsets.Read(RecordedOffsets.Write(Times.Reverse())));
            Assert.Equal([], RecordedOffsets.Read(RecordedOffsets.Write([])));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    /// <summary>
    /// Homes have records in this form. If this fails because the wording changed, <see cref="RecordedOffsets"/> has to go on reading this one:
    /// otherwise nobody can undo what they accepted before, and what they dismissed is offered again.
    /// </summary>
    [Fact]
    public void The_form_in_records_already_kept_is_this_one()
    {
        const string kept = $"{One} to 2030-02-03, {One} from 2030-06-09 to 2031-01-17, {One} from 2031-03-01, {Two}", kinds = $"{One} was Savings";

        Assert.Equal(kept, RecordedOffsets.Write(Times));
        Assert.Equal(Times, RecordedOffsets.Read(kept));
        Assert.Equal([], RecordedOffsets.Read("none"));
        Assert.Equal(kinds, RecordedOffsets.WriteKinds([new(new(One), AccountKind.Savings)]));
        Assert.Equal([new(new(One), AccountKind.Savings)], RecordedOffsets.ReadKinds(kinds)!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("None")]
    [InlineData("Rainy day")]
    [InlineData($"{One} from 2030-06-31")]
    [InlineData($"{One} from 9 Jun 2030")]
    [InlineData($"{One} from 2030-06-09, ")]
    [InlineData($"{One} from 2030-06-09 and more")]
    [InlineData($"{Two}, {One}")]
    public void Anything_else_is_not_read_at_all(string? text) => Assert.Null(RecordedOffsets.Read(text));

    [Fact]
    public void What_closed_loans_had_is_read_back_whole_or_not_at_all()
    {
        const string kept = $"{Two} had {One} from 2030-06-09 to 2031-01-17, {Two} had {One} from 2031-03-01";
        HeldOffset[] taken = [new(new(Two), new(new(One), new(2030, 6, 9), new(2031, 1, 17))), new(new(Two), new(new(One), new(2031, 3, 1), null))];

        Assert.Equal(kept, RecordedOffsets.WriteTaken(taken.Reverse()));
        Assert.Equal(taken, RecordedOffsets.ReadTaken(kept));
        Assert.All([null, "", One, $"{Two} had ", $"{Two} had none", $"{Two} had {One} and more", $"a loan had {One}"], text => Assert.Null(RecordedOffsets.ReadTaken(text)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(One)]
    [InlineData($"{One} was Something")]
    [InlineData($"{One} was Savings, {One} was Savings")]
    public void Other_kinds_are_not_read_at_all(string? text) => Assert.Null(RecordedOffsets.ReadKinds(text));
}
