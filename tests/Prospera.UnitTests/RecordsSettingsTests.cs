using System.Text;
using Foyer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Forecast;

namespace Prospera.UnitTests;

/// <summary>What the settings of imports, accounts, shares, lists and what is kept do, and that until somebody sets one Prospera does what it always has (ADR-0019).</summary>
public class RecordsSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly Friday = new(2026, 12, 25);

    /// <summary>These are what Prospera had fixed before any of them could be set: one that changes here changes it for a home that never chose.</summary>
    [Theory]
    [InlineData("prospera.duplicate_days", "3")]
    [InlineData("prospera.feeds_at", "06:00")]
    [InlineData("prospera.old_valuation", "90")]
    [InlineData("prospera.price_fresh", "5")]
    [InlineData("prospera.records_quiet", "7")]
    [InlineData("prospera.records_look_back", "91")]
    [InlineData("prospera.records_fewest", "3")]
    [InlineData("prospera.records_unknown", "35")]
    [InlineData("prospera.paid_rate_fits", "10")]
    [InlineData("prospera.worth_range", "1-year")]
    [InlineData("prospera.shares_period", "all")]
    [InlineData("prospera.accounts_by", "kind")]
    [InlineData("prospera.kept_copies_for", "7")]
    [InlineData("prospera.kept_copies", "3")]
    [InlineData("prospera.transactions_shown", "50")]
    [InlineData("prospera.changes_shown", "25")]
    [InlineData("prospera.rules_shown", "25")]
    [InlineData("prospera.import_rows_shown", "100")]
    [InlineData("prospera.transactions_order", "newest")]
    [InlineData("prospera.agreement_lasts", "90")]
    [InlineData("prospera.import_size", "5242880")]
    [InlineData("prospera.import_rows", "20000")]
    [InlineData("prospera.import_accounts", "20")]
    [InlineData("prospera.drafts_kept", "24")]
    [InlineData("prospera.drafts_look", "10")]
    [InlineData("prospera.calls_kept", "90")]
    [InlineData("prospera.sent_forms", "60")]
    [InlineData("prospera.sent_answers", "1000")]
    [InlineData("prospera.sent_answers_for", "12")]
    [InlineData("prospera.exports_at_once", "1")]
    [InlineData("prospera.exports_wait", "30")]
    [InlineData("prospera.own_api_tries", "3")]
    [InlineData("prospera.page_most", "1000")]
    [InlineData("prospera.changes_page", "50")]
    public void Until_somebody_chooses_it_is_as_it_always_was(string id, string usual) => Assert.Equal(usual, ProsperaSettings.All.Single(s => s.Id == id).Usual);

    [Fact, Setting("prospera.old_valuation")]
    public async Task A_value_is_old_after_as_many_days_as_the_home_says()
    {
        Assert.Equal((false, true), (AccountText.IsOld(Friday.AddDays(-90), Friday, 90), AccountText.IsOld(Friday.AddDays(-91), Friday, 90)));
        var run = new RunForecastResponse { Start = Friday.ToProto(), Accounts = { new ForecastAccount { Id = "1", Name = "House", ValuedOn = Friday.AddDays(-60).ToProto() } } };
        Dictionary<string, object?> with = new() { ["Ask"] = new ForecastAsk(5, ""), ["Run"] = run };

        Assert.DoesNotContain("House was last valued on", await Rendering.RenderAsync<WorthALook>(with), StringComparison.Ordinal);
        Assert.Contains("House was last valued on", await Rendering.RenderAsync<WorthALook>(with, new Chosen().With(ProsperaSettings.OldValuation, 30)), StringComparison.Ordinal);
    }

    [Fact, Setting("prospera.price_fresh")]
    public void A_price_is_old_after_as_many_days_as_the_home_says()
    {
        var security = new Security { LastPrice = new() { Date = Friday.AddDays(-5).ToProto(), PriceMicros = 98_765_000 } };
        Assert.StartsWith("Last: ", ShareText.LastPrice(security, Friday, ProsperaSettings.PriceFresh.Usually()), StringComparison.Ordinal);
        Assert.StartsWith("Old: ", ShareText.LastPrice(security, Friday, 4), StringComparison.Ordinal);
    }

    [Fact, Setting("prospera.worth_range")]
    public void Net_worth_opens_on_the_chosen_period_unless_the_address_says()
    {
        var opensOn = new Chosen().With(ProsperaSettings.WorthRange, "5-years").Get(ProsperaSettings.WorthRange, Asking());
        Assert.Equal((HistoryRange.FiveYears, HistoryRange.OneYear, HistoryRange.FiveYears), (WorthPeriods.Of(null, opensOn), WorthPeriods.Of("1-year", opensOn), WorthPeriods.Of("nonsense", opensOn)));
    }

    [Fact, Setting("prospera.shares_period")]
    public void Shares_open_on_the_chosen_period_and_links_say_another()
    {
        var opensOn = ShareText.OpensOn(new Chosen().With(ProsperaSettings.SharesPeriod, ShareText.Periods.Single(p => p.Period == HoldingPeriod.OneYear).Slug), Asking());

        Assert.Equal((HoldingPeriod.OneYear, HoldingPeriod.All), (ShareText.PeriodOf(null, opensOn), ShareText.PeriodOf("all", opensOn)));
        Assert.Equal(("/x", "/x?period=all", "/x"), (ShareText.WithPeriod("/x", HoldingPeriod.OneYear, opensOn), ShareText.WithPeriod("/x", HoldingPeriod.All, opensOn), ShareText.WithPeriod("/x", null, opensOn)));
        // As it always was: a bare address is all of it.
        Assert.Equal("/x", ShareText.WithPeriod("/x", HoldingPeriod.All, ShareText.OpensOn(new Chosen(), Asking())));
    }

    [Fact, Setting("prospera.accounts_by")]
    public void Accounts_are_grouped_as_the_address_says_then_the_screen_then_the_home()
    {
        var home = new Chosen().With(ProsperaSettings.AccountsBy, "bank");

        Assert.Equal(AccountGrouping.Bank, AccountsAddress.Of(Asking(), home).By);
        Assert.Equal(AccountGrouping.Kind, AccountsAddress.Of(Asking(cookie: "prospera.accounts-by=kind"), home).By);
        Assert.Equal(AccountGrouping.Goals, AccountsAddress.Of(Asking("?by=goals", "prospera.accounts-by=kind"), home).By);
        // The cookie that screens have from before, and one that says nothing known.
        Assert.Equal(AccountGrouping.Owe, AccountsAddress.Of(Asking(cookie: "prospera.accounts-by=owe"), new Chosen()).By);
        Assert.Equal(AccountGrouping.Kind, AccountsAddress.Of(Asking(cookie: "prospera.accounts-by=nonsense"), new Chosen()).By);

        // Choosing what it would be anyway leaves nothing behind; anything else is kept, Kind too where the home has another.
        Assert.Contains("prospera.accounts-by=;", Saved(home, AccountGrouping.Bank), StringComparison.Ordinal);
        Assert.Contains("prospera.accounts-by=kind;", Saved(home, AccountGrouping.Kind), StringComparison.Ordinal);
        Assert.Contains("prospera.accounts-by=;", Saved(new Chosen(), AccountGrouping.Kind), StringComparison.Ordinal);

        static string Saved(Chosen settings, AccountGrouping by)
        {
            var context = Asking(cookie: "prospera.accounts-by=type");
            AccountsAddress.Save(context, settings, by);
            return context.Response.Headers.SetCookie.ToString();
        }
    }

    [Fact, Setting("prospera.transactions_shown")]
    public void As_many_transactions_show_as_the_person_chose()
    {
        var shown = new Chosen().With(ProsperaSettings.TransactionsShown, 200).Get(ProsperaSettings.TransactionsShown, Asking());

        Assert.Equal((200, 200, 300), (new TransactionFilter().Rows(shown), new TransactionFilter { Show = 50 }.Rows(shown), new TransactionFilter { Show = 900 }.Rows(shown)));
        Assert.Equal((50, 100), (new TransactionFilter().Rows(50), new TransactionFilter { Show = 100 }.Rows(50)));
    }

    [Fact, Setting("prospera.import_size"), Setting("prospera.import_rows"), Setting("prospera.import_accounts")]
    public void A_bank_file_may_be_as_large_as_is_set_and_the_page_says_so()
    {
        var settings = new Chosen().With(ProsperaSettings.ImportSize, 2 << 20).With(ProsperaSettings.ImportRows, 1_000).With(ProsperaSettings.ImportAccounts, 5);
        var limits = ImportLimits.Of(settings);

        Assert.Equal(("2 MB", "1,000", "The file is larger than 2 MB."), (limits.Size, limits.RowsText, limits.TooLarge));
        Assert.Throws<ImportFileException>(() => ImportText.Decode(new byte[(2 << 20) + 1], limits));
        Assert.Equal(1_000, QifParser.ParseAll(Qif(1, 1_000), limits)[0].Rows.Count);
        Assert.Contains("1,000", Assert.Throws<ImportFileException>(() => QifParser.ParseAll(Qif(1, 1_001), limits)).Message, StringComparison.Ordinal);
        Assert.Equal(5, QifParser.ParseAll(Qif(5, 1), limits).Count);
        Assert.Throws<ImportFileException>(() => QifParser.ParseAll(Qif(6, 1), limits));

        Assert.Equal("That is more than 40 MB. A file can be up to 2 MB, and all of them together 40 MB.", ImportForms.AllTooLarge(limits));

        static byte[] Qif(int accounts, int rows) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(1, accounts).Select(a =>
            $"!Account\nNSavings {a}\nTBank\n^\n!Type:Bank\n" + string.Concat(Enumerable.Repeat("D25/12/2026\nT-1.00\nPShop\n^\n", rows)))));
    }

    /// <summary>Whatever is chosen, a call has room for the file as base64, and the web server for the call.</summary>
    [Fact]
    public void A_call_always_has_room_for_the_largest_file()
    {
        foreach (var bytes in new[] { ProsperaSettings.ImportSize.Least, ProsperaSettings.ImportSize.Usually(), ProsperaSettings.ImportSize.Most })
        {
            var limits = ImportLimits.Widest with { Bytes = bytes };
            Assert.InRange(limits.CallBytes, (bytes + 2) / 3 * 4 + (64 << 10), 30_000_000);
        }

        Assert.Equal(8 << 20, ImportLimits.Of(new Chosen()).CallBytes);
    }

    [Fact, Setting("prospera.drafts_kept")]
    public void An_uploaded_file_is_kept_as_long_as_is_set_and_the_words_say_so()
    {
        var clock = new Clock();
        Assert.Equal(clock.Now.AddHours(-24), ImportDraftCleaner.Expiry(clock, new Chosen()));
        Assert.Equal(clock.Now.AddHours(-36), ImportDraftCleaner.Expiry(clock, new Chosen().With(ProsperaSettings.DraftsKept, 36)));
        Assert.Equal(["an hour", "a day", "36 hours", "2 days", "3 days"], new[] { 1, 24, 36, 48, 72 }.Select(ImportWords.Kept));
    }

    [Fact, Setting("prospera.drafts_look")]
    public async Task Uploaded_files_are_looked_through_as_often_as_is_set()
    {
        var clock = new Clock();
        await using var nothing = new ServiceCollection().BuildServiceProvider();
        // With no database each round fails, which stops nothing.
        using var cleaner = new ImportDraftCleaner(nothing, clock, new Chosen().With(ProsperaSettings.DraftsLook, 3), NullLogger<ImportDraftCleaner>.Instance);

        await cleaner.StartAsync(Ct);
        Assert.Equal(TimeSpan.FromMinutes(3), await clock.Waited.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await cleaner.StopAsync(Ct);
    }

    [Fact, Setting("prospera.sent_answers"), Setting("prospera.sent_answers_for")]
    public void As_many_answers_are_remembered_for_as_long_as_is_set()
    {
        var clock = new Clock();
        using var answers = new SentAnswers(new Chosen().With(ProsperaSettings.SentAnswers, 100).With(ProsperaSettings.SentAnswersFor, 2), clock);
        var forms = Enumerable.Range(0, 150).Select(_ => (Guid.NewGuid(), Guid.NewGuid())).ToList();
        foreach (var form in forms) answers.Keep(form, new("/there"));

        Assert.Equal(100, forms.Count(f => answers.Find(f) is not null));
        Assert.NotNull(answers.Find(forms[^1]));
        clock.Now = clock.Now.AddHours(2);
        Assert.Null(answers.Find(forms[^1]));
    }

    private static DefaultHttpContext Asking(string query = "", string? cookie = null)
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new(query);
        if (cookie is not null) context.Request.Headers.Cookie = cookie;
        return context;
    }

    /// <summary>A clock that stands still, and says how long it was asked to wait.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 2, 0, 0, TimeSpan.Zero);
        public TaskCompletionSource<TimeSpan> Waited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime > TimeSpan.Zero) Waited.TrySetResult(dueTime);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }
}
