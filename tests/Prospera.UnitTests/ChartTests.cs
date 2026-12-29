using System.Text.RegularExpressions;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Charts;
using static Prospera.UnitTests.Rendering;

namespace Prospera.UnitTests;

public partial class ChartTests
{
    [Theory]
    [InlineData(0, 683_916_80, 0, 800_000_00, 200_000_00)]
    [InlineData(-45_000_00, 120_000_00, -50_000_00, 150_000_00, 50_000_00)]
    [InlineData(500, 500, -100_00, 200_00, 100_00)]
    public void Steps_are_round_and_hold_every_amount(long low, long high, long min, long max, long step) =>
        Assert.Equal(new ChartScale(min, max, step), ChartScale.Nice(low, high, 4));

    [Fact]
    public void A_scale_across_zero_has_a_tick_there() => Assert.Contains(0, ChartScale.Nice(-45_000_00, 120_000_00).Ticks);

    [Theory]
    [InlineData(683_916_80, "$684k")]
    [InlineData(1_200_000_00, "$1.2m")]
    [InlineData(-45_000_00, "\u2212$45k")]
    [InlineData(-11_860_00, "\u2212$11.9k")]
    [InlineData(999_999_99, "$1m")]
    [InlineData(0, "$0")]
    public void Labels_have_about_three_figures(long cents, string text) => Assert.Equal(text, ChartScale.Label(cents));

    [Theory]
    [InlineData(1_234_50, "$1,235")]
    [InlineData(-1_234_49, "\u2212$1,234")]
    [InlineData(-49, "$0")]
    public void Estimates_are_to_the_dollar(long cents, string text) => Assert.Equal(text, MoneyText.Dollars(cents));

    [Fact]
    public async Task A_line_chart_can_be_read_without_seeing_it()
    {
        var html = await RenderAsync<LineChart>(Chart(Line("Baseline", "s-base", 0, 0, 0), Line("Trim $120", "s-2", 0, 10_000_00, 35_400_00)));

        Assert.Equal(2, Regex.Count(html, "<svg viewBox=\"0 0 (340|900) [0-9]+\" role=\"img\" aria-labelledby=\"c-(narrow|wide)\">"));
        Assert.Contains("<title id=\"c-wide\">What it shows</title>", html);
        // One for each date, in each size, naming every series.
        Assert.Equal(6, Regex.Count(html, "<rect class=\"hit\"[^>]*><title>"));
        Assert.Equal(2, Regex.Count(html, Regex.Escape("<title>Feb 2027: Baseline $0; Trim $120 $10,000</title>")));
        // The table has the same figures.
        Assert.Contains("<th scope=\"row\">Mar 2027</th>", html);
        Assert.Contains("<span class=\"money\">$35,400</span>", html);
        Assert.DoesNotMatch(ColourLiteral(), html);
    }

