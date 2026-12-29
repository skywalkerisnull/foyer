using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Foyer;
using Google.Protobuf;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Pages;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.UnitTests;

/// <summary>Where a person says whether a payment will happen again. The pages are drawn whole, from an API that is only what it answers. With PROSPERA_LOOK naming a folder, each is left there to look at.</summary>
public sealed class AnswerPagesTests
{
    private static readonly string Everyday = Guid.NewGuid().ToString(), Savings = Guid.NewGuid().ToString(), Alex = PageDrawing.Person, Fuel = Guid.NewGuid().ToString();
    private static readonly Transaction Service = new()
    {
        Id = Guid.NewGuid().ToString(), AccountId = Everyday, Date = Day(2026, 12, 1), AmountCents = -900_00, Description = "Any Motors", CategoryId = Fuel, Version = 5, Imported = true,
    };

    private static Google.Type.Date Day(int year, int month, int day) => new() { Year = year, Month = month, Day = day };

    internal static async Task<string> DrawAsync<T>(string path, string look, RunForecastResponse? run = null, Transaction? row = null, PaymentAnswer? answer = null, bool mayChange = true, bool isClosed = false,
        Dictionary<string, IMessage>? also = null, string cookie = "") where T : IComponent
    {
        var closed = isClosed ? Day(2026, 12, 20) : null;
        Dictionary<string, IMessage> known = new()
        {
            ["accounts"] = new ListAccountsResponse { Accounts = { new Account { Id = Everyday, Name = "Everyday", Kind = AccountKind.Transaction, ClosedOn = closed }, new Account { Id = Savings, Name = "Rainy day", Kind = AccountKind.Savings } } },
            ["people"] = new ListPeopleResponse { People = { new Person { Id = Alex, DisplayName = "Alex" } } },
            ["categories"] = new ListCategoriesResponse { Categories = { new Category { Id = Fuel, Name = "Car", Kind = CategoryKind.Spending } } },
            ["budgets"] = new ListBudgetsResponse(),
            ["changes"] = new ListChangesResponse(),
            ["forecast:run"] = run ?? new(),
            ["forecast/taxTables"] = new ListTaxTablesResponse(),
            [$"transactions/{row?.Id}"] = row ?? new(),
            [$"transactions/{row?.Id}/answer"] = answer ?? new() { Kind = PaymentAnswerKind.None },
        };
        foreach (var (name, message) in also ?? []) known[name] = message;
        return await PageDrawing.DrawAsync<T>(path, look, known, row is null ? null : new() { ["Id"] = Guid.Parse(row.Id) }, mayChange: mayChange, cookie: cookie);
    }

    [Fact]
    public async Task Each_that_was_left_out_can_be_said_to_happen_again()
    {
        var (car, moved) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        var run = new RunForecastResponse
        {
            Gaps =
            {
                new ForecastGap
                {
                    Kind = ForecastGapKind.OneOffSpendingLeftOut, Name = "Joint", AccountId = Everyday, Message = "2 payments, $24,900.00 in all, aren't repeated in the forecast. If one will come again, add it as a bill.",
                    OneOffs = { new ForecastOneOff { Date = Day(2026, 11, 3), Cents = 24_000_00, TransactionId = car }, new ForecastOneOff { Date = Day(2026, 12, 1), Cents = 900_00, Category = "Car", Unusual = true, TransactionId = Service.Id } },
                },
                new ForecastGap
                {
                    Kind = ForecastGapKind.OneOffTransferLeftOut, Name = "Rainy day", AccountId = Savings, Message = "$8,000.00 moved from Everyday to Rainy day, and nothing like it ever did before. The forecast doesn't repeat it.",
                    OneOffs = { new ForecastOneOff { Date = Day(2026, 11, 28), Cents = 8_000_00, TransactionId = moved } },
                },
            },
            Answered =
            {
                new ForecastAnswered { TransactionId = Guid.NewGuid().ToString(), Date = Day(2026, 10, 20), Cents = 1_300_00, Category = "Holidays", Kind = PaymentAnswerKind.OneOff, Version = 11 },
                new ForecastAnswered { TransactionId = moved, Date = Day(2026, 11, 9), Cents = 2_600_00, FromAccountId = Savings, ToAccountId = Everyday, Kind = PaymentAnswerKind.Again, Version = 12, WeeklyCents = 50_00, OtherAnswered = true },
            },
        };

        var html = await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details", run);

        foreach (var id in new[] { car, Service.Id, moved }) Assert.Contains($"action=\"/prospera/forecast/details/{id}/again\"", html);
        Assert.Contains("aria-label=\"Will happen again: $900.00 on 1 December 2026\"", html);
        Assert.DoesNotContain("aria-label=\"One-off", html);
        Assert.Matches("(?s)What was said.*?\\$1,300\\.00 on 20 October 2026, Holidays.*?One-off, so it isn't repeated.*?>Undo<.*?Rainy day to Everyday.*?Will happen again: \\$50 a week.*?value=\"12\".*?>Undo<", html);

        Assert.Contains("Taken back. The other side's answer now holds.", html);
        Assert.Contains("\"Taken back\"", html);

        // Someone who only looks has the words and no button.
        html = await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details-looking", run, mayChange: false);
        Assert.Contains("What was said", html);
        Assert.DoesNotContain("<form", html);
    }

