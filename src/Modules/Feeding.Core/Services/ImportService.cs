using System.Globalization;
using System.Text;
using System.Text.Json;
using OfficeOpenXml;
using Feeding.Models;
using Feeding.Models.Measurements;
using Microsoft.EntityFrameworkCore;
using Feeding.Data;

namespace Feeding.Services;

/// <summary>
/// Conflict strategy when an incoming row's natural key (DateTime + flags) collides
/// with an existing row. Mirrors the v4 ExportImportScreen segmented control.
/// </summary>
public enum ImportConflictStrategy
{
    Skip,
    Replace,
    Newest,
}

/// <summary>
/// Service for importing feeding tracker data from Excel format
/// Supports validation, error handling, and timezone conversion
/// </summary>
public class ImportService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly List<string> _importErrors = new();

    public ImportService(IDbContextFactory<FeedingContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <summary>
    /// Dispatch to the right importer based on file extension. The screen passes
    /// the filename so we don't have to sniff bytes.
    /// </summary>
    public async Task<ImportResult> ImportAsync(byte[] fileBytes, string fileName,
        ImportConflictStrategy conflictStrategy = ImportConflictStrategy.Skip,
        bool validateOnly = false)
    {
        var ext = Path.GetExtension(fileName)?.ToLowerInvariant();
        return ext switch
        {
            ".json" => await ImportFromJsonAsync(fileBytes, conflictStrategy, validateOnly),
            ".csv" => await ImportFromCsvAsync(fileBytes, conflictStrategy, validateOnly),
            _ => await ImportFromExcelAsync(fileBytes),
        };
    }

    /// <summary>
    /// Import data from JSON (matches the shape ExportService.ExportAsJsonAsync writes).
    /// </summary>
    public async Task<ImportResult> ImportFromJsonAsync(byte[] fileBytes,
        ImportConflictStrategy conflictStrategy = ImportConflictStrategy.Skip,
        bool validateOnly = false)
    {
        _importErrors.Clear();
        var result = new ImportResult();
        try
        {
            using var doc = JsonDocument.Parse(fileBytes);
            using var context = _contextFactory.CreateDbContext();

            if (doc.RootElement.TryGetProperty("feedingEntries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in entries.EnumerateArray())
                {
                    try
                    {
                        var entry = JsonSerializer.Deserialize<FeedingEntry>(item.GetRawText(),
                            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (entry is null) continue;
                        entry.Id = 0;
                        entry.DateTime = DateTime.SpecifyKind(entry.DateTime, DateTimeKind.Utc);

                        var existing = await context.FeedingEntries.IgnoreQueryFilters()
                            .FirstOrDefaultAsync(e => e.DateTime == entry.DateTime
                                && e.IsBF == entry.IsBF && e.IsEBM == entry.IsEBM && e.IsIF == entry.IsIF);
                        if (existing is not null)
                        {
                            if (conflictStrategy == ImportConflictStrategy.Skip) { result.Skipped++; continue; }
                            if (conflictStrategy == ImportConflictStrategy.Newest && existing.UpdatedAt >= entry.UpdatedAt)
                            { result.Skipped++; continue; }
                            existing.AmountEBM = entry.AmountEBM;
                            existing.AmountFormula = entry.AmountFormula;
                            existing.BFDurationMinutes = entry.BFDurationMinutes;
                            existing.SuckingCode = entry.SuckingCode;
                            existing.WetNappies = entry.WetNappies;
                            existing.DirtyNappies = entry.DirtyNappies;
                            existing.NappiesColour = entry.NappiesColour;
                            existing.Bowels = entry.Bowels;
                            existing.ClinicalComments = entry.ClinicalComments;
                            existing.UpdatedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            entry.CreatedAt = entry.CreatedAt == default ? DateTime.UtcNow : entry.CreatedAt;
                            context.FeedingEntries.Add(entry);
                        }
                        result.FeedingEntriesImported++;
                    }
                    catch (Exception ex)
                    {
                        _importErrors.Add($"JSON entry: {ex.Message}");
                    }
                }
            }

            if (!validateOnly) await context.SaveChangesAsync();
            result.IsSuccess = _importErrors.Count == 0;
            result.Errors = _importErrors.ToList();
        }
        catch (Exception ex)
        {
            _importErrors.Add($"JSON import error: {ex.Message}");
            result.IsSuccess = false;
            result.Errors = _importErrors.ToList();
        }
        return result;
    }

    /// <summary>
    /// Import feeding entries from CSV. Header row must match ExportAsCsvAsync output.
    /// </summary>
    public async Task<ImportResult> ImportFromCsvAsync(byte[] fileBytes,
        ImportConflictStrategy conflictStrategy = ImportConflictStrategy.Skip,
        bool validateOnly = false)
    {
        _importErrors.Clear();
        var result = new ImportResult();
        try
        {
            using var context = _contextFactory.CreateDbContext();
            var text = Encoding.UTF8.GetString(fileBytes);
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length <= 1)
            {
                result.IsSuccess = true;
                return result;
            }

            for (int i = 1; i < lines.Length; i++)
            {
                try
                {
                    var fields = ParseCsvLine(lines[i]);
                    if (fields.Length < 5) continue;

                    if (!DateTime.TryParse(fields[1], CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal, out var dt))
                    {
                        _importErrors.Add($"CSV row {i + 1}: bad date '{fields[1]}'");
                        continue;
                    }
                    dt = DateTime.SpecifyKind(dt.ToUniversalTime(), DateTimeKind.Utc);

                    var entry = new FeedingEntry
                    {
                        DateTime = dt,
                        IsBF = bool.TryParse(fields[2], out var bf) && bf,
                        IsEBM = bool.TryParse(fields[3], out var ebm) && ebm,
                        IsIF = bool.TryParse(fields[4], out var ifFlag) && ifFlag,
                        AmountEBM = fields.Length > 5 ? NullIfEmpty(fields[5]) : null,
                        AmountFormula = fields.Length > 6 ? NullIfEmpty(fields[6]) : null,
                        BFDurationMinutes = fields.Length > 7 && int.TryParse(fields[7], out var bfd) ? bfd : null,
                        SuckingCode = fields.Length > 8 ? NullIfEmpty(fields[8]) : null,
                        NappiesColour = fields.Length > 11 ? NullIfEmpty(fields[11]) : null,
                        ClinicalComments = fields.Length > 13 ? NullIfEmpty(fields[13]) : null,
                        CreatedAt = DateTime.UtcNow,
                    };
                    if (fields.Length > 9 && Enum.TryParse<NappiesType>(fields[9], out var wet)) entry.WetNappies = wet;
                    if (fields.Length > 10 && Enum.TryParse<NappiesType>(fields[10], out var dirty)) entry.DirtyNappies = dirty;
                    if (fields.Length > 12 && Enum.TryParse<BowelsType>(fields[12], out var bowels)) entry.Bowels = bowels;

                    var existing = await context.FeedingEntries.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(e => e.DateTime == entry.DateTime
                            && e.IsBF == entry.IsBF && e.IsEBM == entry.IsEBM && e.IsIF == entry.IsIF);
                    if (existing is not null)
                    {
                        if (conflictStrategy == ImportConflictStrategy.Skip) { result.Skipped++; continue; }
                        existing.AmountEBM = entry.AmountEBM;
                        existing.AmountFormula = entry.AmountFormula;
                        existing.BFDurationMinutes = entry.BFDurationMinutes;
                        existing.SuckingCode = entry.SuckingCode;
                        existing.WetNappies = entry.WetNappies;
                        existing.DirtyNappies = entry.DirtyNappies;
                        existing.NappiesColour = entry.NappiesColour;
                        existing.Bowels = entry.Bowels;
                        existing.ClinicalComments = entry.ClinicalComments;
                        existing.UpdatedAt = DateTime.UtcNow;
                    }
                    else
                    {
                        context.FeedingEntries.Add(entry);
                    }
                    result.FeedingEntriesImported++;
                }
                catch (Exception ex)
                {
                    _importErrors.Add($"CSV row {i + 1}: {ex.Message}");
                }
            }

            if (!validateOnly) await context.SaveChangesAsync();
            result.IsSuccess = _importErrors.Count == 0;
            result.Errors = _importErrors.ToList();
        }
        catch (Exception ex)
        {
            _importErrors.Add($"CSV import error: {ex.Message}");
            result.IsSuccess = false;
            result.Errors = _importErrors.ToList();
        }
        return result;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string[] ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else if (c == '"') { inQuotes = false; }
                else { current.Append(c); }
            }
            else
            {
                if (c == ',') { fields.Add(current.ToString()); current.Clear(); }
                else if (c == '"') { inQuotes = true; }
                else { current.Append(c); }
            }
        }
        fields.Add(current.ToString());
        return fields.ToArray();
    }

    /// <summary>
    /// Import data from Excel file
    /// </summary>
    public async Task<ImportResult> ImportFromExcelAsync(byte[] fileBytes)
    {
        _importErrors.Clear();
        var result = new ImportResult();

        try
        {
            ExcelPackage.License.SetNonCommercialPersonal("Feeding");
            
            using var package = new ExcelPackage(new MemoryStream(fileBytes));
            using var context = _contextFactory.CreateDbContext();

            // Import different types of data based on available sheets
            foreach (var worksheet in package.Workbook.Worksheets)
            {
                switch (worksheet.Name.ToLower())
                {
                    case "feeding entries":
                        ImportFeedingEntries(worksheet, context, result);
                        break;
                    case "temperature measurements":
                        ImportTemperatureMeasurements(worksheet, context, result);
                        break;
                    case "weight measurements":
                        ImportWeightMeasurements(worksheet, context, result);
                        break;
                    case "height measurements":
                        ImportHeightMeasurements(worksheet, context, result);
                        break;
                    case "growth measurements":
                        ImportGrowthMeasurements(worksheet, context, result);
                        break;
                }
            }

            await context.SaveChangesAsync();
            result.IsSuccess = _importErrors.Count == 0;
            result.Errors = _importErrors.ToList();
        }
        catch (Exception ex)
        {
            _importErrors.Add($"Critical import error: {ex.Message}");
            result.IsSuccess = false;
            result.Errors = _importErrors.ToList();
        }

        return result;
    }

    private void ImportFeedingEntries(ExcelWorksheet worksheet, FeedingContext context, ImportResult result)
    {
        var rowCount = worksheet.Dimension?.Rows ?? 0;
        if (rowCount <= 1) return; // No data rows

        for (int row = 2; row <= rowCount; row++)
        {
            try
            {
                var entry = new FeedingEntry();

                // Parse UTC DateTime (column 3)
                if (TryParseDateTime(worksheet.Cells[row, 3].Text, out var dateTime))
                {
                    entry.DateTime = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
                }
                else
                {
                    _importErrors.Add($"Row {row}: Invalid date/time format");
                    continue;
                }

                entry.IsBF = ParseBooleanYesNo(worksheet.Cells[row, 4].Text);
                entry.IsEBM = ParseBooleanYesNo(worksheet.Cells[row, 5].Text);
                entry.IsIF = ParseBooleanYesNo(worksheet.Cells[row, 6].Text);
                
                entry.AmountEBM = worksheet.Cells[row, 7].Text?.Trim();
                entry.AmountFormula = worksheet.Cells[row, 8].Text?.Trim();
                entry.SuckingCode = worksheet.Cells[row, 9].Text?.Trim();
                
                if (Enum.TryParse<NappiesType>(worksheet.Cells[row, 10].Text, out var wetNappies))
                    entry.WetNappies = wetNappies;
                
                if (Enum.TryParse<NappiesType>(worksheet.Cells[row, 11].Text, out var dirtyNappies))
                    entry.DirtyNappies = dirtyNappies;
                
                entry.NappiesColour = worksheet.Cells[row, 12].Text?.Trim();
                
                if (Enum.TryParse<BowelsType>(worksheet.Cells[row, 13].Text, out var bowels))
                    entry.Bowels = bowels;
                
                entry.ClinicalComments = worksheet.Cells[row, 14].Text?.Trim();

                entry.CreatedAt = DateTime.UtcNow;
                entry.UpdatedAt = DateTime.UtcNow;

                context.FeedingEntries.Add(entry);
                result.FeedingEntriesImported++;
            }
            catch (Exception ex)
            {
                _importErrors.Add($"Feeding Entries Row {row}: {ex.Message}");
            }
        }
    }

    private void ImportTemperatureMeasurements(ExcelWorksheet worksheet, FeedingContext context, ImportResult result)
    {
        var rowCount = worksheet.Dimension?.Rows ?? 0;
        if (rowCount <= 1) return;

        for (int row = 2; row <= rowCount; row++)
        {
            try
            {
                var measurement = new TemperatureMeasurement();

                if (TryParseDateTime(worksheet.Cells[row, 3].Text, out var dateTime))
                {
                    measurement.DateTime = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
                }
                else
                {
                    _importErrors.Add($"Temperature Row {row}: Invalid date/time format");
                    continue;
                }

                if (decimal.TryParse(worksheet.Cells[row, 4].Text, out var temperature))
                {
                    measurement.TemperatureCelsius = temperature;
                }
                else
                {
                    _importErrors.Add($"Temperature Row {row}: Invalid temperature value");
                    continue;
                }

                if (Enum.TryParse<TemperatureMethod>(worksheet.Cells[row, 5].Text, out var method))
                {
                    measurement.Method = method;
                }

                measurement.BodyLocation = worksheet.Cells[row, 6].Text?.Trim();
                
                if (decimal.TryParse(worksheet.Cells[row, 7].Text, out var roomTemp))
                    measurement.RoomTemperature = roomTemp;

                measurement.Clothing = worksheet.Cells[row, 8].Text?.Trim();
                measurement.Notes = worksheet.Cells[row, 10].Text?.Trim();
                measurement.CreatedAt = DateTime.UtcNow;

                context.TemperatureMeasurements.Add(measurement);
                result.TemperatureMeasurementsImported++;
            }
            catch (Exception ex)
            {
                _importErrors.Add($"Temperature Row {row}: {ex.Message}");
            }
        }
    }

    private void ImportWeightMeasurements(ExcelWorksheet worksheet, FeedingContext context, ImportResult result)
    {
        var rowCount = worksheet.Dimension?.Rows ?? 0;
        if (rowCount <= 1) return;

        for (int row = 2; row <= rowCount; row++)
        {
            try
            {
                var measurement = new WeightMeasurement();

                if (TryParseDateTime(worksheet.Cells[row, 3].Text, out var dateTime))
                {
                    measurement.DateTime = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
                }
                else
                {
                    _importErrors.Add($"Weight Row {row}: Invalid date/time format");
                    continue;
                }

                if (decimal.TryParse(worksheet.Cells[row, 4].Text, out var weightKg))
                {
                    measurement.WeightGrams = weightKg * 1000m; // Convert kg to grams
                }
                else
                {
                    _importErrors.Add($"Weight Row {row}: Invalid weight value");
                    continue;
                }

                measurement.IsClothed = ParseBooleanYesNo(worksheet.Cells[row, 6].Text);
                measurement.ClothingDescription = worksheet.Cells[row, 7].Text?.Trim();
                
                if (decimal.TryParse(worksheet.Cells[row, 8].Text, out var clothingWeight))
                    measurement.ClothingWeightGrams = clothingWeight;

                if (Enum.TryParse<WeightScaleType>(worksheet.Cells[row, 9].Text, out var scaleType))
                {
                    measurement.ScaleType = scaleType;
                }

                measurement.Notes = worksheet.Cells[row, 10].Text?.Trim();
                measurement.CreatedAt = DateTime.UtcNow;

                context.WeightMeasurements.Add(measurement);
                result.WeightMeasurementsImported++;
            }
            catch (Exception ex)
            {
                _importErrors.Add($"Weight Row {row}: {ex.Message}");
            }
        }
    }

    private void ImportHeightMeasurements(ExcelWorksheet worksheet, FeedingContext context, ImportResult result)
    {
        var rowCount = worksheet.Dimension?.Rows ?? 0;
        if (rowCount <= 1) return;

        for (int row = 2; row <= rowCount; row++)
        {
            try
            {
                var measurement = new HeightMeasurement();

                if (TryParseDateTime(worksheet.Cells[row, 3].Text, out var dateTime))
                {
                    measurement.DateTime = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
                }
                else
                {
                    _importErrors.Add($"Height Row {row}: Invalid date/time format");
                    continue;
                }

                if (decimal.TryParse(worksheet.Cells[row, 4].Text, out var height))
                {
                    measurement.HeightCentimetres = height;
                }
                else
                {
                    _importErrors.Add($"Height Row {row}: Invalid height value");
                    continue;
                }

                var lyingDownText = worksheet.Cells[row, 5].Text?.ToLower().Trim();
                measurement.IsMeasuredLyingDown = lyingDownText?.Contains("yes") == true || lyingDownText?.Contains("length") == true;

                if (Enum.TryParse<HeightMeasureMethod>(worksheet.Cells[row, 6].Text, out var method))
                {
                    measurement.Method = method;
                }

                measurement.WasCooperative = ParseBooleanYesNo(worksheet.Cells[row, 7].Text);
                
                if (int.TryParse(worksheet.Cells[row, 8].Text, out var numMeasurements))
                    measurement.NumberOfMeasurements = numMeasurements;

                measurement.Notes = worksheet.Cells[row, 9].Text?.Trim();
                measurement.CreatedAt = DateTime.UtcNow;

                context.HeightMeasurements.Add(measurement);
                result.HeightMeasurementsImported++;
            }
            catch (Exception ex)
            {
                _importErrors.Add($"Height Row {row}: {ex.Message}");
            }
        }
    }

    private void ImportGrowthMeasurements(ExcelWorksheet worksheet, FeedingContext context, ImportResult result)
    {
        var rowCount = worksheet.Dimension?.Rows ?? 0;
        if (rowCount <= 1) return;

        for (int row = 2; row <= rowCount; row++)
        {
            try
            {
                var measurement = new GrowthMeasurement();

                if (TryParseDateTime(worksheet.Cells[row, 3].Text, out var dateTime))
                {
                    measurement.DateTime = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
                }
                else
                {
                    _importErrors.Add($"Growth Row {row}: Invalid date/time format");
                    continue;
                }

                if (decimal.TryParse(worksheet.Cells[row, 4].Text, out var weightKg))
                {
                    measurement.WeightGrams = weightKg * 1000m;
                }
                else
                {
                    _importErrors.Add($"Growth Row {row}: Invalid weight value");
                    continue;
                }

                if (decimal.TryParse(worksheet.Cells[row, 6].Text, out var height))
                {
                    measurement.HeightCentimetres = height;
                }
                else
                {
                    _importErrors.Add($"Growth Row {row}: Invalid height value");
                    continue;
                }

                if (decimal.TryParse(worksheet.Cells[row, 8].Text, out var headCirc))
                    measurement.HeadCircumferenceCm = headCirc;

                measurement.IsClothed = ParseBooleanYesNo(worksheet.Cells[row, 9].Text);
                measurement.IsMeasuredLyingDown = ParseBooleanYesNo(worksheet.Cells[row, 10].Text);

                if (Enum.TryParse<WeightScaleType>(worksheet.Cells[row, 11].Text, out var scaleType))
                    measurement.ScaleType = scaleType;

                if (Enum.TryParse<HeightMeasureMethod>(worksheet.Cells[row, 12].Text, out var heightMethod))
                    measurement.HeightMethod = heightMethod;

                measurement.Notes = worksheet.Cells[row, 13].Text?.Trim();
                measurement.CreatedAt = DateTime.UtcNow;

                context.GrowthMeasurements.Add(measurement);
                result.GrowthMeasurementsImported++;
            }
            catch (Exception ex)
            {
                _importErrors.Add($"Growth Row {row}: {ex.Message}");
            }
        }
    }

    private static bool TryParseDateTime(string dateTimeText, out DateTime dateTime)
    {
        dateTime = default;
        if (string.IsNullOrWhiteSpace(dateTimeText)) return false;

        // Try multiple date formats
        var formats = new[]
        {
            "dd/MM/yyyy HH:mm:ss",
            "dd/MM/yyyy H:mm:ss",
            "d/MM/yyyy HH:mm:ss",
            "dd/M/yyyy HH:mm:ss",
            "d/M/yyyy HH:mm:ss",
            "dd/MM/yyyy HH:mm",
            "dd/MM/yyyy H:mm",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm"
        };

        return DateTime.TryParseExact(dateTimeText, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dateTime);
    }

    private static bool ParseBooleanYesNo(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var lower = text.ToLower().Trim();
        return lower == "yes" || lower == "true" || lower == "1";
    }
}

/// <summary>
/// Result of an import operation
/// </summary>
public class ImportResult
{
    public bool IsSuccess { get; set; }
    public List<string> Errors { get; set; } = new();
    public int FeedingEntriesImported { get; set; }
    public int TemperatureMeasurementsImported { get; set; }
    public int WeightMeasurementsImported { get; set; }
    public int HeightMeasurementsImported { get; set; }
    public int GrowthMeasurementsImported { get; set; }
    public int Skipped { get; set; }

    public int TotalRecordsImported => FeedingEntriesImported + TemperatureMeasurementsImported +
                                      WeightMeasurementsImported + HeightMeasurementsImported + GrowthMeasurementsImported;
}