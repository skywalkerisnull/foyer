using System.Globalization;

namespace Prospera.Server.Imports.Parsing;

/// <summary>What a bank file may hold when it's uploaded. One that was taken in is read by <see cref="Widest"/> from then on, whatever is chosen meanwhile.</summary>
public sealed record ImportLimits(int Bytes, int Rows, int Accounts)
{
    /// <summary>The most that any of them can be set to.</summary>
    public static ImportLimits Widest => new(ProsperaSettings.ImportSize.Most, ProsperaSettings.ImportRows.Most, ProsperaSettings.ImportAccounts.Most);

    public static ImportLimits Of(ISettings settings) => new(settings.Get(ProsperaSettings.ImportSize), settings.Get(ProsperaSettings.ImportRows), settings.Get(ProsperaSettings.ImportAccounts));

    /// <summary>Room in a call for the largest file as base64, and for one a little larger, which then gets a proper answer.</summary>
    public int CallBytes => Bytes / 5 * 8;

    /// <summary>"5 MB", or "1.5 MB".</summary>
    public string Size => string.Create(CultureInfo.InvariantCulture, $"{Bytes * 10L / (1 << 20) / 10m:0.#} MB");

    /// <summary>"20,000".</summary>
    public string RowsText => Rows.ToString("N0", CultureInfo.InvariantCulture);

    public string TooLarge => $"The file is larger than {Size}.";
}
