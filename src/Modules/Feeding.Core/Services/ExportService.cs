using System.Globalization;
using System.Text;
using System.Text.Json;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using Feeding.Models;
using Feeding.Models.Measurements;
using Microsoft.EntityFrameworkCore;
using Feeding.Data;
using System.Drawing;

namespace Feeding.Services;

/// <summary>
/// Service for exporting feeding tracker data to Excel format
/// Supports multiple sheets for different data types with proper timezone handling
/// </summary>
public class ExportService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;

    public ExportService(IDbContextFactory<FeedingContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <summary>
    /// Export all data to Excel with multiple sheets
    /// </summary>
    public Task<byte[]> ExportAllDataAsync() => ExportAllDataAsync(null, null);

    /// <summary>
    /// Export all data to Excel with multiple sheets, optionally filtered by UTC date range.
    /// </summary>
    public async Task<byte[]> ExportAllDataAsync(DateTime? fromUtc, DateTime? toUtc)
    {
        ExcelPackage.License.SetNonCommercialPersonal("Feeding");

        using var package = new ExcelPackage();
        using var context = _contextFactory.CreateDbContext();

        await CreateFeedingEntriesSheet(package, context, fromUtc, toUtc);
        await CreateTemperatureMeasurementsSheet(package, context, fromUtc, toUtc);
        await CreateWeightMeasurementsSheet(package, context, fromUtc, toUtc);
        await CreateHeightMeasurementsSheet(package, context, fromUtc, toUtc);
        await CreateGrowthMeasurementsSheet(package, context, fromUtc, toUtc);

        CreateMetadataSheet(package);

        return package.GetAsByteArray();
    }

    /// <summary>
    /// Export all data as a single JSON document, optionally range-filtered.
    /// </summary>
    public async Task<byte[]> ExportAsJsonAsync(DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        using var context = _contextFactory.CreateDbContext();

        var feedings = await ApplyRange(context.FeedingEntries.IgnoreQueryFilters(), e => e.DateTime, fromUtc, toUtc)
            .OrderByDescending(e => e.DateTime).ToListAsync();
        var temps = await ApplyRange(context.TemperatureMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime).ToListAsync();
        var weights = await ApplyRange(context.WeightMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime).ToListAsync();
        var heights = await ApplyRange(context.HeightMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime).ToListAsync();
        var growths = await ApplyRange(context.GrowthMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime).ToListAsync();

        var payload = new
        {
            exportedAtUtc = DateTime.UtcNow,
            range = new { fromUtc, toUtc },
            feedingEntries = feedings,
            temperatureMeasurements = temps,
            weightMeasurements = weights,
            heightMeasurements = heights,
            growthMeasurements = growths,
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
        });
        return Encoding.UTF8.GetBytes(json);
    }

    /// <summary>
    /// Export feeding entries as CSV, optionally range-filtered.
    /// </summary>
    public async Task<byte[]> ExportAsCsvAsync(DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        using var context = _contextFactory.CreateDbContext();
        var entries = await ApplyRange(context.FeedingEntries.IgnoreQueryFilters(), e => e.DateTime, fromUtc, toUtc)
            .OrderByDescending(e => e.DateTime).ToListAsync();

        var sb = new StringBuilder();
        sb.AppendLine("Id,DateTimeUtc,IsBF,IsEBM,IsIF,AmountEBM,AmountFormula,BFDurationMinutes,SuckingCode,WetNappies,DirtyNappies,NappiesColour,Bowels,ClinicalComments,CreatedAtUtc,IsDeleted");

        foreach (var e in entries)
        {
            sb.Append(e.Id).Append(',');
            sb.Append(e.DateTime.ToString("o", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(e.IsBF).Append(',');
            sb.Append(e.IsEBM).Append(',');
            sb.Append(e.IsIF).Append(',');
            sb.Append(CsvEscape(e.AmountEBM)).Append(',');
            sb.Append(CsvEscape(e.AmountFormula)).Append(',');
            sb.Append(e.BFDurationMinutes?.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(CsvEscape(e.SuckingCode)).Append(',');
            sb.Append(e.WetNappies?.ToString()).Append(',');
            sb.Append(e.DirtyNappies?.ToString()).Append(',');
            sb.Append(CsvEscape(e.NappiesColour)).Append(',');
            sb.Append(e.Bowels?.ToString()).Append(',');
            sb.Append(CsvEscape(e.ClinicalComments)).Append(',');
            sb.Append(e.CreatedAt.ToString("o", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(e.IsDeleted);
            sb.AppendLine();
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static IQueryable<T> ApplyRange<T>(IQueryable<T> source, System.Linq.Expressions.Expression<Func<T, DateTime>> dateSelector, DateTime? fromUtc, DateTime? toUtc)
    {
        if (fromUtc.HasValue)
        {
            var fromVal = fromUtc.Value;
            var p = dateSelector.Parameters[0];
            var body = System.Linq.Expressions.Expression.GreaterThanOrEqual(dateSelector.Body, System.Linq.Expressions.Expression.Constant(fromVal));
            var lambda = System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(body, p);
            source = source.Where(lambda);
        }
        if (toUtc.HasValue)
        {
            var toVal = toUtc.Value;
            var p = dateSelector.Parameters[0];
            var body = System.Linq.Expressions.Expression.LessThanOrEqual(dateSelector.Body, System.Linq.Expressions.Expression.Constant(toVal));
            var lambda = System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(body, p);
            source = source.Where(lambda);
        }
        return source;
    }

    private static string CsvEscape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var needsQuotes = value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
        var escaped = value.Replace("\"", "\"\"");
        return needsQuotes ? $"\"{escaped}\"" : escaped;
    }

    /// <summary>
    /// Export only feeding entries to Excel
    /// </summary>
    public async Task<byte[]> ExportFeedingEntriesAsync()
    {
        ExcelPackage.License.SetNonCommercialPersonal("Feeding");
        
        using var package = new ExcelPackage();
        using var context = _contextFactory.CreateDbContext();

        await CreateFeedingEntriesSheet(package, context);
        CreateMetadataSheet(package);

        return package.GetAsByteArray();
    }

    /// <summary>
    /// Export only measurements to Excel
    /// </summary>
    public async Task<byte[]> ExportMeasurementsAsync()
    {
        ExcelPackage.License.SetNonCommercialPersonal("Feeding");
        
        using var package = new ExcelPackage();
        using var context = _contextFactory.CreateDbContext();

        await CreateTemperatureMeasurementsSheet(package, context);
        await CreateWeightMeasurementsSheet(package, context);
        await CreateHeightMeasurementsSheet(package, context);
        await CreateGrowthMeasurementsSheet(package, context);
        
        CreateMetadataSheet(package);

        return package.GetAsByteArray();
    }

    private Task CreateFeedingEntriesSheet(ExcelPackage package, FeedingContext context)
        => CreateFeedingEntriesSheet(package, context, null, null);

    private async Task CreateFeedingEntriesSheet(ExcelPackage package, FeedingContext context, DateTime? fromUtc, DateTime? toUtc)
    {
        var worksheet = package.Workbook.Worksheets.Add("Feeding Entries");

        // Headers
        var headers = new[]
        {
            "ID", "Date & Time (Local)", "Date & Time (UTC)", "Breastfed (BF)", "Expressed Milk (EBM)",
            "Formula (IF)", "EBM Amount (ml)", "Formula Amount (ml)", "Sucking Code", "Wet Nappies", "Dirty Nappies",
            "Nappies Colour", "Bowels", "Clinical Comments", "Created At (UTC)", "Updated At (UTC)", "Is Deleted"
        };

        for (int i = 0; i < headers.Length; i++)
        {
            worksheet.Cells[1, i + 1].Value = headers[i];
        }

        // Style headers
        StyleHeaderRow(worksheet, headers.Length);

        // Get data
        var entries = await ApplyRange(context.FeedingEntries.IgnoreQueryFilters(), e => e.DateTime, fromUtc, toUtc)
            .OrderByDescending(e => e.DateTime)
            .ToListAsync();

        // Add data rows
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var row = i + 2;

            worksheet.Cells[row, 1].Value = entry.Id;
            worksheet.Cells[row, 2].Value = entry.DateTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 3].Value = entry.DateTime.ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 4].Value = entry.IsBF ? "Yes" : "No";
            worksheet.Cells[row, 5].Value = entry.IsEBM ? "Yes" : "No";
            worksheet.Cells[row, 6].Value = entry.IsIF ? "Yes" : "No";
            worksheet.Cells[row, 7].Value = entry.AmountEBM;
            worksheet.Cells[row, 8].Value = entry.AmountFormula;
            worksheet.Cells[row, 9].Value = entry.SuckingCode;
            worksheet.Cells[row, 10].Value = entry.WetNappies?.ToString();
            worksheet.Cells[row, 11].Value = entry.DirtyNappies?.ToString();
            worksheet.Cells[row, 12].Value = entry.NappiesColour;
            worksheet.Cells[row, 13].Value = entry.Bowels?.ToString();
            worksheet.Cells[row, 14].Value = entry.ClinicalComments;
            worksheet.Cells[row, 15].Value = entry.CreatedAt.ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 16].Value = entry.UpdatedAt?.ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 17].Value = entry.IsDeleted ? "Yes" : "No";
        }

        // Auto-fit columns
        worksheet.Cells.AutoFitColumns();
    }

    private Task CreateTemperatureMeasurementsSheet(ExcelPackage package, FeedingContext context)
        => CreateTemperatureMeasurementsSheet(package, context, null, null);

    private async Task CreateTemperatureMeasurementsSheet(ExcelPackage package, FeedingContext context, DateTime? fromUtc, DateTime? toUtc)
    {
        var worksheet = package.Workbook.Worksheets.Add("Temperature Measurements");
        
        // Headers
        var headers = new[]
        {
            "ID", "Date & Time (Local)", "Date & Time (UTC)", "Temperature (°C)", "Method", 
            "Body Location", "Room Temperature (°C)", "Clothing", "Status", "Notes", "Created At (UTC)"
        };
        
        for (int i = 0; i < headers.Length; i++)
        {
            worksheet.Cells[1, i + 1].Value = headers[i];
        }

        StyleHeaderRow(worksheet, headers.Length);

        var measurements = await ApplyRange(context.TemperatureMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();

        for (int i = 0; i < measurements.Count; i++)
        {
            var measurement = measurements[i];
            var row = i + 2;

            worksheet.Cells[row, 1].Value = measurement.Id;
            worksheet.Cells[row, 2].Value = measurement.DateTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 3].Value = measurement.DateTime.ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 4].Value = (double)measurement.TemperatureCelsius;
            worksheet.Cells[row, 5].Value = measurement.Method.ToString();
            worksheet.Cells[row, 6].Value = measurement.BodyLocation;
            worksheet.Cells[row, 7].Value = measurement.RoomTemperature.HasValue ? (double)measurement.RoomTemperature.Value : null;
            worksheet.Cells[row, 8].Value = measurement.Clothing;
            worksheet.Cells[row, 9].Value = measurement.GetStatus().ToString();
            worksheet.Cells[row, 10].Value = measurement.Notes;
            worksheet.Cells[row, 11].Value = measurement.CreatedAt.ToString("dd/MM/yyyy HH:mm:ss");
        }

        worksheet.Cells.AutoFitColumns();
    }

    private Task CreateWeightMeasurementsSheet(ExcelPackage package, FeedingContext context)
        => CreateWeightMeasurementsSheet(package, context, null, null);

    private async Task CreateWeightMeasurementsSheet(ExcelPackage package, FeedingContext context, DateTime? fromUtc, DateTime? toUtc)
    {
        var worksheet = package.Workbook.Worksheets.Add("Weight Measurements");
        
        var headers = new[]
        {
            "ID", "Date & Time (Local)", "Date & Time (UTC)", "Weight (kg)", "Net Weight (kg)", 
            "Is Clothed", "Clothing Description", "Clothing Weight (g)", "Scale Type", "Notes", "Created At (UTC)"
        };
        
        for (int i = 0; i < headers.Length; i++)
        {
            worksheet.Cells[1, i + 1].Value = headers[i];
        }

        StyleHeaderRow(worksheet, headers.Length);

        var measurements = await ApplyRange(context.WeightMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();

        for (int i = 0; i < measurements.Count; i++)
        {
            var measurement = measurements[i];
            var row = i + 2;

            worksheet.Cells[row, 1].Value = measurement.Id;
            worksheet.Cells[row, 2].Value = measurement.DateTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 3].Value = measurement.DateTime.ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 4].Value = (double)(measurement.WeightGrams / 1000m);
            worksheet.Cells[row, 5].Value = (double)measurement.NetWeightKilograms;
            worksheet.Cells[row, 6].Value = measurement.IsClothed ? "Yes" : "No";
            worksheet.Cells[row, 7].Value = measurement.ClothingDescription;
            worksheet.Cells[row, 8].Value = measurement.ClothingWeightGrams;
            worksheet.Cells[row, 9].Value = measurement.ScaleType.ToString();
            worksheet.Cells[row, 10].Value = measurement.Notes;
            worksheet.Cells[row, 11].Value = measurement.CreatedAt.ToString("dd/MM/yyyy HH:mm:ss");
        }

        worksheet.Cells.AutoFitColumns();
    }

    private Task CreateHeightMeasurementsSheet(ExcelPackage package, FeedingContext context)
        => CreateHeightMeasurementsSheet(package, context, null, null);

    private async Task CreateHeightMeasurementsSheet(ExcelPackage package, FeedingContext context, DateTime? fromUtc, DateTime? toUtc)
    {
        var worksheet = package.Workbook.Worksheets.Add("Height Measurements");
        
        var headers = new[]
        {
            "ID", "Date & Time (Local)", "Date & Time (UTC)", "Height/Length (cm)", "Measured Lying Down", 
            "Method", "Was Cooperative", "Number of Measurements", "Notes", "Created At (UTC)"
        };
        
        for (int i = 0; i < headers.Length; i++)
        {
            worksheet.Cells[1, i + 1].Value = headers[i];
        }

        StyleHeaderRow(worksheet, headers.Length);

        var measurements = await ApplyRange(context.HeightMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();

        for (int i = 0; i < measurements.Count; i++)
        {
            var measurement = measurements[i];
            var row = i + 2;

            worksheet.Cells[row, 1].Value = measurement.Id;
            worksheet.Cells[row, 2].Value = measurement.DateTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 3].Value = measurement.DateTime.ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 4].Value = (double)measurement.HeightCentimetres;
            worksheet.Cells[row, 5].Value = measurement.IsMeasuredLyingDown ? "Yes (Length)" : "No (Height)";
            worksheet.Cells[row, 6].Value = measurement.Method.ToString();
            worksheet.Cells[row, 7].Value = measurement.WasCooperative ? "Yes" : "No";
            worksheet.Cells[row, 8].Value = measurement.NumberOfMeasurements;
            worksheet.Cells[row, 9].Value = measurement.Notes;
            worksheet.Cells[row, 10].Value = measurement.CreatedAt.ToString("dd/MM/yyyy HH:mm:ss");
        }

        worksheet.Cells.AutoFitColumns();
    }

    private Task CreateGrowthMeasurementsSheet(ExcelPackage package, FeedingContext context)
        => CreateGrowthMeasurementsSheet(package, context, null, null);

    private async Task CreateGrowthMeasurementsSheet(ExcelPackage package, FeedingContext context, DateTime? fromUtc, DateTime? toUtc)
    {
        var worksheet = package.Workbook.Worksheets.Add("Growth Measurements");
        
        var headers = new[]
        {
            "ID", "Date & Time (Local)", "Date & Time (UTC)", "Weight (kg)", "Net Weight (kg)", "Height/Length (cm)", 
            "BMI", "Head Circumference (cm)", "Is Clothed", "Measured Lying Down", "Scale Type", "Height Method", "Notes", "Created At (UTC)"
        };
        
        for (int i = 0; i < headers.Length; i++)
        {
            worksheet.Cells[1, i + 1].Value = headers[i];
        }

        StyleHeaderRow(worksheet, headers.Length);

        var measurements = await ApplyRange(context.GrowthMeasurements.IgnoreQueryFilters(), m => m.DateTime, fromUtc, toUtc)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();

        for (int i = 0; i < measurements.Count; i++)
        {
            var measurement = measurements[i];
            var row = i + 2;

            worksheet.Cells[row, 1].Value = measurement.Id;
            worksheet.Cells[row, 2].Value = measurement.DateTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 3].Value = measurement.DateTime.ToString("dd/MM/yyyy HH:mm:ss");
            worksheet.Cells[row, 4].Value = (double)(measurement.WeightGrams / 1000m);
            worksheet.Cells[row, 5].Value = (double)measurement.NetWeightKilograms;
            worksheet.Cells[row, 6].Value = (double)measurement.HeightCentimetres;
            worksheet.Cells[row, 7].Value = (double)measurement.BMI;
            worksheet.Cells[row, 8].Value = measurement.HeadCircumferenceCm.HasValue ? (double)measurement.HeadCircumferenceCm.Value : null;
            worksheet.Cells[row, 9].Value = measurement.IsClothed ? "Yes" : "No";
            worksheet.Cells[row, 10].Value = measurement.IsMeasuredLyingDown ? "Yes (Length)" : "No (Height)";
            worksheet.Cells[row, 11].Value = measurement.ScaleType.ToString();
            worksheet.Cells[row, 12].Value = measurement.HeightMethod.ToString();
            worksheet.Cells[row, 13].Value = measurement.Notes;
            worksheet.Cells[row, 14].Value = measurement.CreatedAt.ToString("dd/MM/yyyy HH:mm:ss");
        }

        worksheet.Cells.AutoFitColumns();
    }

    private void CreateMetadataSheet(ExcelPackage package)
    {
        var worksheet = package.Workbook.Worksheets.Add("Export Info");
        
        worksheet.Cells[1, 1].Value = "Feeding Tracker Data Export";
        worksheet.Cells[1, 1].Style.Font.Size = 16;
        worksheet.Cells[1, 1].Style.Font.Bold = true;

        worksheet.Cells[3, 1].Value = "Export Details";
        worksheet.Cells[3, 1].Style.Font.Bold = true;
        
        worksheet.Cells[4, 1].Value = "Export Date:";
        worksheet.Cells[4, 2].Value = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss");
        
        worksheet.Cells[5, 1].Value = "Export Timezone:";
        worksheet.Cells[5, 2].Value = TimeZoneInfo.Local.DisplayName;
        
        worksheet.Cells[6, 1].Value = "Application:";
        worksheet.Cells[6, 2].Value = "Baby Feeding Tracker - Australian Medical Standards";
        
        worksheet.Cells[7, 1].Value = "Units:";
        worksheet.Cells[7, 2].Value = "Metric Only (kg, cm, °C)";

        worksheet.Cells[9, 1].Value = "Important Notes";
        worksheet.Cells[9, 1].Style.Font.Bold = true;
        
        worksheet.Cells[10, 1].Value = "• All timestamps are provided in both Local and UTC time";
        worksheet.Cells[11, 1].Value = "• Temperature measurements use Celsius only";
        worksheet.Cells[12, 1].Value = "• Weight measurements are in kilograms and grams";
        worksheet.Cells[13, 1].Value = "• Height/Length measurements are in centimeters";
        worksheet.Cells[14, 1].Value = "• BMI calculations follow standard medical formulas";
        worksheet.Cells[15, 1].Value = "• Net weight accounts for clothing weight when recorded";

        worksheet.Cells.AutoFitColumns();
    }

    private static void StyleHeaderRow(ExcelWorksheet worksheet, int columnCount)
    {
        // Basic styling without fill patterns to avoid API compatibility issues
        using var range = worksheet.Cells[1, 1, 1, columnCount];
        range.Style.Font.Bold = true;
        range.Style.Font.Size = 12;
        
        // Add borders without using complex enums
        range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
        range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
        range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
        range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
    }
}