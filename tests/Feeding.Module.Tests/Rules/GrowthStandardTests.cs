using Feeding.Services;

namespace Feeding.Module.Tests.Rules;

public class GrowthStandardTests
{
    /// <summary>Published by the WHO day by day: the figures two deviations below the middle, at it, and two above, at an age in days.</summary>
    [Theory]
    [InlineData(GrowthStandard.Of.Weight, false, 10, 2.667, 3.5941, 4.738)]
    [InlineData(GrowthStandard.Of.Weight, true, 10, 2.54, 3.4314, 4.54)]
    [InlineData(GrowthStandard.Of.Length, false, 10, 47.828, 51.6427, 55.457)]
    [InlineData(GrowthStandard.Of.Length, true, 10, 47.052, 50.8365, 54.621)]
    [InlineData(GrowthStandard.Of.Head, false, 10, 33.067, 35.464, 37.861)]
    [InlineData(GrowthStandard.Of.Head, true, 10, 32.528, 34.8419, 37.156)]
    [InlineData(GrowthStandard.Of.Weight, false, 45, 3.869, 5.0404, 6.475)]
    [InlineData(GrowthStandard.Of.Weight, true, 45, 3.564, 4.6736, 6.072)]
    [InlineData(GrowthStandard.Of.Length, false, 45, 52.657, 56.6056, 60.554)]
    [InlineData(GrowthStandard.Of.Length, true, 45, 51.411, 55.4021, 59.393)]
    [InlineData(GrowthStandard.Of.Head, false, 45, 35.907, 38.2459, 40.585)]
    [InlineData(GrowthStandard.Of.Head, true, 45, 35.055, 37.4411, 39.828)]
    [InlineData(GrowthStandard.Of.Weight, false, 400, 7.947, 9.9065, 12.316)]
    [InlineData(GrowthStandard.Of.Weight, true, 400, 7.242, 9.2009, 11.844)]
    [InlineData(GrowthStandard.Of.Length, false, 400, 72.214, 77.0812, 81.948)]
    [InlineData(GrowthStandard.Of.Length, true, 400, 70.111, 75.3848, 80.659)]
    [InlineData(GrowthStandard.Of.Head, false, 400, 43.789, 46.3758, 48.963)]
    [InlineData(GrowthStandard.Of.Head, true, 400, 42.483, 45.2124, 47.941)]
    public void As_published_at_any_age(GrowthStandard.Of what, bool girl, int days, double below, double middle, double above)
    {
        foreach (var (figure, z) in new[] { (below, -2), (middle, 0), (above, 2) }) Assert.InRange(GrowthStandard.Z(what, girl, days / 30.4375, figure), z - 0.025, z + 0.025);
    }

    [Fact]
    public void As_published_at_birth_at_a_month_and_at_the_end()
    {
        foreach (var (months, kg) in new[] { (0, 3.3464), (1, 4.4709), (24, 12.1515) }) Assert.Equal(kg, GrowthStandard.At(GrowthStandard.Of.Weight, false, months, 0), 4);
    }
}
