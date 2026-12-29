using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

public class FilesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> FileAsync(HttpClient api, FileKind kind, string more = "")
    {
        using var response = await api.GetAsync($"/feeding/v1/files/export?kind={(int)kind}&time_zone=Australia/Sydney{more}", Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(kind == FileKind.Everything ? "application/json" : "text/csv", response.Content.Headers.ContentType!.MediaType);
        return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(Ct));
    }

    private static async Task<(HttpStatusCode Status, string Text)> SendAsync(HttpClient api, string file, bool save)
    {
        using var content = new StringContent(file, Encoding.UTF8, "application/json");
        using var response = await api.PostAsync($"/feeding/v1/files:import?save={(save ? "true" : "false")}", content, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<ImportRecordsResponse> BringAsync(HttpClient api, string file, bool save)
    {
        var (status, text) = await SendAsync(api, file, save);
        Assert.True(status == HttpStatusCode.OK, text);
        return JsonParser.Default.Parse<ImportRecordsResponse>(text);
    }

    private static async Task FillAsync(HttpClient api)
    {
        var egg = await api.FoodAsync("Egg, whole", allergen: true);
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.At("2026-12-20T14:30Z"), Ebm = true, EbmMl = 120, Notes = "=1+1, \"quoted\"\nand more" });
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.At("2026-12-20T15:00Z"), Wet = NappySize.Large });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-12-20T10:00Z"), EndTime = Rest.At("2026-12-20T12:30Z") });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.At("2026-12-19T01:00Z"), WeightKg = 7.85, Scale = ScaleKind.DigitalBaby });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.At("2026-12-19T01:00Z"), TemperatureC = 37.2, RoomTemperatureC = 22 });
        await api.PostAsync<Event>("events", new Event { Time = Rest.At("2026-12-18T01:00Z"), Title = "First word", Category = EventCategory.Milestone });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.At("2026-12-18T02:00Z") });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", FoodIds = { egg.Id }, Time = Rest.At("2026-12-18T03:00Z"), MealOfDay = MealOfDay.Lunch });
        await api.PostAsync<Reaction>("reactions?time_zone=Australia/Sydney", new Reaction { Time = Rest.At("2026-12-18T04:00Z"), Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id } });
    }

    [Fact]
    public async Task Each_kind_is_a_table_a_spreadsheet_opens_with_words_as_words()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await FillAsync(api);
        var feeds = await FileAsync(api, FileKind.Feeds);
        // The mark that tells Excel it's UTF-8.
        Assert.StartsWith("\uFEFFWhen,Breast,Minutes,", feeds);
        Assert.Contains("\r\n2026-12-21 01:30,", feeds);
        // Not a sum, whatever it begins with.
        Assert.Contains("\"'=1+1, \"\"quoted\"\"\nand more\"", feeds);
        Assert.Contains("2026-12-21 02:00,L,", await FileAsync(api, FileKind.Nappies));
        Assert.Contains("2026-12-20 21:00,2026-12-20 23:30,150", await FileAsync(api, FileKind.Sleeps));
        Assert.Contains("\"Egg, whole\"", await FileAsync(api, FileKind.Solids));
        Assert.Contains("Hives,Mild,\"Egg, whole\"", await FileAsync(api, FileKind.Reactions));
        Assert.Contains("2026-12-18 13:00,Paracetamol", await FileAsync(api, FileKind.Doses));
        var measured = await FileAsync(api, FileKind.Measurements);
        // New columns are after the old ones: a spreadsheet may count on where those are.
        Assert.Contains("When,Weight kg,Length cm,Head cm,Temperature °C,Notes,Scales,Length measured with,Lying or standing,Taken,Room °C,Clothes g\r\n", measured);
        Assert.Contains("2026-12-19 12:00,7.85,,,,,Digital baby,,,,,\r\n", measured);
        Assert.Contains("2026-12-19 12:00,,,,37.2,,,,,Under the arm,22,\r\n", measured);
        Assert.Contains("First word", await FileAsync(api, FileKind.Events));
        // The days are the household's: the feed was on the 21st there.
        Assert.DoesNotContain("120", await FileAsync(api, FileKind.Feeds, "&last=2026-12-20"));
        Assert.Contains("120", await FileAsync(api, FileKind.Feeds, "&first=2026-12-21&last=2026-12-21"));
        // A night is the morning's, in a file as on the charts.
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At("2026-12-22T10:00Z"), EndTime = Rest.At("2026-12-22T19:00Z") });
        Assert.DoesNotContain("540", await FileAsync(api, FileKind.Sleeps, "&first=2026-12-22&last=2026-12-22"));
        Assert.Contains("2026-12-22 21:00,2026-12-23 06:00,540", await FileAsync(api, FileKind.Sleeps, "&first=2026-12-23&last=2026-12-23"));
        Assert.Equal((0, 1), ((await CountAsync("22")).Entries, (await CountAsync("23")).Entries));
        Assert.Equal(["kind"], (await api.RefusedAsync(HttpMethod.Get, "files/export")).Keys);
        Assert.Equal(["first"], (await api.RefusedAsync(HttpMethod.Get, "files/export?kind=2&first=2026-12-22&last=2026-12-21")).Keys);

        Task<GetExportCountsResponse> CountAsync(string day) => api.GetAsync<GetExportCountsResponse>($"files/counts?time_zone=Australia/Sydney&first=2026-12-{day}&last=2026-12-{day}");
    }

    [Fact]
    public async Task Everything_goes_into_another_household_once()
    {
        await using var from = await FeedingApp.StartAsync(containers);
        using var there = await from.ApiAsync();
        await FillAsync(there);
        var gone = await there.PostAsync<Event>("events", new Event { Time = Rest.At("2026-12-17T01:00Z"), Title = "Mistake", Category = EventCategory.Other });
        using (await there.DeleteAsync($"/feeding/v1/events/{gone.Id}", Ct)) { }
        var file = await FileAsync(there, FileKind.Everything);
        // All of it is there, for keeping, and nothing that belongs to the program.
        foreach (var said in (string[])["Paracetamol", "Egg, whole", "Hives", "Mistake", "First word"]) Assert.Contains(said, file);
        Assert.Contains("medicationDoses", file);
        Assert.DoesNotContain("dataProtection", file, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("chat", file, StringComparison.OrdinalIgnoreCase);

        await using var to = await FeedingApp.StartAsync(containers);
        using var api = await to.ApiAsync();
        var check = await BringAsync(api, file, save: false);
        Assert.Equal([("Feeds and nappies", 2, 0), ("Measurements", 2, 0), ("Sleeps", 1, 0), ("Events", 1, 0)], check.Kinds.Select(k => (k.Name, k.Added, k.AlreadyThere)));
        Assert.Contains(check.LeftOut, l => l.Contains("solids", StringComparison.OrdinalIgnoreCase));
        Assert.Empty((await api.GetAsync<ListEventsResponse>("events?query=first")).Events);

        // Pressed twice at once, and again: once each.
        await Task.WhenAll(BringAsync(api, file, true), BringAsync(api, file, true));
        Assert.All((await BringAsync(api, file, true)).Kinds, k => Assert.Equal(0, k.Added));
        await using var db = await to.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        Assert.Equal((2, 2, 1, 1), (await db.FeedingEntries.CountAsync(Ct), await db.Measurements.CountAsync(Ct), await db.SleepSessions.CountAsync(Ct), await db.Events.CountAsync(Ct)));
        var feed = await db.FeedingEntries.SingleAsync(e => e.IsEBM, Ct);
        Assert.Equal(("120", "=1+1, \"quoted\"\nand more", new DateTime(2026, 12, 20, 14, 30, 0, DateTimeKind.Utc)), (feed.AmountEBM, feed.ClinicalComments, feed.DateTime));
        Assert.Equal(7850m, (await db.WeightMeasurements.SingleAsync(Ct)).WeightGrams);
        // And that someone said how it was measured, though that's what today's app says for everyone.
        var measured = (await api.GetAsync<ListMeasurementsResponse>("measurements?from=2026-12-01T00:00:00Z&to=2027-01-01T00:00:00Z")).Measurements;
        Assert.Equal((ScaleKind.DigitalBaby, 22), (measured.Single(m => m.HasWeightKg).Scale, measured.Single(m => m.HasTemperatureC).RoomTemperatureC));
    }

    [Fact]
    public async Task Everything_for_some_days_is_what_happened_on_them_and_every_food_and_medicine()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await FillAsync(api);
        // The 21st at home, though the 20th in UTC.
        var day = JsonNode.Parse(await FileAsync(api, FileKind.Everything, "&first=2026-12-21&last=2026-12-21"))!;
        Assert.Equal((2, 0, 0, 0, 0, 0), (Of("feedingEntries"), Of("sleepSessions"), Of("events"), Of("weightMeasurements"), Of("medicationDoses"), Of("foodLogs")));
        Assert.Equal((0, 0, 1, 1), (Of("reactions"), Of("foodReactionFoods"), Of("foods"), Of("medicines")));
        day = JsonNode.Parse(await FileAsync(api, FileKind.Everything, "&last=2026-12-18"))!;
        Assert.Equal((0, 0, 1, 1, 1, 1, 1), (Of("feedingEntries"), Of("temperatureMeasurements"), Of("events"), Of("medicationDoses"), Of("foodLogs"), Of("reactions"), Of("foodReactionFoods")));
        Assert.Equal("2026-12-18", (string)day["range"]!["last"]!);
        // It comes in as any other.
        Assert.Equal([("Events", 0, 1), ("Medicines given", 0, 1)], (await BringAsync(api, day.ToJsonString(), false)).Kinds.Select(k => (k.Name, k.Added, k.AlreadyThere)));
        Assert.Equal(["first"], (await api.RefusedAsync(HttpMethod.Get, "files/export?kind=1&first=2026-12-22&last=2026-12-21")).Keys);

        int Of(string name) => day[name]!.AsArray().Count;
    }

    [Fact]
    public async Task A_workbook_has_a_sheet_for_each_kind_with_real_dates_and_figures_and_no_sums()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        await FillAsync(api);
        await api.PostAsync<Event>("events", new Event { Time = Rest.At("2026-12-18T02:00Z"), Title = "@SUM(A1)", Notes = "-2+3", Category = EventCategory.Other });
        await api.PostAsync<Event>("events", new Event { Time = Rest.At("2026-12-18T01:30Z"), Title = "Kept_x0041_as it is", Notes = "A bell \a, and\r\na line", Category = EventCategory.Other });
        using var book = await BookAsync(api);
        Assert.Equal(["Feeds", "Nappies", "Sleeps", "Solids", "Reactions", "Doses", "Measurements", "Events", "About"], book.Names);
        // The same columns as the CSV file's.
        Assert.Equal((await FileAsync(api, FileKind.Feeds)).TrimStart('\uFEFF').Split("\r\n")[0].Split(','), book.Headings("Feeds"));
        Assert.Equal((new DateTime(2026, 12, 21, 1, 30, 0), "dd/mm/yyyy hh:mm", 120.0), (DateTime.FromOADate(book.Figure("Feeds", "A2")), book.Shown("Feeds", "A2"), book.Figure("Feeds", "E2")));
        Assert.Equal((7.85, "dd/mm/yyyy"), (book.Figure("Measurements", "B2"), book.Shown("Solids", "A2")));
        // Words as they were written, and marked as words.
        Assert.Equal("=1+1, \"quoted\"\nand more", book.Text("Feeds", "J2"));
        Assert.Equal(("@SUM(A1)", "-2+3"), (book.Text("Events", "C4"), book.Text("Events", "D4")));
        Assert.All([("Feeds", "J2"), ("Events", "C4"), ("Events", "D4")], c => Assert.True(book.IsMarkedAsWords(c.Item1, c.Item2)));
        Assert.False(book.IsMarkedAsWords("Events", "C3"));
        // What XML can't hold is written as Excel writes it, and so is what would be taken for that.
        Assert.Equal(("Kept_x005F_x0041_as it is", "A bell _x0007_, and_x000D_\na line"), (book.Text("Events", "C3"), book.Text("Events", "D3")));
        Assert.False(book.HasSums);
        Assert.Contains("Australia/Sydney", book.Words("About"));
        using var day = await BookAsync(api, "&first=2026-12-21&last=2026-12-21");
        Assert.Equal((2, 1), (day.Rows("Feeds"), day.Rows("Events")));

        var browser = await app.SignInAsync("sam");
        Assert.Contains("value=\"Workbook\"", await browser.PageAsync("/feeding/files"));
        using var file = await browser.GetAsync("/feeding/files/export?kind=Feeds&first=&last=&all=Workbook", Ct);
        Assert.Equal($"feeding-records-{Today()}.xlsx", file.Content.Headers.ContentDisposition!.FileName);
    }

    private static async Task<Book> BookAsync(HttpClient api, string more = "")
    {
        using var response = await api.GetAsync($"/feeding/v1/files/export?kind=10&time_zone=Australia/Sydney{more}", Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType!.MediaType);
        return new(await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task How_much_there_is_is_counted_before_its_taken_out()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await FillAsync(api);
        var gone = await api.PostAsync<Event>("events", new Event { Time = Rest.At("2026-12-17T01:00Z"), Title = "Mistake", Category = EventCategory.Other });
        using (await api.DeleteAsync($"/feeding/v1/events/{gone.Id}", Ct)) { }
        // Eaten as a meal of two foods, which is one thing that happened.
        var pear = await api.FoodAsync("Pear");
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = pear.Id }, new MealFood { FoodId = (await api.FoodAsync("Oats")).Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", MealIds = { meal.Id }, Time = Rest.At("2026-12-21T03:00Z") });
        const string At = "files/counts?time_zone=Australia/Sydney";
        var all = await api.GetAsync<GetExportCountsResponse>(At);
        // A feed, a nappy, a sleep, two measurements, an event, a dose, a food, a meal and a reaction.
        Assert.Equal((10, 1, 3, 1), (all.Entries, all.Reactions, all.Foods, all.Medicines));
        var day = await api.GetAsync<GetExportCountsResponse>(At + "&first=2026-12-21&last=2026-12-21");
        Assert.Equal((3, 0, 3, 1), (day.Entries, day.Reactions, day.Foods, day.Medicines));
        Assert.Equal(["first"], (await api.RefusedAsync(HttpMethod.Get, At + "&first=2026-12-22&last=2026-12-21")).Keys);
    }

    [Fact]
    public async Task The_days_to_take_out_are_one_press_and_what_was_chosen_stays()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Large });
        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.Ago(24 * 20), Wet = NappySize.Small });
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync("/feeding/files");
        Assert.Contains("2 entries", Browsing.Words(page));
        foreach (var days in (string[])["7", "30", "90", "0"]) Assert.Matches($"<button[^>]*formaction=\"/feeding/files\"[^>]*name=\"days\"[^>]*value=\"{days}\"", page);
        // As the form sends it, with whatever was in the boxes.
        page = await browser.PageAsync("/feeding/files?kind=Nappies&first=&last=&days=7");
        var today = DateOnly.Parse(Today(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"name=\"first\" value=\"{today.AddDays(-6):yyyy-MM-dd}\"", page);
        Assert.Contains($"name=\"last\" value=\"{today:yyyy-MM-dd}\"", page);
        Assert.Matches("value=\"Nappies\" checked", page);
        Assert.Matches("value=\"7\"[^>]*aria-pressed=\"true\"", page);
        Assert.Contains("1 entry", Browsing.Words(page));
        page = await browser.PageAsync($"/feeding/files?kind=Nappies&first={today:yyyy-MM-dd}&last={today:yyyy-MM-dd}&days=0");
        Assert.DoesNotContain($"value=\"{today:yyyy-MM-dd}\"", page);
        Assert.Matches("value=\"0\"[^>]*aria-pressed=\"true\"", page);
        // Everything, for the days in the boxes.
        using var file = await browser.GetAsync($"/feeding/files/export?kind=Nappies&first={today:yyyy-MM-dd}&last=&all=Everything", Ct);
        Assert.EndsWith(".json", file.Content.Headers.ContentDisposition!.FileName);
        Assert.Single(JsonNode.Parse(await file.Content.ReadAsStringAsync(Ct))!["feedingEntries"]!.AsArray());
    }

    [Fact]
    public async Task What_todays_app_made_is_read_and_two_alike_are_two()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        // As its ExportAsJsonAsync writes it: enums as numbers, and what isn't set left out.
        const string Entry = """{"Id":7,"DateTime":"2026-05-01T03:04:05.678901Z","IsBF":true,"IsEBM":false,"IsIF":false,"BFDurationMinutes":12,"VitaminDAdministered":false,"WetNappies":1,"CreatedAt":"2026-05-01T03:05:00Z","IsDeleted":false}""";
        var file = $$"""{"exportedAtUtc":"2026-12-27T00:00:00Z","range":{},"feedingEntries":[{{Entry}},{{Entry}}],"temperatureMeasurements":[{"TemperatureCelsius":37.5,"Method":0,"Id":3,"DateTime":"2026-05-02T00:00:00Z","MeasurementType":"Temperature","FeedingEntryId":7,"CreatedAt":"2026-05-02T00:00:00Z","IsDeleted":false}],"weightMeasurements":[],"heightMeasurements":[],"growthMeasurements":[]}""";
        Assert.Equal([("Feeds and nappies", 2, 0), ("Measurements", 1, 0)], (await BringAsync(api, file, true)).Kinds.Select(k => (k.Name, k.Added, k.AlreadyThere)));
        Assert.Equal([("Feeds and nappies", 0, 2), ("Measurements", 0, 1)], (await BringAsync(api, file, true)).Kinds.Select(k => (k.Name, k.Added, k.AlreadyThere)));
    }

    [Fact]
    public async Task What_was_corrected_since_the_file_was_made_isnt_doubled()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { ClientId = Guid.NewGuid().ToString(), Time = Rest.At("2026-12-20T14:00Z"), Formula = true, FormulaMl = 90 });
        await api.PostAsync<Sleep>("sleeps", new Sleep { ClientId = Guid.NewGuid().ToString(), StartTime = Rest.At("2026-12-20T10:00Z"), EndTime = Rest.At("2026-12-20T12:30Z") });
        var file = JsonNode.Parse(await FileAsync(api, FileKind.Everything))!;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            await db.FeedingEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.DateTime, e => e.DateTime.AddMinutes(30)), Ct);
            await db.SleepSessions.ExecuteUpdateAsync(s => s.SetProperty(e => e.StartTime, e => e.StartTime.AddMinutes(10)), Ct);
        }

        // Another at the corrected time, from before records had numbers of their own: it's a second feed.
        file["feedingEntries"]!.AsArray().Add(JsonNode.Parse("""{"DateTime":"2026-12-20T14:30:00Z","IsIF":true,"AmountFormula":"60"}"""));
        Assert.Equal([("Feeds and nappies", 1, 1), ("Sleeps", 0, 1)], (await BringAsync(api, file.ToJsonString(), true)).Kinds.Select(k => (k.Name, k.Added, k.AlreadyThere)));
        Assert.True(feed.Id > 0);
    }

    [Fact]
    public async Task A_file_made_while_the_baby_sleeps_comes_in_without_that_sleep()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(90), Ebm = true, EbmMl = 90 });
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1) });
        var file = await FileAsync(api, FileKind.Everything);
        await using var to = await FeedingApp.StartAsync(containers);
        using var there = await to.ApiAsync();
        var brought = await BringAsync(there, file, true);
        Assert.Equal(1, brought.Kinds.Sum(k => k.Added));
        Assert.Contains("1 sleep that hasn't ended", brought.LeftOut);
        // Several, in a file from elsewhere.
        brought = await BringAsync(there, """{"sleepSessions":[{"StartTime":"2026-12-01T10:00:00Z"},{"StartTime":"2026-12-02T10:00:00Z"},{"StartTime":"2026-12-03T10:00:00Z","EndTime":"2026-12-03T11:00:00Z"}]}""", false);
        Assert.Contains("2 sleeps that haven't ended", brought.LeftOut);
        Assert.Empty((await there.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
    }

    [Fact]
    public async Task One_bad_row_doesnt_keep_the_rest_of_a_file_out()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var brought = await BringAsync(api, """
            {"feedingEntries":[{"DateTime":"2026-12-01T10:00:00Z","IsBF":true},{"DateTime":"2096-12-01T10:00:00Z","IsBF":true},{"DateTime":"2026-12-01T13:00:00Z","IsBF":true},{"DateTime":"1026-12-01T13:00:00Z","IsBF":true},{"DateTime":"never"}],
             "sleepSessions":[{"StartTime":"2026-12-02T10:00:00Z","EndTime":"2026-12-02T09:00:00Z"}]}
            """, true);
        Assert.Equal(2, brought.Kinds.Sum(k => k.Added));
        Assert.Empty(brought.LeftOut);
        Assert.Equal(4, brought.ProblemCount);
        Assert.Equal(["Feeds and nappies 2: Its time can't be right", "Feeds and nappies 4: Its time can't be right", "Feeds and nappies 5: Something in it can't be read", "Sleeps 1: Its end can't be right"], Said(brought));
        Assert.Empty((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
    }

    [Fact]
    public async Task Figures_that_cant_be_right_are_left_out_and_said()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        const string At = "\"DateTime\":\"2026-12-19T02:00:00Z\"";
        var brought = await BringAsync(api, $$"""
            {"weightMeasurements":[{ {{At}},"MeasurementType":"Bogus","WeightGrams":4000},{ {{At}},"WeightGrams":-4000},{ {{At}},"WeightGrams":1000000000}],"temperatureMeasurements":[{ {{At}},"TemperatureCelsius":90}],
             "feedingEntries":[{ {{At}},"IsIF":true,"AmountFormula":"1000000"},{ {{At}},"IsIF":true,"AmountFormula":"60-90 ml"}]}
            """, true);
        Assert.Equal([("Feeds and nappies", 1), ("Measurements", 1)], brought.Kinds.Select(k => (k.Name, k.Added)));
        Assert.Empty(brought.LeftOut);
        Assert.Equal(["Feeds and nappies 1: Its amount can't be right", "Temperatures 1: It can't be right", "Weights 2: It can't be right", "Weights 3: It can't be right"], Said(brought).Order(StringComparer.Ordinal));
        // Whatever it called itself, it's a weight, and every page that shows weights still opens.
        var browser = await app.SignInAsync("sam");
        foreach (var page in (string[])["baby", "charts/growth", "observations"]) Assert.Contains("4", await browser.PageAsync("/feeding/" + page));
        await FileAsync(api, FileKind.Measurements);
    }

    /// <summary>It was the baby who was measured: only what's said of the room is left out.</summary>
    [Fact]
    public async Task A_room_that_cant_be_right_doesnt_lose_the_temperature()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var brought = await BringAsync(api, """
            {"temperatureMeasurements":[{"DateTime":"2026-12-19T02:00:00Z","TemperatureCelsius":37,"RoomTemperature":99999999999},{"DateTime":"2026-12-19T03:00:00Z","TemperatureCelsius":37.2,"RoomTemperature":500},{"DateTime":"2026-12-19T04:00:00Z","TemperatureCelsius":37.4,"RoomTemperature":21.5}]}
            """, true);
        Assert.Equal(3, brought.Kinds.Sum(k => k.Added));
        Assert.Equal(0, brought.ProblemCount);
        Assert.Contains("rows 1 and 2 of the temperatures", Assert.Single(brought.Warnings), StringComparison.Ordinal);
        Assert.Equal([false, false, true], (await api.GetAsync<ListMeasurementsResponse>("measurements?from=2026-12-19T00:00:00Z&to=2026-12-20T00:00:00Z")).Measurements.OrderBy(m => m.Time.Seconds).Select(m => m.HasRoomTemperatureC));
    }

    [Fact]
    public async Task A_file_thats_too_big_is_refused_in_words()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (status, text) = await SendAsync(api, "{\"events\":[]" + new string(' ', 26 * 1024 * 1024) + "}", save: false);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("25 MB", text);
    }

    [Theory]
    [InlineData("""{"events":[{"OccurredAt":"2026-05-01T03:04:05Z","Title":"x","Category":99}]}""", "Something in it isn't one of the choices")]
    [InlineData("""{"events":[{"OccurredAt":"2026-05-01T03:04:05Z","Title":""}]}""", "It has no title")]
    [InlineData("""{"feedingEntries":[{"DateTime":"2026-05-01T03:04:05Z","WetNappies":7}]}""", "Something in it isn't one of the choices")]
    [InlineData("""{"feedingEntries":[null]}""", "Something in it can't be read")]
    public async Task A_row_that_cant_be_right_is_left_out_and_said(string file, string why)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var brought = await BringAsync(api, file, true);
        Assert.Equal(0, brought.Kinds.Sum(k => k.Added));
        Assert.Equal((1, why), (Assert.Single(brought.Problems).Row, brought.Problems[0].Reason));
    }

    private static IEnumerable<string> Said(ImportRecordsResponse brought) => brought.Problems.Select(p => $"{p.Table} {p.Row}: {p.Reason}");

    /// <summary>What to put right, and where, both before anything is brought in and after.</summary>
    [Fact]
    public async Task The_page_lists_the_rows_of_a_JSON_file_that_cant_come_in()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync("/feeding/files");
        var rows = string.Join(',', Enumerable.Range(0, 60).Select(_ => """{"DateTime":"2096-12-01T10:00:00Z","WeightGrams":4000}"""));
        using var check = await UploadAsync(browser, page, "{\"feedingEntries\":[{\"DateTime\":\"2026-12-01T10:00:00Z\",\"IsBF\":true}],\"weightMeasurements\":[" + rows + "]}");
        var shown = await check.Content.ReadAsStringAsync(Ct);
        const string First = "Weights, row 1: Its time can't be right.";
        foreach (var words in (string[])["60 rows can't be brought in", First, "Weights, row 50:", "the first 50", "Correct the file and bring it in again"]) Assert.Contains(words, Browsing.Words(shown), StringComparison.Ordinal);
        Assert.DoesNotContain("more)", Browsing.Words(shown), StringComparison.Ordinal);
        using var saved = await browser.SubmitAsync(shown, "bring");
        var after = Browsing.Words(await browser.PageAsync(saved.Headers.Location!.OriginalString));
        foreach (var words in (string[])["1 brought in", "60 rows weren't brought in", First, "Correct the file and bring it in again"]) Assert.Contains(words, after, StringComparison.Ordinal);
        // Said to who brought it in, once it's asked for, and to nobody else.
        Assert.DoesNotContain(First, Browsing.Words(await (await app.SignInAsync("alex")).PageAsync(saved.Headers.Location!.OriginalString)), StringComparison.Ordinal);
        Assert.DoesNotContain(First, Browsing.Words(await browser.PageAsync("/feeding/files")), StringComparison.Ordinal);

        using var none = await UploadAsync(browser, page, "{\"weightMeasurements\":[" + rows + "]}");
        var all = Browsing.Words(await none.Content.ReadAsStringAsync(Ct));
        Assert.Contains(First, all, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing new", all, StringComparison.Ordinal);
    }

    /// <summary>Which child it's of can't be told, so it isn't said to be another's.</summary>
    [Fact]
    public async Task A_row_that_doesnt_say_clearly_whose_it_is_cant_be_read()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Breast = true, Time = Rest.Ago(3) });
        var file = JsonNode.Parse(await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Everything}&time_zone=UTC&baby_id=1", Ct))!;
        file["feedingEntries"]!.AsArray().Add(JsonNode.Parse("""{"BabyId":"one","DateTime":"2026-12-01T10:00:00Z","IsBF":true}"""));
        file["feedingEntries"]!.AsArray().Add(JsonNode.Parse($$"""{"BabyId":{{second}},"DateTime":"never","IsBF":true}"""));
        using var content = new StringContent(file.ToJsonString(), Encoding.UTF8, "application/json");
        using var answer = await api.PostAsync("feeding/v1/files:import?save=true&baby_id=1", content, Ct);
        var brought = Google.Protobuf.JsonParser.Default.Parse<ImportRecordsResponse>(await answer.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["Feeds and nappies 2: Something in it can't be read"], Said(brought));
        Assert.Contains("1 record of another child", brought.LeftOut);
    }

    [Theory]
    [InlineData("not a file at all")]
    [InlineData("[1,2]")]
    [InlineData("{}")]
    [InlineData("""{"feedingEntries":[{"DateTime":"2026-05-01T03:04:05Z","IsBF":true}""")]
    public async Task A_file_that_cant_be_read_brings_in_nothing(string file)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (status, text) = await SendAsync(api, file, save: true);
        Assert.True(status == HttpStatusCode.BadRequest, $"{status} {text}");
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        Assert.Equal(0, await db.FeedingEntries.CountAsync(Ct));
    }

    [Fact]
    public async Task The_page_gives_files_and_brings_one_in_after_saying_whats_in_it()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        await FillAsync(api);
        var browser = await app.SignInAsync("sam");
        Assert.Contains("href=\"/feeding/files\"", await browser.PageAsync("/feeding/more"));
        var page = await browser.PageAsync("/feeding/files");
        using var csv = await browser.GetAsync("/feeding/files/export?kind=Sleeps&first=&last=", Ct);
        Assert.Equal(("attachment", $"feeding-sleeps-{Today()}.csv"), (csv.Content.Headers.ContentDisposition!.DispositionType, csv.Content.Headers.ContentDisposition.FileName));
        using var wrong = await browser.GetAsync("/feeding/files/export?kind=Sleeps&first=2026-12-21&last=2026-12-20", Ct);
        Assert.Equal(HttpStatusCode.Found, wrong.StatusCode);
        Assert.Contains("Start before the end", Browsing.Words(await browser.PageAsync(wrong.Headers.Location!.OriginalString)));
        using var all = await browser.GetAsync("/feeding/files/export?kind=Everything", Ct);
        var file = JsonNode.Parse(await all.Content.ReadAsStringAsync(Ct))!;
        file["sleepSessions"]!.AsArray().Add(JsonNode.Parse("""{"StartTime":"2026-12-01T10:00:00Z","EndTime":"2026-12-01T11:00:00Z"}"""));

        using var nothing = await UploadAsync(browser, page, null);
        Assert.Contains("Choose a file.", Browsing.Words(await nothing.Content.ReadAsStringAsync(Ct)));
        using var bad = await UploadAsync(browser, page, "hello");
        Assert.Contains("isn't a file of records", Browsing.Words(await bad.Content.ReadAsStringAsync(Ct)));
        using var check = await UploadAsync(browser, page, file.ToJsonString());
        var shown = await check.Content.ReadAsStringAsync(Ct);
        Assert.Contains("1 to bring in", Browsing.Words(shown));
        Assert.DoesNotContain("First word", shown);
        Assert.Empty((await api.GetAsync<ListSleepsResponse>("sleeps?from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z")).Sleeps);
        // Someone else can't bring in what was checked here.
        var alex = await app.SignInAsync("alex");
        using var theirs = await alex.PostAsync("/feeding/files/bring", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ready"] = Browsing.Form(shown, "bring").Fields["ready"], ["__RequestVerificationToken"] = Browsing.Form(await alex.PageAsync("/feeding/files"), "check").Fields["__RequestVerificationToken"],
        }), Ct);
        Assert.Contains("Choose it again", Browsing.Words(await alex.PageAsync(theirs.Headers.Location!.OriginalString)));
        // One held for each of them, so many can't fill the server's memory.
        using var second = await UploadAsync(browser, page, file.ToJsonString());
        using var first = await browser.SubmitAsync(shown, "bring");
        Assert.Contains("Choose it again", Browsing.Words(await browser.PageAsync(first.Headers.Location!.OriginalString)));
        using var saved = await browser.SubmitAsync(await second.Content.ReadAsStringAsync(Ct), "bring");
        Assert.Contains("1 brought in", Browsing.Words(await browser.PageAsync(saved.Headers.Location!.OriginalString)));
        Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps?from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z")).Sleeps);

        await AccessTests.LeaveAsync(app, browser, "feeding.food");
        var look = await browser.PageAsync("/feeding/files");
        Assert.Contains("Everything", look);
        Assert.DoesNotContain("type=\"file\"", look);
        using var refused = await UploadAsync(browser, page, file.ToJsonString());
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task A_charts_figures_are_a_table_too()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Large });
        var browser = await app.SignInAsync("sam");
        Assert.Contains("/feeding/charts/nappies/figures?range=", await browser.PageAsync("/feeding/charts/nappies"));
        using var figures = await browser.GetAsync("/feeding/charts/nappies/figures?range=30", Ct);
        Assert.Equal($"feeding-nappies-{Today()}.csv", figures.Content.Headers.ContentDisposition!.FileName);
        Assert.StartsWith("\uFEFFDay,", Encoding.UTF8.GetString(await figures.Content.ReadAsByteArrayAsync(Ct)));
        using var none = await browser.GetAsync("/feeding/charts/luck/figures", Ct);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    private static string Today() => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Australia/Sydney").ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient browser, string page, string? file)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (name, value) in Browsing.Form(page, "check").Fields.Where(f => f.Key != "file")) form.Add(new StringContent(value), name);
        var sent = new ByteArrayContent(Encoding.UTF8.GetBytes(file ?? ""));
        sent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (file is not null) form.Add(sent, "file", "records.json");
        return await browser.PostAsync("/feeding/files", form, Ct);
    }
}
