using System.Text.RegularExpressions;

namespace Prospera.IntegrationTests;

/// <summary>
/// For a test that some digits are nowhere in an answer. An id is made at random and sometimes has four of them in a row ("442e-7391-9d2e"), and an account's last four can't be anything but digits,
/// so the ids are taken out before anybody looks.
/// </summary>
internal static partial class Ids
{
    public static string WithoutIds(this string text) => Id().Replace(text, "(an id)");

    /// <summary>A whole one and nothing else, so that a number beside it is still seen.</summary>
    [GeneratedRegex("(?<![0-9a-z])[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(?![0-9a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Id();
}

public class IdsTests
{
    [Theory]
    [InlineData("""{"id":"01a2d494-442e-7391-9d2e-ec228d7a5f8d"}""", false)]
    [InlineData("""{"id":"01a2d494-442e-7391-9d2e-ec228d7a5f8d","name":"Everyday 7391"}""", true)]
    [InlineData("""{"id":"01a2d494-442e-7000-9d2e-ec228d7a5f8d7391"}""", true)]
    [InlineData("0620-7391", true)]
    public void Only_digits_of_an_id_are_overlooked(string text, bool seen) => Assert.Equal(seen, text.WithoutIds().Contains("7391", StringComparison.Ordinal));
}