    /// <summary>A range is a band behind the line and a part of the tooltip, for the dates that have one. The scale holds it.</summary>
    [Fact]
    public async Task A_likely_range_is_a_band_and_is_in_the_tooltip()
    {
        var parameters = Chart(Line("Money at hand", "s-base", 60_000_00, 55_000_00, 52_000_00));
        parameters["Likely"] = new ChartRange[] { new(new(2027, 1, 31), 60_000_00, 60_000_00), new(new(2027, 2, 28), 50_000_00, 61_000_00), new(new(2027, 3, 31), -1_000_00, 105_000_00) };

        var html = await RenderAsync<LineChart>(parameters);

        Assert.Equal(2, Regex.Count(html, "<path class=\"likely\" d=\"M[^\"]*z\""));
        Assert.True(html.IndexOf("class=\"likely\"", StringComparison.Ordinal) < html.IndexOf("class=\"line s-base\"", StringComparison.Ordinal));
        Assert.Contains("<title>Jan 2027: Money at hand $60,000</title>", html);
        Assert.Contains("<title>Mar 2027: Money at hand $52,000; Likely \u2212$1,000 to $105,000</title>", System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains("[[\"Money at hand\",\"s-base\"],[\"Likely\",null]]", System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains(">$150k<", html);
        Assert.DoesNotContain("likely", await RenderAsync<LineChart>(Chart(Line("Household", "s-base", 0, 5))));
    }

    [Fact]
    public async Task Series_are_told_apart_without_colour()
    {
        var html = await RenderAsync<LineChart>(Chart(Line("Baseline", "s-base", 0, 0), Line("Trim $120", "s-2", 0, 35_400_00)));

        Assert.Equal(2, Regex.Count(html, "<span class=\"key\">"));
        Assert.Contains("<line class=\"line s-2\"", html);
        Assert.Equal(2, Regex.Count(html, """<tspan class="value-label">\$35.4k</tspan><tspan [^>]*>Trim \$120</tspan>"""));
    }

    [Theory]
    [InlineData(3.5, 8, false, 24)] // five years of months on a phone
    [InlineData(65, 6, false, 1)]
    [InlineData(23, 3, false, 2)]
    [InlineData(8, 6, true, 7)]
    public void Dates_are_labelled_only_where_they_fit(double space, int letters, bool daily, int every) =>
        Assert.Equal(every, ChartScale.LabelEvery(space, letters, daily));

    [Fact]
    public async Task One_series_needs_no_legend() =>
        Assert.DoesNotContain("class=\"legend\"", await RenderAsync<LineChart>(Chart(Line("Household", "s-base", 0, 5))));

    [Fact]
    public async Task Labels_at_the_ends_dont_touch()
    {
        var html = await RenderAsync<LineChart>(Chart(Line("A", "s-base", 0, 100_00), Line("B", "s-1", 0, 100_00), Line("C", "s-2", 0, 99_00), Line("D", "s-3", 0, 0)));

        foreach (var drawing in html.Split("<svg viewBox=\"0 0 ").Where(d => d.StartsWith("340 ", StringComparison.Ordinal) || d.StartsWith("900 ", StringComparison.Ordinal)))
        {
            var heights = EndLabel().Matches(drawing).Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
            Assert.Equal(4, heights.Count);
            Assert.All(heights.Zip(heights.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 26.9));
            Assert.True(heights[^1] < 300);
        }
    }

    [Theory]
    [InlineData(6_900_00, 9_200_00, 9_060_00)] // a jump the day before a small fall
    [InlineData(9_200_00, 6_900_00, 9_060_00)]
    [InlineData(9_200_00, 9_200_00, 6_900_00)]
    [InlineData(6_900_00, 6_900_00, 9_060_00)]
    [InlineData(9_200_00, 9_200_00, 0)]
    public async Task The_line_never_crosses_its_last_amount(long before, long eve, long last)
    {
        var parameters = Chart(new ChartSeries("Accounts would hold", "s-base",
            [.. Enumerable.Range(0, 35).Select(i => (new DateOnly(2027, 1, 1).AddDays(i), i < 33 ? before : i == 33 ? eve : last))]));
        (parameters["Daily"], parameters["Stepped"]) = (true, true);

        var html = await RenderAsync<LineChart>(parameters);

        var labels = LastAmount().Matches(html);
        var lines = SteppedLine().Matches(html);
        Assert.Equal((2, 2), (labels.Count, lines.Count));
        foreach (var (label, line) in labels.Zip(lines))
        {
            var (right, baseline) = (Number(label.Groups[1]), Number(label.Groups[2]));
            var (across, down) = (Number(line.Groups[1]), Number(line.Groups[2]));
            foreach (Match step in Step().Matches(line.Groups[3].Value))
            {
                var (nextAcross, nextDown) = (Number(step.Groups[1]), Number(step.Groups[2]));
                if (nextAcross > right - 45) Assert.False(Math.Max(down, nextDown) > baseline - 10 && Math.Min(down, nextDown) < baseline, $"Crossed at {nextAcross}");
                (across, down) = (nextAcross, nextDown);
            }

            Assert.Equal(right, across);
        }

        static double Number(Group text) => double.Parse(text.Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task An_event_is_marked_on_the_line()
    {
        var parameters = Chart(Line("Unit loan", "s-1", 5, 4, 3));
        parameters["Marks"] = new ChartMark[] { new(new(2027, 2, 10), "Interest only <ends>"), new(new(2030, 1, 1), "Too late") };

        var html = await RenderAsync<LineChart>(parameters);

        Assert.Equal(2, Regex.Count(html, "class=\"mark-line\""));
        Assert.Contains("Interest only <ends>", html);
        Assert.DoesNotContain("Too late", html);
    }

    [Fact]
    public async Task A_marks_words_stay_where_they_were_when_no_line_is_there()
    {
        var parameters = Chart(Line("Loan", "s-1", 100_00, 50_00, 0));
        parameters["Marks"] = new ChartMark[] { new(new(2027, 3, 31), "Paid off") };

        Assert.Equal(2, Regex.Count(await RenderAsync<LineChart>(parameters), "y=\"37\" text-anchor=\"end\">Paid off<"));
    }

    [Theory]
    [InlineData(400_00)] // flat along the top line of the chart
    [InlineData(380_00)]
    [InlineData(350_00)]
    [InlineData(200_00)]
    [InlineData(20_00)]
    public async Task No_line_crosses_a_marks_words(long goal)
    {
        // Three years of saving from nothing towards a goal that is a flat line.
        var months = Enumerable.Range(0, 37).Select(i => new DateOnly(2026, 1, 1).AddMonths(i + 1).AddDays(-1)).ToList();
        var parameters = Chart(new("Your plan", "s-base", [.. months.Select((m, i) => (m, i * goal / 40))]), new("Goal", "s-3", [.. months.Select(m => (m, goal))]));
        parameters["Marks"] = new ChartMark[] { new(new(2026, 12, 25), "Today"), new(new(2028, 6, 30), "Wanted by") };

        var html = await RenderAsync<LineChart>(parameters);

        var drawings = html.Split("<svg viewBox=\"0 0 ").Where(d => d.Contains("Wanted by", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, drawings.Count);
        foreach (var drawing in drawings)
        {
            var words = MarkWords().Matches(drawing);
            Assert.Equal(["Today", "Wanted by"], words.Select(w => w.Groups[4].Value));
            foreach (Match path in StraightLine().Matches(drawing))
            {
                var points = Point().Matches(path.Value).Select(p => (X: Number(p.Groups[1]), Y: Number(p.Groups[2]))).ToList();
                foreach (Match word in words)
                {
                    var (at, baseline, width) = (Number(word.Groups[1]), Number(word.Groups[2]), 6 * word.Groups[4].Length);
                    var left = word.Groups[3].Value == "end" ? at - width : at;
                    for (var x = left; x <= left + width; x++)
                    {
                        if (x < points[0].X || x > points[^1].X) continue;
                        var next = points.FindIndex(1, p => p.X >= x);
                        var (a, b) = (points[next - 1], points[next]);
                        var y = a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
                        Assert.False(y > baseline - 9 && y < baseline + 2, $"\"{word.Groups[4].Value}\" is crossed at {x:0}.");
                    }
                }
            }
        }

        static double Number(Group text) => double.Parse(text.Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData(5, 12)]
    [InlineData(5, 13)]
    [InlineData(5, 18)]
    [InlineData(5, 19)]
    [InlineData(28, 12)]
    [InlineData(28, 13)]
    [InlineData(28, 24)]
    [InlineData(28, 60)]
    [InlineData(28, 61)]
    public async Task Dates_under_the_chart_dont_touch_when_today_is_among_the_months(int day, int monthsAhead)
    {
        // Twelve month ends, today, then those ahead, as a goal's chart has them.
        var today = new DateOnly(2026, 12, day);
        var dates = Enumerable.Range(-12, 12).Select(MonthEnd).Append(today).Concat(Enumerable.Range(0, monthsAhead).Select(MonthEnd)).ToList();

        DateOnly MonthEnd(int months) => new DateOnly(2027, 1, 1).AddMonths(months).AddDays(-1);

        var html = await RenderAsync<LineChart>(Chart(new ChartSeries("Forecast", "s-base", [.. dates.Select(d => (d, 100_00L))])));

        foreach (var drawing in html.Split("<svg viewBox=\"0 0 ").Where(d => d.StartsWith("340 ", StringComparison.Ordinal) || d.StartsWith("900 ", StringComparison.Ordinal)))
        {
            var across = DateLabel().Matches(drawing).Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            Assert.True(across.Count >= 3);
            Assert.All(across.Zip(across.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 53, $"{pair.First} and {pair.Second} touch."));
        }
    }

    [Fact]
    public async Task Money_in_and_out_are_paired_columns()
    {
        var html = await RenderAsync<ColumnChart>(Chart(Line("Money in", "col-in", 15_720_00, 0), Line("Money out", "col-out", 14_682_00, 10_00)));

        Assert.Equal(4, Regex.Count(html, "<rect class=\"col-in\""));
        Assert.Equal(4, Regex.Count(html, "fill=\"url\\(#c-(narrow|wide)-hatch\\)\""));
        Assert.Contains("<title>Jan 2027: Money in $15,720; Money out $14,682</title>", html);
        Assert.Contains("<span class=\"key-box hatch\"></span>Money out", html);
        Assert.DoesNotMatch(ColourLiteral(), html);
    }

    [Fact]
    public async Task The_tooltip_gets_every_name_and_leaves_out_a_line_that_only_follows_another()
    {
        var (past, today) = (new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 28));
        var parameters = Chart(Line("A \"b\"; c", "s-base", 5_00, 9_00, 12_00), Line("Recent pace", "s-2", 5_00, 9_00, 11_00) with { FollowsUntil = today });
        parameters["ForecastAfter"] = today;

        var html = System.Net.WebUtility.HtmlDecode(await RenderAsync<LineChart>(parameters));

        Assert.Contains("data-series=\"[[\"A \\u0022b\\u0022; c\",\"s-base\"],[\"Recent pace\",\"s-2\"]]\" data-ahead=\"2\"", html);
        Assert.Contains($"<title>{past:MMM yyyy}: A \"b\"; c $5</title>", html);
        Assert.Contains("<title>Today: A \"b\"; c $9</title>", html);
        Assert.Contains("<title>Mar 2027: A \"b\"; c $12; Recent pace $11</title>", html);
    }

    [Theory]
    [InlineData(17, false)]
    [InlineData(18, true)]
    public async Task Only_a_long_chart_gets_a_window(int dates, bool has)
    {
        var html = await RenderAsync<LineChart>(Chart(Line("Cash", "s-base", new long[dates])));

        Assert.Equal(has, html.Contains("class=\"chart-window\"", StringComparison.Ordinal));
        Assert.Equal(has ? 2 : 0, Regex.Count(html, "role=\"slider\""));
    }

    [Fact]
    public async Task What_came_before_is_sent_for_the_window_and_not_drawn()
    {
        var all = Line("Saved so far", "s-base", [.. Enumerable.Range(1, 20).Select(i => i * 100L)]).Points;
        var today = all[^2].Date;
        var parameters = Chart(new ChartSeries("Forecast", "s-base", [.. all.TakeLast(3)]) { Earlier = [.. all.SkipLast(3)], Past = "Saved" });
        parameters["ForecastAfter"] = today;

        var html = System.Net.WebUtility.HtmlDecode(await RenderAsync<LineChart>(parameters));

        Assert.Equal(6, Regex.Count(html, "class=\"hit\""));
        Assert.Contains("data-gaps=\"28,31,30,", html);
        Assert.Contains("data-dates=\"Jan 2027|Feb 2027|", html);
        Assert.Contains("data-values=\"$1|$2|$3|", html);
        // Up to today it is what was saved, and only then a forecast.
        Assert.Contains("<title>Today: Saved $19</title>", html);
        Assert.Contains("<title>Aug 2028: Forecast $20</title>", html);
        Assert.Contains("""[["Forecast","s-base",null,"Saved"]]""", html);
    }

    [Fact]
    public async Task Two_dates_in_one_month_are_told_apart()
    {
        var html = await RenderAsync<LineChart>(Chart(new ChartSeries("Forecast", "s-base", [(new(2026, 12, 25), 100), (new(2026, 12, 31), 200), (new(2027, 1, 31), 300)])));

        Assert.Contains("<title>25 Dec 2026: Forecast $1</title>", html);
        Assert.Contains("<title>31 Dec 2026: Forecast $2</title>", html);
        Assert.Contains("<title>Jan 2027: Forecast $3</title>", html);
    }

    [Fact]
    public async Task A_stack_gives_its_total_first()
    {
        var parameters = Chart(Line("Alex", "fill-p1", 5_00), Line("Sam", "fill-p2", 7_00));
        (parameters["Stacked"], parameters["Total"]) = (true, "Household");

        var html = System.Net.WebUtility.HtmlDecode(await RenderAsync<ColumnChart>(parameters));

        Assert.Contains("data-series=\"[[\"Household\",null],[\"Alex\",\"fill-p1\"],[\"Sam\",\"fill-p2\"]]\"", html);
        Assert.Contains("<title>Jan 2027: Household $12; Alex $5; Sam $7</title>", html);
    }

    [Fact]
    public async Task Each_persons_part_of_money_in_and_out_is_stacked()
    {
        var parameters = Chart(Line("Alex", "col-in of-p1", 60_00, 0) with { Group = "Money in" }, Line("Sam", "col-in of-p2", 40_00, 50_00) with { Group = "Money in" },
            Line("Alex", "col-out of-p1", 30_00, -10_00) with { Group = "Money out" }, Line("Sam", "col-out of-p2", 20_00, 50_00) with { Group = "Money out" });
        parameters["Stacked"] = true;

        var html = await RenderAsync<ColumnChart>(parameters);

        Assert.Contains("<title>Jan 2027: Money in $100 (Alex $60, Sam $40); Money out $50 (Alex $30, Sam $20)</title>", html);
        Assert.Contains("""data-series="[["Money in",null],["Alex","col-in of-p1","part"],["Sam","col-in of-p2","part"],["Money out",null],""", System.Net.WebUtility.HtmlDecode(html));
        // Hatching for each person, which money in has none of.
        Assert.Equal(2, Regex.Count(html, "<pattern id=\"c-(narrow|wide)-hatch-of-p2\" class=\"of-p2\""));
        Assert.Equal(4, Regex.Count(html, "fill=\"url\\(#c-(narrow|wide)-hatch-of-p1\\)\""));
        // 0 to 100 is 160 high on a phone, from 196 up to 36. January's lower part ends at 60 and the upper one starts 2 above it.
        var january = Regex.Matches(html[..html.IndexOf("chart--wide", StringComparison.Ordinal)], "<path class=\"col-in of-p[12]\" d=\"M[0-9.]+ ([0-9.]+)V([0-9.]+)").Take(2).Select(m => (m.Groups[1].Value, m.Groups[2].Value));
        // The scale goes to -50 for the money back in February: 150 is 160 high, so 100 is 106.7 above zero at 142.7.
        Assert.Equal([("142.7", "78.7"), ("76.7", "40")], january);
        Assert.DoesNotMatch(ColourLiteral(), html);
    }

    [Theory]
    [InlineData(60_00, 40_00)]
    [InlineData(-60_00, -40_00)]
    public async Task Bands_add_up_to_the_top_line(long alex, long sam)
    {
        var parameters = Chart(Line("Alex", "s-p1", alex, alex), Line("Sam", "s-p2", sam, sam));
        (parameters["Stacked"], parameters["Total"]) = (true, "In all");

        var html = await RenderAsync<LineChart>(parameters);

        var all = MoneyText.Dollars(alex + sam);
        Assert.Equal(2, Regex.Count(html, Regex.Escape($"<title>Jan 2027: In all {all}; Alex {MoneyText.Dollars(alex)}; Sam {MoneyText.Dollars(sam)}</title>")));
        // 100 is 180 high on a phone: Sam's line is at the far end of the scale, and Alex's is 108 from zero.
        var (zero, end, middle) = alex > 0 ? ("204", "24", "96") : ("24", "204", "132");
        Assert.Contains($"<path class=\"line s-p2\" d=\"M54 {end}L266 {end}\"", html);
        Assert.Contains($"<path class=\"line s-p1\" d=\"M54 {middle}L266 {middle}\"", html);
        Assert.Contains($"<path class=\"band s-p1\" d=\"M54 {middle}L266 {middle}L266 {zero}L54 {zero}z\"", html);
        Assert.Contains($"<path class=\"band s-p2\" d=\"M54 {end}L266 {end}L266 {middle}L54 {middle}z\"", html);
    }

    [Fact]
    public async Task A_small_chart_is_one_drawing_without_words()
    {
        var parameters = Chart(Line("Offset", "s-base", 5, 9));
        parameters["Small"] = true;

        var html = await RenderAsync<LineChart>(parameters);

        Assert.Equal(1, Regex.Count(html, "<svg"));
        Assert.DoesNotContain("<text", html);
        Assert.Contains("<title id=\"c\">What it shows</title>", html);
        Assert.Contains("data-dates=\"Jan 2027|Feb 2027\" data-values=\"$0|$0\"", html);
    }

    private static Dictionary<string, object?> Chart(params ChartSeries[] series) => new() { ["Id"] = "c", ["Title"] = "What it shows", ["Series"] = series };

    private static ChartSeries Line(string name, string look, params long[] cents) =>
        new(name, look, [.. cents.Select((c, i) => (new DateOnly(2027, 1, 1).AddMonths(i + 1).AddDays(-1), c))]);

    [GeneratedRegex("#[0-9a-fA-F]{3,8}\\b|rgb\\(|hsl\\(|oklch\\(")]
    private static partial Regex ColourLiteral();

    [GeneratedRegex("<text x=\"[0-9.]+\" y=\"([0-9.]+)\"><tspan class=\"value-label\">")]
    private static partial Regex EndLabel();

    [GeneratedRegex("<text class=\"value-label\" x=\"([0-9.]+)\" y=\"([0-9.]+)\"")]
    private static partial Regex LastAmount();

    [GeneratedRegex("<path class=\"line s-base\" d=\"M([0-9.]+) ([0-9.]+)([^\"]*)\"")]
    private static partial Regex SteppedLine();

    [GeneratedRegex("<text x=\"([0-9.]+)\" y=\"([0-9.]+)\" text-anchor=\"(start|end)\">(Today|Wanted by)<")]
    private static partial Regex MarkWords();

    [GeneratedRegex("<path class=\"line [^\"]*\" d=\"M[^\"]*\"")]
    private static partial Regex StraightLine();

    [GeneratedRegex("<text x=\"([0-9.]+)\" y=\"[0-9.]+\" text-anchor=\"middle\">[A-Z][a-z]{2} 20[0-9]{2}<")]
    private static partial Regex DateLabel();

    [GeneratedRegex("[ML]([0-9.]+) ([0-9.]+)")]
    private static partial Regex Point();

    [GeneratedRegex("H([0-9.]+)V([0-9.]+)")]
    private static partial Regex Step();
}