    /// <summary>The records are too short to tell of a pay, which is the first thing to put right and so stands above the list, of a car and of a transfer. Each has both answers, and is told from the others by its date.</summary>
    [Fact]
    public async Task What_nobody_can_tell_yet_has_both_answers()
    {
        var (pay, moved) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        var run = new RunForecastResponse
        {
            Gaps =
            {
                new ForecastGap { Kind = ForecastGapKind.IncomeFromHistory, Name = "Alex", AccountId = Everyday, Message = "Income is the average.", Unsure = { new ForecastOneOff { Date = Day(2026, 11, 3), Cents = 9_000_00, TransactionId = pay } } },
                new ForecastGap { Kind = ForecastGapKind.SpendingFromHistory, Name = "Alex", AccountId = Everyday, Message = "Spending is the average.", Unsure = { new ForecastOneOff { Date = Day(2026, 12, 1), Cents = 900_00, Category = "Car", TransactionId = Service.Id } } },
                new ForecastGap { Kind = ForecastGapKind.TransfersFromHistory, Name = "Rainy day", AccountId = Savings, Message = "Transfers are the average.", Unsure = { new ForecastOneOff { Date = Day(2026, 11, 28), Cents = 8_000_00, TransactionId = moved } } },
            },
        };

        var html = await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details-unsure", run);

        foreach (var (id, which) in new[] { (pay, "$9,000.00 on 3 November 2026"), (Service.Id, "$900.00 on 1 December 2026"), (moved, "$8,000.00 on 28 November 2026") })
        {
            Assert.Single(Regex.Matches(html, $"action=\"/prospera/forecast/details/{id}/one-off\""));
            Assert.Single(Regex.Matches(html, $"action=\"/prospera/forecast/details/{id}/again\""));
            Assert.Contains($"aria-label=\"One-off: {which}\"", html);
            Assert.Contains($"aria-label=\"Will happen again: {which}\"", html);
        }

        Assert.Contains("$900.00 on 1 December 2026, Car: taken to go on", html);
        Assert.DoesNotContain("<form", await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details-unsure-looking", run, mayChange: false));
    }

    /// <summary>A payment that is split over two categories is left out in both, and the answer is about all of it.</summary>
    [Fact]
    public async Task A_split_payment_has_one_button()
    {
        var split = Guid.NewGuid().ToString();
        ForecastOneOff Part(string category, long cents) => new() { Date = Day(2026, 12, 1), Cents = cents, Category = category, Unusual = true, TransactionId = split };
        var run = new RunForecastResponse
        {
            Gaps =
            {
                new ForecastGap { Kind = ForecastGapKind.OneOffSpendingLeftOut, Name = "Joint", OneOffs = { Part("Car", 900_00), Part("Holidays", 900_00) } },
                new ForecastGap { Kind = ForecastGapKind.OneOffSpendingLeftOut, Name = "Alex", OneOffs = { Part("Car", 900_00) } },
            },
        };

        var html = await DrawAsync<ForecastDetails>("/prospera/forecast/details", "details-split", run);

        Assert.Equal(2, html.Split($"action=\"/prospera/forecast/details/{split}/again\"").Length);
        Assert.Equal(3, html.Split("Part of a payment that is above.").Length);
    }

    [Fact]
    public async Task A_transactions_panel_has_both_words_and_then_the_answer()
    {
        var path = $"/prospera/transactions/{Service.Id}";
        var html = await DrawAsync<TransactionDetails>(path, "transaction", row: Service);
        Assert.Matches($"(?s)In the forecast.*?action=\"{path}/answer/one-off\".*?>One-off<.*?action=\"{path}/answer/again\".*?>Will happen again<", html);

        html = await DrawAsync<TransactionDetails>(path, "transaction-answered", row: Service, answer: new() { Kind = PaymentAnswerKind.Again, Version = 77 });
        Assert.Matches($"(?s)In the forecast.*?<span>Will happen again</span>.*?action=\"{path}/answer/undo\".*?name=\"version\" value=\"77\".*?>Undo<", html);
        Assert.DoesNotContain(">One-off<", html);

        // A coffee needs no answer, and one on a closed account can have none.
        Assert.DoesNotContain("In the forecast", await DrawAsync<TransactionDetails>(path, "transaction-small", row: new(Service) { AmountCents = -4_50 }));
        Assert.DoesNotContain("In the forecast", await DrawAsync<TransactionDetails>(path, "transaction-closed", row: Service, isClosed: true));
        // One that was given is said there, without a way to change it. A transfer from there to an open account can be answered.
        html = await DrawAsync<TransactionDetails>(path, "transaction-closed-answered", row: Service, answer: new() { Kind = PaymentAnswerKind.OneOff, Version = 7 }, isClosed: true);
        Assert.Contains("<span>One-off</span>", html);
        Assert.DoesNotContain(">Undo<", html);
        Assert.Contains(">Will happen again<", await DrawAsync<TransactionDetails>(path, "transfer-closed", row: new(Service) { CategoryId = "", TransferAccountId = Savings, TransferTransactionId = Guid.NewGuid().ToString() }, isClosed: true));
    }

    /// <summary>The band, its words and its columns are there for whoever wants them, and the line always is. What is said of too few records is only said of that.</summary>
    [Fact]
    public async Task Money_at_hand_has_its_likely_range()
    {
        var html = await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand", Ahead(likely: true));

        Assert.Contains("In 12 months, likely $40,000 to $64,000: about eight times in ten, going by your own past.", html);
        Assert.Equal(2, html.Split("class=\"likely\"").Length - 1);
        Assert.Equal(2, html.Split("class=\"likely-edge\"").Length - 1);
        Assert.Contains("Dec 2027: Money at hand $52,000; Likely $40,000 to $64,000", html);
        Assert.Contains("Likely, low", html);
        Assert.Matches("(?s)action=\"/prospera/forecast/range\".*?value=\"0\" aria-pressed=\"true\".*?Show the likely range", html);

        html = await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-off", Ahead(likely: true), cookie: "prospera.likely-range=0");
        Assert.Contains("Dec 2027: Money at hand $52,000<", html);
        Assert.DoesNotContain("likely $", html);
        Assert.DoesNotContain("Likely,", html);
        Assert.DoesNotContain("class=\"likely\"", html);
        Assert.Matches("(?s)value=\"1\" aria-pressed=\"false\"[^>]*>Show the likely range", html);

        const string Later = "The likely range comes after a year and a half of records.";
        Assert.DoesNotContain(Later, html);
        html = await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-short", Ahead(likely: false, waits: LikelyRangeWait.LongerRecords));
        Assert.Contains(Later, html);
        Assert.DoesNotContain("Show the likely range", html);
        foreach (var (waits, whose, words) in new (LikelyRangeWait, string[], string)[]
        {
            (LikelyRangeWait.LongerRecords, ["Alex"], "The likely range comes once the records of Alex's budget go back a year and a half."),
            (LikelyRangeWait.LongerRecords, ["Joint", "Sam"], "The likely range comes once the records of the joint budget and Sam's budget go back a year and a half."),
            (LikelyRangeWait.NewerRecords, [], "Import a newer file to see the likely range."),
            (LikelyRangeWait.NewerRecords, ["Card"], "Import a newer file for Card to see the likely range, or close it if you don't use it any more."),
            (LikelyRangeWait.NewerRecords, ["Card", "Visa", "Store card"], "Import newer files for Card, Visa and 1 more to see the likely range, or close those you don't use any more."),
            (LikelyRangeWait.FirstRecords, ["Sam"], "There is no likely range while Sam's budget has envelopes and no transactions."),
        })
            Assert.Contains(words, await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-waits", Ahead(likely: false, waits: waits, waitsFor: whose)));
        Assert.DoesNotContain(Later, await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-none", Ahead(likely: false)));
        Assert.DoesNotContain("Money at hand", await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-person", Ahead(likely: false, isPerson: true)));

        // It says what it takes for granted.
        const string Tail = ": about eight times in ten, going by your own past. ";
        var (card, visa, store, old) = (Unused("Card", 14), Unused("Visa", 14), Unused("Store card", 2), Unused("Old card", 20));
        foreach (var (accounts, words) in new (LikelyRangeCondition[], string)[]
        {
            ([card], $", if Card is no longer used{Tail}Its records end on 14 September. Import a newer file, or close it."),
            ([card, visa], $", if Card and Visa are no longer used{Tail}Their records end on 14 September. Import newer files, or close them."),
            ([card, visa, store, old], $", if Card, Visa and 2 more are no longer used{Tail}Their records end between 2 September and 20 September. Import newer files, or close them."),
            ([Replaced(card)], $", if Card has been replaced{Tail}Its records end on 14 September."),
            ([Replaced(card), Replaced(visa)], $", if Card and Visa have been replaced{Tail}"),
            ([card, Replaced(store)], $", if Card is no longer used and Store card has been replaced{Tail}"),
        })
            Assert.Contains($"In 12 months, likely $40,000 to $64,000{words}", await DrawAsync<ForecastPage>("/prospera/forecast", "at-hand-if", Ahead(likely: true, only: accounts)));

        static LikelyRangeCondition Unused(string name, int day) => new() { AccountId = $"{Guid.NewGuid()}", AccountName = name, LatestTransaction = Day(2026, 9, day) };

        static LikelyRangeCondition Replaced(LikelyRangeCondition one) => new(one) { IsReplaced = true };

        static RunForecastResponse Ahead(bool likely, LikelyRangeWait waits = LikelyRangeWait.Unspecified, string[]? waitsFor = null, bool isPerson = false, LikelyRangeCondition[]? only = null)
        {
            var run = new RunForecastResponse
            {
                Start = Day(2026, 12, 29), End = Day(2027, 12, 31), LowestCashCents = 52_000_00, LowestCashOn = Day(2027, 12, 31), LikelyWaits = waits, LikelyWaitsFor = { waitsFor ?? [] }, LikelyIf = { only ?? [] }, Assumptions = new() { Years = 1 },
                Accounts = { new ForecastAccount { Id = Everyday, Name = "Everyday", Kind = AccountKind.Transaction }, new ForecastAccount { Id = Savings, Name = "Rainy day", Kind = AccountKind.Savings } },
            };
            for (var month = -1; month <= 12; month++)
            {
                var on = month < 0 ? new DateOnly(2026, 12, 29) : new DateOnly(2027, 1, 1).AddMonths(month).AddDays(-1);
                var (cents, half) = (60_000_00 - (Math.Max(month, 0) * 666_67) + (month == 12 ? 4 : 0), Math.Max(month, 0) * 1_000_00);
                run.Points.Add(new ForecastPoint { Date = Day(on.Year, on.Month, on.Day), BalancesCents = { 10_000_00, cents - 10_000_00 }, NetWorthCents = cents, AssetsCents = cents, MoneyInCents = 9_000_00, MoneyOutCents = 9_666_67 });
                var one = new ForecastAtHand { Date = Day(on.Year, on.Month, on.Day), Cents = cents };
                if (likely) (one.LowCents, one.HighCents) = (cents - half, cents + half);
                if (!isPerson) run.AtHand.Add(one);
            }

            return run;
        }
    }
}
