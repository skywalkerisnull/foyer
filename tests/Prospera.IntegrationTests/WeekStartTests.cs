using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using ProtoDay = Google.Type.DayOfWeek;

namespace Prospera.IntegrationTests;

/// <summary>
/// The day budget weeks start on. It can be changed over real records, so what matters most is what it leaves alone: every stored row, every balance, and every figure once it's put back.
/// </summary>
public sealed class WeekStartTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<WeekStart> ChangeAsync(BudgetScene scene, DayOfWeek starts, uint number) =>
        scene.Api.ChangeWeekStartAsync(new() { Starts = starts.ToProto(), Number = number }, Ct);

    private async Task<HttpClient> BrowserAsync(BudgetScene scene)
    {
        var subject = ProsperaFixture.NewSubject("Kim");
        using (var api = await fixture.ApiClientAsync(scene.Host, ProsperaRoles.Member, subject))
            await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        return await ProsperaFixture.PageClientAsync(scene.Host, subject);
    }

    /// <summary>The worked example with its bills, shared spending, a goal, a personal budget, an envelope that starts later and one that has stopped.</summary>
    private static async Task<(string Goal, Envelope Eating)> FillAsync(BudgetScene scene)
    {
        await scene.WorkedExampleWithBillsAsync();
        var joint = await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct);
        var goal = await scene.Api.CreateGoalAsync(new() { Name = "Trip", EnvelopeId = joint.Single(e => e.Name == "Holidays").Id, TargetCents = 2_000_00, TargetDate = Day(2027, 6, 30) }, Ct);
        var alexs = (await scene.Api.ListBudgetsAsync(Ct)).Single(b => b.PersonId == scene.Home.Alex.Id);
        var (lunches, lunch) = await scene.EnvelopeAsync(70_00, alexs.Id, name: "Lunches");
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 23), -45_00, categoryId: lunch.Id);
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = lunches.Id, WeeklyCents = 101_89, FromWeek = Day(2026, 12, 14) }, Ct);
        var (old, _) = await scene.EnvelopeAsync(33_33, alexs.Id, name: "Old");
        await scene.Api.ArchiveEnvelopeAsync(new() { Id = old.Id, FromWeek = Day(2026, 12, 7), Version = old.Version }, Ct);
        var sharing = await scene.Api.GetSharingAsync(Ct);
        await scene.Api.SetSharingAsync(new() { Version = sharing.Version, Choice = new() { On = true, From = Day(2026, 11, 2) } }, Ct);
        return (goal.Id, joint.Single(e => e.Name == "Eating out"));
    }

    /// <summary>Every row of every table as text, but for those that say a change was made.</summary>
    private Task<Dictionary<string, string>> RowsAsync(BudgetScene scene) => fixture.WithDatabaseAsync(async db =>
    {
        var rows = new Dictionary<string, string>();
        foreach (var table in await db.Database.SqlQueryRaw<string>("SELECT tablename::text AS \"Value\" FROM pg_tables WHERE schemaname = 'prospera'").ToListAsync(Ct))
        {
            if (table is "week_changes" or "household_version" || table.StartsWith("change", StringComparison.Ordinal)) continue;
#pragma warning disable EF1002 // The names are the database's own.
            rows[table] = (await db.Database.SqlQueryRaw<string>($"SELECT coalesce(string_agg(r::text || r.xmin::text, E'\\n' ORDER BY r::text), '') AS \"Value\" FROM prospera.\"{table}\" r").ToListAsync(Ct)).Single();
#pragma warning restore EF1002
        }

        return rows;
    }, scene.Host);

    /// <summary>What has nothing to do with where weeks are cut.</summary>
    private static async Task<List<string>> SameAlwaysAsync(BudgetScene scene)
    {
        List<string> found = [];
        var budgets = await scene.Api.ListBudgetsAsync(Ct);
        foreach (var budget in budgets)
        {
            foreach (var month in new[] { 11, 12 }) found.AddRange((await scene.MonthAsync(budget.Id, Day(2026, month, 15))).Envelopes.Select(Held));
            found.AddRange((await scene.Api.ListEnvelopesAsync(budget.Id, includeArchived: true, Ct)).Select(Text));
        }

        foreach (var account in new[] { scene.Everyday, scene.Card, scene.AlexEveryday }) found.Add(Text(await scene.Home.AccountAsync(account.Id)));
        found.Add(Text(await scene.Api.GetSharingAsync(Ct)));
        found.Add(Text((await scene.Api.RunForecastAsync(new() { Years = 1 }, Ct))));
        return found;
    }

    /// <summary>What an envelope had, took and holds. Whether it keeps up with its bills is counted in weeks, so it isn't here.</summary>
    private static string Held(EnvelopeLine line)
    {
        var held = line.Clone();
        held.Shortfall = null;
        return Text(held);
    }

    /// <summary>What goes by weeks.</summary>
    private static async Task<List<string>> WeeklyAsync(BudgetScene scene)
    {
        List<string> found = [];
        foreach (var budget in await scene.Api.ListBudgetsAsync(Ct))
        {
            for (var day = new DateOnly(2026, 11, 2); day <= BudgetScene.Today; day = day.AddDays(7)) found.Add(Text(await scene.WeekAsync(budget.Id, day.ToProto())));
            found.Add(Text(await scene.Api.GetSafeToSpendAsync(budget.Id, Ct)));
        }

        found.AddRange((await scene.Api.ListGoalProgressAsync(ct: Ct)).Goals.Select(Text));
        return found;
    }

    private static string Text(IMessage message) => message.ToString()!;

    [Fact]
    public async Task Every_change_of_day_leaves_every_record_and_balance_and_putting_it_back_puts_every_figure_back()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await FillAsync(scene);
        var (rows, same) = (await RowsAsync(scene), await SameAlwaysAsync(scene));
        var weekly = new Dictionary<DayOfWeek, List<string>> { [DayOfWeek.Monday] = await WeeklyAsync(scene) };
        uint number = 0;
        var now = DayOfWeek.Monday;
        foreach (var next in EveryPair())
        {
            number = (await ChangeAsync(scene, next, number)).Number;
            Assert.Equal(rows, await RowsAsync(scene));
            var week = await scene.WeekAsync();
            Assert.Equal((next, true, true), (week.From.ToDay().DayOfWeek, week.From.ToDay() <= BudgetScene.Today, week.To.ToDay() == week.From.ToDay().AddDays(6)));
            // The first time at each day it's looked at whole; after that, all of it must be as it was then.
            if (!weekly.TryGetValue(next, out var before))
            {
                Assert.Equal(same, await SameAlwaysAsync(scene));
                weekly[next] = await WeeklyAsync(scene);
            }
            else Assert.Equal(before[0], Text(await scene.WeekAsync(date: Day(2026, 11, 2))));
            now = next;
        }

        Assert.Equal(DayOfWeek.Monday, now);
        Assert.Equal(42u, number);
        Assert.Equal(weekly[DayOfWeek.Monday], await WeeklyAsync(scene));
        Assert.Equal(same, await SameAlwaysAsync(scene));

        // From each day to each other once, starting and ending on Monday.
        static IEnumerable<DayOfWeek> EveryPair()
        {
            var left = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, d => new Stack<DayOfWeek>(Enum.GetValues<DayOfWeek>().Where(o => o != d)));
            var (path, walk) = (new List<DayOfWeek>(), new Stack<DayOfWeek>([DayOfWeek.Monday]));
            while (walk.TryPeek(out var at))
            {
                if (left[at].TryPop(out var to)) walk.Push(to);
                else path.Add(walk.Pop());
            }

            path.Reverse();
            return path.Skip(1);
        }
    }

    [Fact]
    public async Task What_is_shown_first_is_what_there_is_afterwards()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await FillAsync(scene);
        foreach (var (then, number) in new[] { (DayOfWeek.Friday, 0u), (DayOfWeek.Saturday, 1u), (DayOfWeek.Thursday, 2u) })
        {
            var preview = await scene.Api.PreviewWeekStartAsync(then.ToProto(), Ct);
            Assert.Equal((number, 3), (preview.Now.Number, preview.Budgets.Count));
            await ChangeAsync(scene, then, number);
            Assert.Contains(preview.Budgets, b => b.Then.HasSafeCents);
            foreach (var budget in preview.Budgets)
            {
                var week = await scene.WeekAsync(budget.BudgetId);
                var spending = week.Envelopes.Where(e => e.Kind == EnvelopeKind.Spending).ToList();
                Assert.Equal((budget.Then.From, budget.Then.To, budget.Then.BudgetCents, budget.Then.SpentCents, budget.Then.LeftCents),
                    (week.From, week.To, spending.Sum(e => e.BudgetCents), spending.Sum(e => e.SpentCents), spending.Sum(e => e.LeftCents)));
                var safe = await scene.Api.GetSafeToSpendAsync(budget.BudgetId, Ct);
                Assert.Equal(safe.Basis == SafeToSpendBasis.NothingSetUp ? null : safe.SafeCents, budget.Then.HasSafeCents ? budget.Then.SafeCents : (long?)null);
            }
        }
    }

    [Fact]
    public async Task An_amount_set_with_other_weeks_is_neither_lost_nor_counted_twice_once_the_day_is_put_back()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (envelope, _) = await scene.EnvelopeAsync(70_00);
        async Task<long> WeekOfAsync(int day) => (await scene.WeekAsync(date: Day(2026, 12, day))).Envelopes.Single().BudgetCents;

        await ChangeAsync(scene, DayOfWeek.Thursday, 0);
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 140_00, FromWeek = Day(2026, 12, 24), WeekNumber = 1 }, Ct);
        Assert.Equal((70_00L, 140_00L), (await WeekOfAsync(17), await WeekOfAsync(24)));

        // Monday's week has three days of the old amount and four of the new one.
        await ChangeAsync(scene, DayOfWeek.Monday, 1);
        Assert.Equal((70_00L, 110_00L, 140_00L), (await WeekOfAsync(14), await WeekOfAsync(21), await WeekOfAsync(28)));

        // Set for the whole of that week: the one that began inside it goes too, and what it was is in the changes.
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 210_00, FromWeek = Day(2026, 12, 21), WeekNumber = 2 }, Ct);
        Assert.Equal((70_00L, 210_00L, 210_00L), (await WeekOfAsync(14), await WeekOfAsync(21), await WeekOfAsync(28)));
        Assert.Contains((await scene.Home.ChangesAsync(envelope.Id)).SelectMany(c => c.Fields), f => f.OldValue == "14000" && f.NewValue == "21000");
    }

    [Fact]
    public async Task What_began_inside_a_week_is_named_before_it_is_replaced_and_in_the_answer()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (envelope, _) = await scene.EnvelopeAsync(100_00);
        using var browser = await BrowserAsync(scene);
        var form = $"/prospera/week/envelopes/{envelope.Id}/amount";
        Assert.DoesNotContain("this also replaces", await browser.ReadPageAsync(form));

        await ChangeAsync(scene, DayOfWeek.Thursday, 0);
        Assert.Empty((await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 150_00, FromWeek = Day(2026, 12, 31), WeekNumber = 1 }, Ct)).Replaced);
        Assert.DoesNotContain("this also replaces", await browser.ReadPageAsync(form));
        await ChangeAsync(scene, DayOfWeek.Monday, 1);

        Assert.Contains("Set for the week of Mon 28 Dec 2026, this also replaces $150.00 from Thu 31 Dec 2026.", await browser.ReadPageAsync(form));
        // Another week leaves it alone.
        Assert.Empty((await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 110_00, FromWeek = Day(2026, 12, 21), WeekNumber = 2 }, Ct)).Replaced);
        var answer = await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 120_00, FromWeek = Day(2026, 12, 28), WeekNumber = 2 }, Ct);
        Assert.Equal([new EnvelopeAmount { FromWeek = Day(2026, 12, 31), WeeklyCents = 150_00 }], answer.Replaced);
        Assert.Equal(120_00, answer.Envelope.Amounts.Single(a => a.FromWeek.Equals(Day(2026, 12, 31))).WeeklyCents);
    }

    [Fact]
    public async Task Every_form_that_names_a_week_says_which_weeks_it_was_drawn_up_with()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var holidays = (await scene.WorkedExampleAsync())[3].Envelope;
        var goal = await scene.Api.CreateGoalAsync(new() { Name = "Big trip", EnvelopeId = holidays.Id, TargetCents = 9_000_00, TargetDate = Day(2027, 6, 30) }, Ct);
        var loose = await scene.Home.AddCategoryAsync();
        foreach (var day in new[] { 5, 12, 19, 26 }) await scene.Home.SpendAsync(scene.Card, Day(2026, 11, day), -50_00, categoryId: loose.Id);
        using var browser = await BrowserAsync(scene);
        await ChangeAsync(scene, DayOfWeek.Sunday, 0);

        var start = "/prospera/settle/start?from=2026-11-08";
        var pages = new Dictionary<string, (string Page, string Action)>
        {
            ["/prospera/week/add"] = ("/prospera/week/add", "/prospera/week/add"),
            ["/prospera/week/setup"] = ("/prospera/week/setup", "/prospera/week/setup"),
            ["/prospera/week/envelopes/{id:guid}/amount"] = ($"/prospera/week/envelopes/{holidays.Id}/amount", $"/prospera/week/envelopes/{holidays.Id}/amount"),
            ["/prospera/week/envelopes/{id:guid}/stop"] = ($"/prospera/week/envelopes/{holidays.Id}/stop", $"/prospera/week/envelopes/{holidays.Id}/stop"),
            ["/prospera/week/settings/{budgetId:guid}/start"] = ($"/prospera/week/settings/{BudgetScene.Joint}/start", $"/prospera/week/settings/{BudgetScene.Joint}/start"),
            ["/prospera/week/starts/change"] = ("/prospera/week/starts?starts=Friday", "/prospera/week/starts/change"),
            ["/prospera/goals/{id:guid}/amount"] = ($"/prospera/goals/{goal.Id}/amount", $"/prospera/goals/{goal.Id}/amount"),
            ["/prospera/settle/on"] = (start, "/prospera/settle/on"),
            ["/prospera/settle/change"] = (start, "/prospera/settle/change"),
        };
        // Every form whose address calls a method that names a week. Turning sharing off names none.
        Assert.Equal(pages.Keys.Append("/prospera/settle/off").Order(StringComparer.Ordinal), FormsThatNameAWeek().Order(StringComparer.Ordinal));
        foreach (var (address, (page, action)) in pages)
        {
            if (address == "/prospera/settle/change")
                await scene.Api.SetSharingAsync(new() { Version = (await scene.Api.GetSharingAsync(Ct)).Version, Choice = new() { On = true, From = Day(2026, 11, 8), WeekNumber = 1 } }, Ct);
            var form = Regex.Match(await browser.ReadPageAsync(page), $"<form[^>]*action=\"{Regex.Escape(action)}(\\?[^\"]*)?\".*?</form>", RegexOptions.Singleline).Value;
            Assert.True(form.Contains("name=\"week_number\" value=\"1\"", StringComparison.Ordinal), $"{address}: {(form.Length == 0 ? "no such form" : "no week_number")}");
        }

        // A goal's is saved after one change, and after it's put back.
        foreach (var (amount, back) in new[] { (300_00L, true), (301_00L, false) })
        {
            using var raised = await browser.SendFormAsync($"/prospera/goals/{goal.Id}/amount", $"/prospera/goals/{goal.Id}/amount", ("weekly_cents", (amount / 100).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.True((int)raised.StatusCode < 400, raised.StatusCode.ToString());
            Assert.Equal(amount, (await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct)).Single(e => e.Id == holidays.Id).WeeklyCents);
            if (!back) break;
            await scene.Api.SetEnvelopeAmountAsync(new() { Id = holidays.Id, WeeklyCents = 100_00, WeekNumber = 1 }, Ct);
            await ChangeAsync(scene, DayOfWeek.Monday, 1);
        }

        static IEnumerable<string> FormsThatNameAWeek()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(root!.FullName, "Foyer.slnx"))) root = root.Parent;
            return Directory.EnumerateFiles(Path.Combine(root.FullName, "src/Modules/Prospera/Web"), "*.cs", SearchOption.AllDirectories)
                .SelectMany(f => File.ReadAllText(f).Split("app.MapForm(").Skip(1))
                .Where(f => Regex.IsMatch(f, @"api\.(SetEnvelopeAmount|CreateEnvelope|ArchiveEnvelope|UpdateBudget|SetSharing|ChangeWeekStart)Async\("))
                .Select(f => Regex.Match(f, "\"([^\"]+)\"").Groups[1].Value);
        }
    }

    [Fact]
    public async Task The_first_and_last_day_of_a_week_and_two_changes_on_one_day()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (_, category) = await scene.EnvelopeAsync(70_00);
        foreach (var day in new[] { 24, 25 }) await scene.Home.SpendAsync(scene.Card, Day(2026, 12, day), -10_00 * (day - 23), categoryId: category.Id);

        // Today, Friday the 25th, is the first day of the week, then the last.
        var first = await ChangeAsync(scene, DayOfWeek.Friday, 0);
        var week = await scene.WeekAsync();
        Assert.Equal((Day(2026, 12, 25), Day(2026, 12, 31), 20_00L), (week.From, week.To, week.Envelopes.Single().SpentCents));
        var second = await ChangeAsync(scene, DayOfWeek.Saturday, first.Number);
        week = await scene.WeekAsync();
        Assert.Equal((Day(2026, 12, 19), Day(2026, 12, 25), 30_00L), (week.From, week.To, week.Envelopes.Single().SpentCents));
        Assert.Equal(2u, second.Number);
        Assert.NotNull(second.ChangeTime);
    }

    [Fact]
    public async Task What_was_drawn_up_with_other_weeks_is_refused_and_says_the_day_there_is_now()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var (envelope, category) = await scene.EnvelopeAsync(70_00);
        await ChangeAsync(scene, DayOfWeek.Sunday, 0);

        var budget = (await scene.Api.ListBudgetsAsync(Ct))[0];
        Assert.Equal((ProtoDay.Sunday, 1u), (budget.WeekStarts, budget.WeekNumber));
        foreach (var call in new Func<Task>[]
                 {
                     () => scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 1, FromWeek = Day(2026, 12, 21) }, Ct),
                     () => scene.Api.ArchiveEnvelopeAsync(new() { Id = envelope.Id, FromWeek = Day(2026, 12, 28), Version = envelope.Version }, Ct),
                     () => scene.Api.UpdateBudgetAsync(new() { Id = budget.Id, StartWeek = Day(2026, 11, 9), Version = budget.Version }, Ct),
                     () => scene.Api.CreateEnvelopeAsync(new() { BudgetId = budget.Id, Name = "Late", Kind = EnvelopeKind.Spending, StartWeek = Day(2026, 12, 21), CategoryIds = { category.Id } }, Ct),
                 })
        {
            Assert.Contains("Sunday", (await Assert.ThrowsAsync<ApiPreconditionException>(call)).Message, StringComparison.Ordinal);
        }

        Assert.Equal(70_00, (await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct)).Single().WeeklyCents);
        // The change itself too, and one to the day it is.
        await Assert.ThrowsAsync<ApiPreconditionException>(() => ChangeAsync(scene, DayOfWeek.Friday, 0));
        await Assert.ThrowsAsync<ApiValidationException>(() => ChangeAsync(scene, DayOfWeek.Sunday, 1));
        await scene.Home.PutRawAsync("/prospera/v1/budget-week", new ChangeWeekStartRequest { Number = 1 }).AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task It_waits_for_nobody_for_long_and_two_at_once_make_one_change()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var both = await Task.WhenAll(new[] { DayOfWeek.Friday, DayOfWeek.Sunday }.Select(async day =>
        {
            try { return (await ChangeAsync(scene, day, 0)).Number; }
            catch (ApiPreconditionException) { return 0u; }
        }));
        Assert.Equal([0u, 1u], both.Order());

        await fixture.WithDatabaseAsync(async db =>
        {
            await using var writing = await db.Database.BeginTransactionAsync(Ct);
            await new Server.Budgets.WeekRule(db).HoldAsync(Ct);
            var busy = await Assert.ThrowsAsync<ApiPreconditionException>(() => ChangeAsync(scene, DayOfWeek.Tuesday, 1));
            Assert.Contains("Try again", busy.Message, StringComparison.Ordinal);
            return 0;
        }, scene.Host);
        Assert.Equal(2u, (await ChangeAsync(scene, DayOfWeek.Tuesday, 1)).Number);
    }

    [Fact]
    public async Task The_page_shows_both_weeks_then_changes_it_and_says_so_in_the_list_of_changes()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        await scene.WorkedExampleAsync();
        using var browser = await BrowserAsync(scene);

        var page = await browser.ReadPageAsync("/prospera/week/starts?starts=Sunday");
        Assert.Contains("Mon 21 Dec to Sun 27 Dec", page);
        Assert.Contains("Sun 20 Dec to Sat 26 Dec", page);
        Assert.Contains("Every balance, on every day.", page);

        using var saved = await browser.SendFormAsync("/prospera/week/starts?starts=Sunday", "/prospera/week/starts/change");
        Assert.True((int)saved.StatusCode < 400, saved.StatusCode.ToString());
        Assert.Contains("20 to 26 Dec", await browser.ReadPageAsync("/prospera/week"));
        Assert.Contains("changed the day budget weeks start on from Monday to Sunday", await browser.ReadPageAsync("/prospera/changes"));
        // Foyer's settings page asks for it, and leads here. Nothing else sets it.
        var settings = JsonNode.Parse(await scene.Home.Client.GetStringAsync("/v1/settings", Ct))!["settings"]!.AsArray();
        var row = settings.Single(r => (string)r!["id"]! == "prospera.week_starts")!.ToJsonString();
        Assert.Contains("Sunday", row, StringComparison.Ordinal);
        Assert.Contains("Weeks start on Sunday", await browser.ReadPageAsync("/prospera/week/settings"));
    }
}
