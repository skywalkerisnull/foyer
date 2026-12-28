using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DocumentFormat.OpenXml.Spreadsheet;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>CSV files and workbooks, brought in.</summary>
public class TableFilesTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static readonly FileKind[] Tables = [FileKind.Feeds, FileKind.Nappies, FileKind.Sleeps, FileKind.Solids, FileKind.Reactions, FileKind.Doses, FileKind.Measurements, FileKind.Events];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<byte[]> FileAsync(HttpClient api, FileKind kind)
    {
        using var response = await api.GetAsync($"/feeding/v1/files/export?kind={(int)kind}&time_zone={Sydney}", Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    private static async Task<string> WordsAsync(HttpClient api, FileKind kind) => Encoding.UTF8.GetString(await FileAsync(api, kind));

    private static async Task<(HttpStatusCode Status, string Text)> SendAsync(HttpClient api, byte[] file, bool save, string zone = Sydney)
    {
        using var content = new ByteArrayContent(file) { Headers = { ContentType = new("application/octet-stream") } };
        using var response = await api.PostAsync($"/feeding/v1/files:import?save={(save ? "true" : "false")}&time_zone={zone}", content, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<ImportRecordsResponse> BringAsync(HttpClient api, byte[] file, bool save = true, string zone = Sydney)
    {
        var (status, text) = await SendAsync(api, file, save, zone);
        Assert.True(status == HttpStatusCode.OK, text);
        return JsonParser.Default.Parse<ImportRecordsResponse>(text);
    }

    private static Task<ImportRecordsResponse> BringAsync(HttpClient api, string file, bool save = true) => BringAsync(api, Encoding.UTF8.GetBytes(file), save);
    private static IEnumerable<(string, int, int)> Kinds(ImportRecordsResponse brought) => brought.Kinds.Select(k => (k.Name, k.Added, k.AlreadyThere));

    /// <summary>A bit of everything, with what's awkward in a table: seconds, commas, new lines, sums, and a feed and nappy that are one record.</summary>
    private static async Task FillAsync(HttpClient api, FeedingApp app)
    {
        var (egg, oats) = (await api.FoodAsync("Egg, whole", allergen: true), await api.FoodAsync("Oats"));
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg.Id, Amount = "half" }, new MealFood { FoodId = oats.Id } } });
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.At("2026-12-20T14:30:27Z"), Ebm = true, EbmMl = 120, VitaminD = true, Notes = "=1+1, \"quoted\"\nand more" });
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.At("2026-12-20T16:30Z"), Breast = true, BreastMinutes = 12, Attachment = "B", Notes = "-" });
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-12-20T15:00:59Z"), Wet = NappySize.Large });
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-12-20T15:10Z"), Dirty = NappySize.Small, Bowels = Bowels.Wet, Colour = NappyColour.Yellow });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-12-20T10:00Z"), EndTime = Rest.At("2026-12-20T12:30Z") });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.At("2026-12-19T01:00Z"), WeightKg = 7.85, ClothingGrams = 150, LengthCm = 68.5, HeadCm = 43, Scale = ScaleKind.Hospital, LengthMethod = LengthMethod.Tape, LengthPosture = LengthPosture.Standing });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.At("2026-12-19T02:00Z"), WeightKg = 7.9, ClothingGrams = 150, Scale = ScaleKind.DigitalBaby });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.At("2026-12-19T03:00Z"), LengthCm = 69, LengthMethod = LengthMethod.Mat, LengthPosture = LengthPosture.Lying });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.At("2026-12-19T04:00Z"), HeadCm = 43.2 });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.At("2026-12-19T01:00Z"), TemperatureC = 37.2, TemperatureSite = TemperatureSite.Ear, RoomTemperatureC = 22, Notes = "+ a cough" });
        await api.PostAsync<Event>("events", new Event { Time = Rest.At("2026-12-18T01:00Z"), Title = "@home, first word", Category = EventCategory.Milestone });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.At("2026-12-18T02:00Z"), Notes = "2 mL" });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = Sydney, FoodIds = { egg.Id }, MealIds = { meal.Id }, Time = Rest.At("2026-12-18T03:00Z"), MealOfDay = MealOfDay.Lunch });
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Time = Rest.At("2026-12-18T14:00Z"), Description = "Hives", Severity = ReactionSeverity.Severe, FoodIds = { oats.Id, egg.Id } });
        await using var db = await ContextAsync(app);
        db.FeedingEntries.Add(new() { DateTime = new(2026, 12, 17, 3, 0, 0, DateTimeKind.Utc), IsIF = true, AmountFormula = "60-90 ml", WetNappies = Feeding.Models.NappiesType.M });
        await db.SaveChangesAsync(Ct);
    }

    private static Task<FeedingContext> ContextAsync(FeedingApp app) => app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);

    private static async Task NameAsync(HttpClient api)
    {
        var (egg, oats) = (await api.FoodAsync("Egg, whole"), await api.FoodAsync("Oats"));
        await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg.Id }, new MealFood { FoodId = oats.Id } } });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task What_was_taken_out_as_tables_comes_back_the_same_and_once(bool workbook)
    {
        await using var from = await FeedingApp.StartAsync(containers);
        using var there = await from.ApiAsync();
        await FillAsync(there, from);
        FileKind[] files = workbook ? [FileKind.Workbook] : Tables;
        await using var to = await FeedingApp.StartAsync(containers);
        using var api = await to.ApiAsync();
        await NameAsync(api);
        foreach (var kind in files)
        {
            var file = await FileAsync(there, kind);
            // Where it was made, all of it is there: seconds and all.
            Assert.All((await BringAsync(there, file)).Kinds, k => Assert.Equal(0, k.Added));
            // A workbook says where its times are; a CSV file can't.
            var zone = workbook ? "Australia/Perth" : Sydney;
            var check = await BringAsync(api, file, save: false, zone);
            Assert.Empty(check.Problems);
            Assert.Empty(check.LeftOut);
            Assert.NotEmpty(check.Kinds);
            var brought = await BringAsync(api, file, zone: zone);
            Assert.Equal(Kinds(check), Kinds(brought));
            Assert.All(brought.Kinds, k => Assert.Equal(0, k.AlreadyThere));
            Assert.All((await BringAsync(api, file, zone: zone)).Kinds, k => Assert.Equal(0, k.Added));
        }

        foreach (var kind in Tables) Assert.Equal(await WordsAsync(there, kind), await WordsAsync(api, kind));
        await using var db = await ContextAsync(to);
        // Weighed in clothes: what they weighed is kept, and shown without them.
        var dressed = await db.Measurements.OfType<Models.Measurements.WeightMeasurement>().SingleAsync(Ct);
        Assert.Equal((8050m, true, 150m), (dressed.WeightGrams, dressed.IsClothed, dressed.ClothingWeightGrams));
        // Eaten as a meal, it's one meal again.
        Assert.Equal((1, 2), (await db.MealLogs.CountAsync(Ct), await db.SolidFoodLogs.CountAsync(l => l.MealLogId != null, Ct)));
        Assert.Equal(new(2026, 12, 19), (await db.FoodReactions.SingleAsync(Ct)).ReactionDate);
    }

    private const string OldHeadings = "Id,DateTimeUtc,IsBF,IsEBM,IsIF,AmountEBM,AmountFormula,BFDurationMinutes,SuckingCode,WetNappies,DirtyNappies,NappiesColour,Bowels,ClinicalComments,CreatedAtUtc,IsDeleted\r\n";

    [Fact]
    public async Task The_old_apps_csv_is_in_utc_and_what_was_deleted_in_it_stays_so()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // As its ExportAsCsvAsync writes it.
        const string File = OldHeadings +
            "7,2026-05-01T03:04:05.6789010Z,True,False,False,,,12,B,S,,,,\"Slept, then fed\",2026-05-01T03:05:00.0000000Z,False\r\n" +
            "8,2026-05-01T06:00:00.0000000Z,False,True,True,90.0,\"60-90 ml\",,,,M,Y Yellow,Dry,,2026-05-01T03:05:00.0000000Z,False\r\n" +
            "9,2026-05-01T07:00:00.0000000Z,True,False,False,,,5,,,,,,Mistake,2026-05-01T03:05:00.0000000Z,True\r\n";
        var brought = await BringAsync(api, File);
        Assert.Equal([("Feeds and nappies", 2, 0)], Kinds(brought));
        Assert.Contains(brought.Warnings, w => w.Contains("vitamin D"));
        Assert.Equal([("Feeds and nappies", 0, 2)], Kinds(await BringAsync(api, File)));
        await using var db = await ContextAsync(app);
        var rows = await db.FeedingEntries.IgnoreQueryFilters().OrderBy(e => e.DateTime).ToListAsync(Ct);
        Assert.Equal((new DateTime(2026, 5, 1, 3, 4, 5, DateTimeKind.Utc).AddTicks(6789010), 12, "B", Feeding.Models.NappiesType.S, "Slept, then fed"), (rows[0].DateTime, rows[0].BFDurationMinutes, rows[0].SuckingCode, rows[0].WetNappies, rows[0].ClinicalComments));
        Assert.Equal(("90.0", "60-90 ml", Feeding.Models.NappiesType.M, "Y Yellow", Feeding.Models.BowelsType.Dry), (rows[1].AmountEBM, rows[1].AmountFormula, rows[1].DirtyNappies, rows[1].NappiesColour, rows[1].Bowels));
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public async Task The_old_apps_workbook_is_read_by_its_utc_times()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // Invented records, taken out by its own ExportService: the local column is the server's, and dates are words.
        var file = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Web/old-app.xlsx"), Ct);
        var brought = await BringAsync(api, file);
        Assert.Equal([("Feeds and nappies", 1, 0), ("Measurements", 4, 0)], Kinds(brought));
        Assert.Empty(brought.Problems);
        Assert.Empty(brought.LeftOut);
        Assert.Contains(brought.Warnings, w => w.Contains("deleted"));
        Assert.Equal([("Feeds and nappies", 0, 1), ("Measurements", 0, 4)], Kinds(await BringAsync(api, file)));
        await using var db = await ContextAsync(app);
        Assert.Equal((new DateTime(2026, 5, 1, 3, 4, 5, DateTimeKind.Utc), "90"), ((await db.FeedingEntries.SingleAsync(Ct)).DateTime, (await db.FeedingEntries.SingleAsync(Ct)).AmountFormula));
        Assert.Equal((37.5m, 21.5m, "Vest"), ((await db.TemperatureMeasurements.SingleAsync(Ct)).TemperatureCelsius, (await db.TemperatureMeasurements.SingleAsync(Ct)).RoomTemperature, (await db.TemperatureMeasurements.SingleAsync(Ct)).Clothing));
        Assert.Equal((7850m, 7650m), ((await db.WeightMeasurements.SingleAsync(Ct)).WeightGrams, (await db.WeightMeasurements.SingleAsync(Ct)).NetWeightGrams));
        Assert.Equal((68.5m, true, 2), ((await db.HeightMeasurements.SingleAsync(Ct)).HeightCentimetres, (await db.HeightMeasurements.SingleAsync(Ct)).IsMeasuredLyingDown, (await db.HeightMeasurements.SingleAsync(Ct)).NumberOfMeasurements));
        var growth = await db.GrowthMeasurements.SingleAsync(Ct);
        Assert.Equal((8000m, 69m, 43.5m, false), (growth.NetWeightGrams, growth.HeightCentimetres, growth.HeadCircumferenceCm, growth.IsMeasuredLyingDown));
    }

    /// <summary>However somebody's own spreadsheet keeps them.</summary>
    [Fact]
    public async Task A_sheet_is_read_however_it_keeps_its_words_and_dates()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        static uint Style(uint n) => n;
        var styles = new Stylesheet(
            new NumberingFormats(new NumberingFormat { NumberFormatId = 170, FormatCode = "[$-C09]d mmmm yyyy h:mm AM/PM;@" }, new NumberingFormat { NumberFormatId = 171, FormatCode = "0.0\" days\"" }) { Count = 2 },
            new Fonts(new Font()), new Fills(new Fill()), new Borders(new Border()), new CellStyleFormats(new CellFormat { NumberFormatId = 14 }),
            new CellFormats(new CellFormat(), new CellFormat { NumberFormatId = 22, ApplyNumberFormat = true }, new CellFormat { NumberFormatId = 170, ApplyNumberFormat = true }, new CellFormat { NumberFormatId = 171, ApplyNumberFormat = true }));
        var at = new DateTime(2026, 12, 1, 10, 0, 0).ToOADate().ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        Cell Date(uint style) => new() { StyleIndex = Style(style), CellValue = new(at) };
        Cell Sum(string says) => new() { DataType = CellValues.String, CellFormula = new("A1"), CellValue = new(says) };
        Cell Inline(params string[] runs) => new() { DataType = CellValues.InlineString, InlineString = new(runs.Select(r => new Run(new Text(r)))) };
        Cell Wrong() => new() { DataType = CellValues.Error, CellValue = new("#N/A") };
        object?[] headings = ["When", "Kind", "What", "Notes"];
        var brought = await BringAsync(api, Book.Make(styles, ("Events",
        [
            headings, [Date(1), "Other", "Built in", Wrong()], [Date(2), "Other", "Its own", Sum("Worked out")], [new Cell { DataType = CellValues.Date, CellValue = new("2026-12-01T10:00:00") }, "Other", Inline("In ", "place"), "a_x000A_b"],
            ["2026-12-01 10:00", "Other", 12.5, new Cell { StyleIndex = 3, CellValue = new("2") }],
        ])));
        Assert.Empty(brought.Problems);
        Assert.Equal([("Events", 4, 0)], Kinds(brought));
        await using var db = await ContextAsync(app);
        var rows = await db.Events.OrderBy(e => e.Title).ToListAsync(Ct);
        Assert.Equal(["12.5", "Built in", "In place", "Its own"], rows.Select(e => e.Title));
        Assert.Equal(["2", "", "a\nb", "Worked out"], rows.Select(e => e.Notes ?? ""));
        Assert.All(rows, e => Assert.Equal(new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc), e.OccurredAt));
    }

    [Fact]
    public async Task Rows_that_cant_be_right_are_named_with_why_and_the_rest_comes_in()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await NameAsync(api);
        await RowsAsync("When,Breast,Minutes,Expressed,Expressed mL,Formula,Formula mL,Attachment,Vitamin D,Notes\n", "2026-12-01 10:00,,,,,Yes,90,,,",
            ("31/02/2026 10:00,,,,,Yes,90,,,", "When"), ("2096-01-01 10:00,,,,,Yes,90,,,", "When can't be right"), ("2026-12-01 11:00,,,,,maybe,90,,,", "neither Yes nor No"), ("2026-12-01 12:00,,,,,,,,,", "doesn't say breast"),
            ("2026-12-01 12:00,,,,,Yes,99999,,,", "99999 mL"), ("2026-10-04 02:30,,,,,Yes,90,,,", "clocks went forward"), (",,,,,Yes,90,,,", "no When"));
        // By name and never by number, which would be taken for one.
        await RowsAsync("When,Wet,Dirty,Bowels,Colour,Notes\n", "1/12/2026 9:05,L,,,,", ("2026-12-01 10:00,2,,,,", "Wet can't be 2"), ("2026-12-01 10:00,,,,,", "neither wet nor dirty"));
        await RowsAsync("Fell asleep,Woke,Minutes\n", "2026-12-01 10:00,2026-12-01 11:00,60", ("2026-12-01 12:00,,", "hasn't ended"), ("2026-12-01 12:00,2026-12-01 11:00,", "before it starts"));
        await RowsAsync("When,Medicine,Notes\n", "2026-12-01 10:00,paracetamol,", ("2026-12-01 10:00,Ibuprofen,", "no medicine called Ibuprofen"));
        await RowsAsync("Day,Logged,Food,Meal,Meal of the day,Notes\n", "2026-12-01,2026-12-01 10:00,Oats,,Lunch,", ("2026-12-01,2026-12-01 10:00,Kiwi,,Lunch,", "no food called Kiwi"), ("2026-12-01,2026-12-01 10:00,Oats,Soup,Lunch,", "no meal called Soup"));
        // Without its food a reaction would let that be suggested again.
        await RowsAsync("When,What was seen,How bad,Foods,Suspected,Notes\n", "2026-12-01 10:00,Rash,Mild,\"Egg, whole, Oats\",,", ("2026-12-01 10:00,Hives,Mild,\"Oats, Kiwi\",,", "not all of its foods"), ("2026-12-01 10:00,Hives,Awful,Oats,,", "How bad can't be Awful"));
        await RowsAsync("When,Weight kg,Length cm,Head cm,Temperature °C,Notes\n", "2026-12-01 10:00,8.1,,,,", ("2026-12-01 10:00,8100,,,,", "can't be right"), ("2026-12-01 10:00,8.1,,,37,", "aren't one measurement"), ("2026-12-01 10:00,,,,,", "no figure"));
        await RowsAsync("When,Weight kg,Length cm,Head cm,Temperature °C,Notes,Scales,Length measured with,Lying or standing,Taken,Room °C\n", "2026-12-02 10:00,,,,37,,,,,ear,21.5",
            ("2026-12-02 10:00,8.1,,,,,Kitchen,,,,", "Scales can't be Kitchen"), ("2026-12-02 10:00,,,,37,,Hospital,,,,", "Scales is only for a weight"), ("2026-12-02 10:00,8.1,,,,,,Tape,,,", "Length measured with is only for a length"),
            ("2026-12-02 10:00,8.1,,,,,,,,Ear,", "Taken is only for a temperature"), ("2026-12-02 10:00,,,,37,,,,,,80", "Room °C can't be right"));
        await RowsAsync("When,Kind,What,Notes\n", "2026-12-01 10:00,Milestone,Crawled,", ("2026-12-01 10:00,Party,Cake,", "Kind can't be Party"), ("2026-12-01 10:00,Other,,", "doesn't say what happened"));
        var many = await BringAsync(api, "When,Kind,What,Notes\n" + string.Concat(Enumerable.Repeat("soon,Other,Cake,\n", 70)), save: false);
        Assert.Equal((50, 70), (many.Problems.Count, many.ProblemCount));

        async Task RowsAsync(string headings, string good, params (string Row, string Why)[] bad)
        {
            // An empty line is only that, and still counts as a row.
            var file = headings + string.Join("\n", bad.Select(b => b.Row)) + "\n\n" + good + "\n";
            var brought = await BringAsync(api, file);
            Assert.Equal([(1, 0)], brought.Kinds.Select(k => (k.Added, k.AlreadyThere)));
            Assert.Equal(Enumerable.Range(2, bad.Length), brought.Problems.Select(p => p.Row));
            Assert.All(brought.Problems.Zip(bad), p => Assert.Contains(p.Second.Why, p.First.Reason));
        }
    }

    /// <summary>The files written before how it was taken was in them. The first there is to choose is the mouth, which nobody said.</summary>
    [Fact]
    public async Task A_temperature_from_a_file_that_doesnt_say_how_it_was_taken_isnt_said_to_be_from_anywhere()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        const string Says = "say how a temperature was taken";
        var old = await BringAsync(api, "When,Weight kg,Length cm,Head cm,Temperature °C,Notes\n2026-12-01 10:00,,,,38.2,Hot\n2026-12-02 10:00,7.1,,,,\n");
        Assert.Equal([("Measurements", 2, 0)], Kinds(old));
        Assert.Contains(old.Warnings, w => w.Contains(Says, StringComparison.Ordinal));
        async Task<Measurement> HotAsync(string from = "2026-11-30") => (await api.GetAsync<ListMeasurementsResponse>($"measurements?from={from}T00:00:00Z&to=2026-12-09T00:00:00Z")).Measurements.Single(m => m.HasTemperatureC);
        var hot = await HotAsync();
        Assert.Equal((38.2, TemperatureSite.Unspecified), (hot.TemperatureC, hot.TemperatureSite));
        // Nor once something else of it is changed, nor in the file it's taken out to.
        hot.Notes = "Very hot";
        Assert.Equal(TemperatureSite.Unspecified, (await api.PutAsync<Measurement>($"measurements/{hot.Id}", hot)).TemperatureSite);
        Assert.DoesNotContain("Under the arm", await api.GetStringAsync("/feeding/v1/files/export?kind=FILE_KIND_MEASUREMENTS&time_zone=UTC", Ct));
        hot = await HotAsync();
        hot.TemperatureSite = TemperatureSite.Ear;
        Assert.Equal(TemperatureSite.Ear, (await api.PutAsync<Measurement>($"measurements/{hot.Id}", hot)).TemperatureSite);
        Assert.Equal(TemperatureSite.Ear, (await HotAsync()).TemperatureSite);
        // One that does say has nothing to warn of.
        var said = await BringAsync(api, "When,Weight kg,Length cm,Head cm,Temperature °C,Notes,Taken\n2026-12-03 10:00,,,,37,,Mouth\n");
        Assert.DoesNotContain(said.Warnings, w => w.Contains(Says, StringComparison.Ordinal));
        Assert.Equal(TemperatureSite.Mouth, (await HotAsync("2026-12-02")).TemperatureSite);
    }

    /// <summary>A workbook as somebody means harm with it. Any sheet can say what it likes of itself.</summary>
    private static byte[] Trap(Action<ZipArchive> with)
    {
        using var file = new MemoryStream();
        file.Write(Book.Make(null, ("Events", [["When", "Kind", "What", "Notes"], ["2026-12-01 10:00", "Other", "Cake", null]])));
        using (var zip = new ZipArchive(file, ZipArchiveMode.Update, leaveOpen: true)) with(zip);
        return file.ToArray();
    }

    private static void Rewrite(ZipArchive zip, string part, Func<string, string> with)
    {
        string words;
        using (var reader = new StreamReader(zip.GetEntry(part)!.Open())) words = reader.ReadToEnd();
        words = words.Replace("<x:", "<", StringComparison.Ordinal).Replace("</x:", "</", StringComparison.Ordinal).Replace("xmlns:x=", "xmlns=", StringComparison.Ordinal);
        var made = with(words);
        Assert.NotEqual(words, made);
        zip.GetEntry(part)!.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(part).Open());
        writer.Write(made);
    }

    [Fact]
    public async Task A_file_made_to_do_harm_is_refused_in_words_and_soon()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        const string Sheet1 = "xl/worksheets/sheet1.xml";
        Assert.Single((await BringAsync(api, Trap(_ => { }), save: false)).Kinds);
        var much = "too much";
        (string Says, byte[] File)[] traps =
        [
            // 200 MB in 200 kB.
            (much, Trap(zip =>
            {
                using var part = zip.CreateEntry("xl/media/image1.bin").Open();
                var zeros = new byte[1024 * 1024];
                for (var i = 0; i < 200; i++) part.Write(zeros);
            })),
            (much, Trap(zip => Rewrite(zip, Sheet1, x => x.Replace("</sheetData>", "</sheetData><mergeCells count=\"1\"><mergeCell ref=\"A1:XFD1048576\"/></mergeCells>")))),
            (much, Trap(zip => { for (var i = 0; i < 400; i++) zip.CreateEntry($"xl/x{i}.bin"); })),
            ("can't be read", Trap(zip => Rewrite(zip, Sheet1, x => "<!DOCTYPE lolz [<!ENTITY a \"ha\"><!ENTITY b \"&a;&a;&a;&a;\">]>" + x[(x.IndexOf("?>", StringComparison.Ordinal) + 2)..]))),
            ("1904", Trap(zip => Rewrite(zip, "xl/workbook.xml", x => x.Contains("<workbookPr", StringComparison.Ordinal) ? x.Replace("<workbookPr", "<workbookPr date1904=\"1\"") : x.Replace("<bookViews", "<workbookPr date1904=\"1\"/><bookViews")))),
            ("can't be read", [.. "PK"u8, 3, 4, .. new byte[200]]),
            // One word a sheet's every heading is a copy of; the same a little at a time; an attribute as long; one sheet named thousands of times.
            (much, Trap(zip => Rewrite(zip, Sheet1, x => x.Replace("</sheetData>", $"<row r=\"9\"><c r=\"A9\" t=\"inlineStr\"><is><t>{new string('x', 2_000_000)}</t></is></c></row></sheetData>")))),
            (much, Trap(zip => Rewrite(zip, Sheet1, x => x.Replace("</sheetData>", $"<row r=\"9\"><c r=\"A9\" t=\"inlineStr\"><is>{string.Concat(Enumerable.Repeat($"<r><t>{new string('x', 30_000)}</t></r>", 60))}</is></c></row></sheetData>")))),
            (much, Trap(zip => Rewrite(zip, Sheet1, x => x.Replace("</sheetData>", $"<row r=\"9\"><c r=\"A9\" t=\"{new string('[', 1_000_000)}\"/></row></sheetData>")))),
            // White space first doesn't hide that it's to be looked through.
            (much, Trap(zip => Rewrite(zip, Sheet1, x => new string(' ', 100) + x[(x.IndexOf("?>", StringComparison.Ordinal) + 2)..].Replace("</sheetData>", "</sheetData><mergeCells count=\"1\"><mergeCell ref=\"A1:XFD1048576\"/></mergeCells>")))),
            ("password", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[600]]),
            ("50,000 rows", Encoding.UTF8.GetBytes("When,Kind,What,Notes\n" + string.Concat(Enumerable.Repeat("2026-12-01 10:00,Other,Cake,\n", 50_010)))),
            ("never closed", "When,Kind,What,Notes\n2026-12-01 10:00,Other,\"Cake,\n"u8.ToArray()),
            ("5 MB", Encoding.UTF8.GetBytes("When,Kind,What,Notes\n" + new string('x', 6 * 1024 * 1024))),
            ("isn't a file of records", "Name,Colour\nA,B\n"u8.ToArray()),
            ("empty", []),
        ];
        foreach (var (says, file) in traps)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var (status, text) = await SendAsync(api, file, save: true);
            Assert.True(status == HttpStatusCode.BadRequest && text.Contains(says, StringComparison.Ordinal), $"{says}: {status} {text}");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{says}: {clock.Elapsed}");
        }

        await using var db = await ContextAsync(app);
        Assert.Equal(0, await db.Events.CountAsync(Ct));
        // As many rows as a sheet can have, each with next to nothing in it.
        var long_ = Trap(zip => Rewrite(zip, Sheet1, x => x.Replace("</sheetData>", string.Concat(Enumerable.Range(3, 300_000).Select(r => $"<row r=\"{r}\"><c r=\"A{r}\"><v>1</v></c></row>")) + "</sheetData>")));
        Assert.Contains(much, (await SendAsync(api, long_, save: true)).Text);
        // A sheet named again and again is read once.
        var again = await BringAsync(api, Trap(zip => Rewrite(zip, "xl/workbook.xml", x => System.Text.RegularExpressions.Regex.Replace(x, "<sheet [^>]*/>", m => m.Value + string.Concat(Enumerable.Range(100, 5000).Select(n =>
            System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(m.Value, "sheetId=\"\\d+\"", $"sheetId=\"{n}\""), " name=\"[^\"]*\"", $" name=\"E{n}\"")))))), save: false);
        Assert.Equal([("Events", 1, 0)], Kinds(again));
        // A cell far away is one cell.
        var far = await BringAsync(api, Trap(zip => Rewrite(zip, Sheet1, x => x.Replace("</sheetData>", "<row r=\"1048576\"><c r=\"XFD1048576\" t=\"str\"><v>x</v></c></row></sheetData>"))), save: false);
        Assert.Equal([("Events", 1, 0)], Kinds(far));
    }

    [Fact]
    public async Task The_page_says_which_rows_are_wrong_before_the_rest_is_brought_in()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=" + Sydney);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync("/feeding/files");
        Assert.Contains(".xlsx", page);
        using var form = new MultipartFormDataContent();
        foreach (var (name, value) in Browsing.Form(page, "check").Fields.Where(f => f.Key != "file")) form.Add(new StringContent(value), name);
        form.Add(new ByteArrayContent("When,Medicine,Notes\n2026-12-01 10:00,<b>Kava</b>,\n"u8.ToArray()), "file", "doses.csv");
        using var none = await browser.PostAsync("/feeding/files", form, Ct);
        var shown = await none.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("<b>Kava", shown);
        Assert.Contains("1 row can't be brought in", Browsing.Words(shown));
        Assert.Contains("Doses, row 2: there's no medicine called <b>Kava</b> here. Add it first.", Browsing.Words(shown));
        using var other = new MultipartFormDataContent();
        foreach (var (name, value) in Browsing.Form(page, "check").Fields.Where(f => f.Key != "file")) other.Add(new StringContent(value), name);
        other.Add(new ByteArrayContent("Fell asleep,Woke,Minutes\n2026-12-01 10:00,2026-12-01 11:00,\n"u8.ToArray()), "file", "sleeps.csv");
        using var some = await browser.PostAsync("/feeding/files", other, Ct);
        using var saved = await browser.SubmitAsync(await some.Content.ReadAsStringAsync(Ct), "bring");
        Assert.Contains("1 brought in", Browsing.Words(await browser.PageAsync(saved.Headers.Location!.OriginalString)));
        // By the clock at home.
        Assert.Equal(Rest.At("2026-11-30T23:00Z"), Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps?from=2026-11-30T00:00:00Z&to=2026-12-02T00:00:00Z")).Sleeps).StartTime);
    }
}
