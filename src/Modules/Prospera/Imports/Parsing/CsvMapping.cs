namespace Prospera.Server.Imports.Parsing;

/// <summary>Where a CSV file keeps what. Columns count from 0. Either one amount column, or debit and credit columns.</summary>
/// <param name="DateFormat">A .NET date format such as dd/MM/yyyy. Days and months may be written with one digit.</param>
/// <param name="FlipSigns">For files that show money out as positive.</param>
public sealed record CsvMapping(
    bool HasHeader, int DateColumn, int DescriptionColumn, int? AmountColumn, int? DebitColumn, int? CreditColumn, int? BalanceColumn, string DateFormat, bool FlipSigns);
