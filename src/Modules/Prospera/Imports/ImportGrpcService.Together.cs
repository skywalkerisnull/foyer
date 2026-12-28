using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Imports;

// Several drafts at once, and what the bank's own words for categories mean.
public sealed partial class ImportGrpcService
{
    private const int MaxWords = 200;

    /// <summary>A waiting draft and what its file holds; null when it can't be read as it stands.</summary>
    private sealed record Waiting(ImportEntity Import, ParsedFile? File, MatchAccount? Account, string Key);

    public override async Task<GetImportPlanResponse> GetImportPlan(GetImportPlanRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var expiry = ImportDraftCleaner.Expiry(time);
        var drafts = await db.Imports.AsNoTracking().Where(i => i.State == ImportState.Draft && i.CreatedAt > expiry).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).ToListAsync(ct);
        var (accounts, numbers) = (await MatchAccountsAsync(ct), await secrets.NumbersAsync(ct));
        var waiting = new List<Waiting>();
        foreach (var draft in drafts)
        {
            var file = await TryReadAsync(draft, ct);
            // It may be known by now, though it wasn't when it was uploaded.
            var id = draft.AccountId ?? AccountMatcher.Match(About(draft), accounts, numbers).AccountId;
            var key = id is not null ? $"account {id}"
                : draft.FileNumberPrint is { } number ? $"number {number} {draft.FileBsbPrint}"
                : file is { Rows.Count: > 0 } ? $"rows {PrintOf(file)}" : $"draft {draft.Id}";
            waiting.Add(new(draft, file, accounts.FirstOrDefault(a => a.Id == id), key));
        }

        var response = new GetImportPlanResponse();
        var fresh = new List<(string Key, List<ParsedRow> Rows)>();
        foreach (var together in waiting.GroupBy(w => w.Key))
        {
            var (planned, rows) = await PlanTogetherAsync([.. together], numbers, ct);
            response.Accounts.Add(planned);
            fresh.Add((together.Key, rows));
        }

        // Two that don't both say which account they are from may be from one all the same.
        for (var i = 0; i < response.Accounts.Count; i++)
        {
            var one = response.Accounts[i];
            if (one.HasNumber || one.AccountId.Length > 0) continue;
            var mine = Counted(fresh[i].Rows);
            for (var j = 0; j < fresh.Count; j++)
            {
                if (i == j) continue;
                var shared = Counted(fresh[j].Rows).Sum(r => Math.Min(r.Value, mine.GetValueOrDefault(r.Key)));
                if (shared < 2 || shared * 2 <= Math.Min(fresh[i].Rows.Count, fresh[j].Rows.Count)) continue;
                one.MostlyIn = j;
                break;
            }
        }

        response.BankCategories.AddRange(await WordsAsync(fresh.SelectMany(f => f.Rows), ct));
        response.PlanToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(response.ToString())));
        return response;

        static Dictionary<(DateOnly, long, string), int> Counted(List<ParsedRow> rows) =>
            rows.GroupBy(r => (r.Date, r.AmountCents, MatchText.From(r.Description))).ToDictionary(g => g.Key, g => g.Count());
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetBankCategoriesResponse> SetBankCategories(SetBankCategoriesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (request.Choices.Count > MaxWords) throw RpcErrors.Invalid("choices", "That is too many words at once.");
        await current.RequireAsync(ct);
        var wanted = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        foreach (var choice in request.Choices)
        {
            var key = BankWords.Key(BankWords.Read(choice.Name) ?? throw RpcErrors.Invalid("choices", "One of the words is empty or too long."));
            if (key.Length > BankCategoryEntity.NameMax) throw RpcErrors.Invalid("choices", "One of the words is empty or too long.");
            if (BankWords.IsTransfer(key)) throw RpcErrors.Invalid("choices", "Transfers have no category. Prospera finds both sides of them.");
            wanted[key] = choice.CategoryId.Length == 0 ? null : RpcErrors.ParseId("category_id", choice.CategoryId);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var ids = wanted.Values.OfType<Guid>().Distinct().ToList();
        if (await db.Categories.CountAsync(c => ids.Contains(c.Id) && !c.Archived, ct) != ids.Count) throw RpcErrors.Invalid("category_id", "Choose a category that is in use.");
        // In one order, so that two people answering at once wait for each other and neither fails.
        foreach (var (key, category) in wanted.OrderBy(w => w.Key, StringComparer.Ordinal))
        {
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO bank_categories (name, category_id) VALUES ({key}, {category}) ON CONFLICT (name) DO UPDATE SET category_id = excluded.category_id", ct);
        }

        await transaction.CommitAsync(ct);
        return new();
    }

    /// <summary>What a draft's file holds; null when its columns aren't known, or it can't be read by them.</summary>
    private async Task<ParsedFile?> TryReadAsync(ImportEntity draft, CancellationToken ct)
    {
        if (draft.Format == ImportFormat.Csv && draft.Mapping is null) return null;
        try
        {
            return ImportReader.Read(draft.Format, await ContentAsync(draft, ct), ToMapping(draft.Mapping), await theirs.LatestAsync(ct), draft.Section);
        }
        catch (ImportFileException)
        {
            return null;
        }
    }

    /// <summary>
    /// Plans one account's drafts, the earliest first, each against the account and those before it: as confirming them in that order
    /// would, though nothing is saved. Also gives the rows that would be new.
    /// </summary>
    private async Task<(ImportPlanAccount Plan, List<ParsedRow> Rows)> PlanTogetherAsync(IReadOnlyList<Waiting> drafts, IReadOnlyList<AccountNumberEntity> numbers, CancellationToken ct)
    {
        var first = drafts[0];
        var account = first.Account is { } match ? await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == match.Id, ct) : null;
        var plan = new ImportPlanAccount
        {
            AccountId = account?.Id.ToString() ?? "", FileAccount = ToMessage(first.Import, 0).FileAccount, HasNumber = first.Import.FileNumberPrint is not null,
        };
        var rows = new List<ParsedRow>();
        var before = new List<ExistingRow>();
        // The opening it has, or would have once an earlier file has moved it.
        var opening = account is null ? ((DateOnly Date, long Cents)?)null : (account.OpeningDate, account.OpeningBalanceCents);
        var moved = false;
        long? lastSaid = null;
        foreach (var draft in drafts.OrderBy(d => d.File?.Rows.Select(r => (DateOnly?)r.Date).Min() ?? DateOnly.MaxValue)
            .ThenByDescending(d => d.File?.Rows.Select(r => (DateOnly?)r.Date).Max()).ThenBy(d => d.Import.CreatedAt).ThenBy(d => d.Import.Id))
        {
            var message = new ImportPlanFile { Import = ToMessage(draft.Import, 0) };
            plan.Files.Add(message);
            if (draft.File is not { } file || (file.Rows.Count == 0 && file.Problems.Count == 0))
            {
                message.Hold = ImportHold.Columns;
                continue;
            }

            var (existing, isFirst) = account is null ? ([], false) : await ImportReader.ExistingAsync(db, account.Id, file, ct);
            var planned = ImportPlanner.Plan(file.Rows, [.. existing, .. before]);
            var news = planned.Where(p => p.State == RowState.New).ToList();
            message.NewRows = news.Count;
            message.AlreadyHere = planned.Count(p => p.State == RowState.AlreadyImported);
            message.PossibleDuplicates = planned.Count - message.NewRows - message.AlreadyHere;
            message.Problems = file.Problems.Count;
            if (account is not null && !draft.Import.MismatchAccepted
                && AccountMatcher.Mismatch(About(draft.Import), new(account.Id, account.Name, account.LastFour, account.Kind, true), numbers).Length > 0)
            {
                message.Hold = ImportHold.Mismatch;
                continue;
            }

            if (file.Problems.Count > 0 || file.Rows.Count == 0)
            {
                message.Hold = ImportHold.Problems;
                continue;
            }

            var from = file.Rows.Min(r => r.Date);
            var start = opening;
            var moves = false;
            var isBefore = news.Exists(p => opening is { } o && p.Row.Date < o.Date);
            // Nobody has said what the account opened with, and the file does.
            var isUnsaid = opening is null || (isFirst && rows.Count == 0 && opening.Value.Cents == 0);
            if (isBefore || isUnsaid)
            {
                // A new account can also be worked back from the balance the file ends with.
                var implied = file.ImpliedOpeningCents ?? (account is null ? file.ClosingBalanceCents - file.Rows.Sum(r => r.AmountCents) : null);
                if (implied is >= -Fields.MaxCents and <= Fields.MaxCents) (start, moves) = ((from, implied.Value), true);
                else if (isBefore)
                {
                    message.Hold = ImportHold.Opening;
                    continue;
                }
            }

            if (message.PossibleDuplicates > 0)
            {
                long? difference = moves || start is not { } known || file.ClosingBalanceCents is not { } closing ? null
                    : closing - await BalanceAsync(account, known, moved, rows, file.Rows.Max(r => r.Date), ct) - news.Sum(p => p.Row.AmountCents);
                message.Repeats = Settle(difference, planned);
                if (message.Repeats == ImportRepeats.Unspecified)
                {
                    message.Hold = ImportHold.Repeats;
                    continue;
                }

                if (message.Repeats == ImportRepeats.Separate) news = [.. planned.Where(p => p.State != RowState.AlreadyImported)];
            }

            // A new account's opening is worked back over the files before the first that has balances.
            if (moves && account is null) start = (rows.Count == 0 ? from : rows.Min(r => r.Date), start!.Value.Cents - rows.Where(r => r.Date < from).Sum(r => r.AmountCents));
            (opening, moved) = (start, moved || moves);
            rows.AddRange(news.Select(p => p.Row));
            before.AddRange(news.Select(p => new ExistingRow(Guid.CreateVersion7(), p.Row.Date, p.Row.AmountCents, MatchText.From(p.Row.Description), p.Row.BankId, p.Occurrence)));
            message.NewRows = news.Count;
            if (rows.Count > 0 && file.Rows.Max(r => r.Date) >= rows.Max(r => r.Date)) lastSaid = file.ClosingBalanceCents;
        }

        if (rows.Count == 0) return (plan, rows);
        var (earliest, latest) = (rows.Min(r => r.Date), rows.Max(r => r.Date));
        (plan.TransactionCount, plan.From, plan.To) = (rows.Count, earliest.ToProto(), latest.ToProto());
        (plan.MoneyInCents, plan.MoneyOutCents) = (rows.Where(r => r.AmountCents > 0).Sum(r => r.AmountCents), -rows.Where(r => r.AmountCents < 0).Sum(r => r.AmountCents));
        plan.OpeningKnown = opening is not null;
        var at = opening ?? (earliest, 0);
        if (account is null || moved) plan.Opening = new OpeningBalance { Date = at.Item1.ToProto(), BalanceCents = at.Item2 };
        plan.EndingCents = await BalanceAsync(account, at, moved, rows, latest, ct);
        if (lastSaid is { } said && opening is not null) plan.DifferenceCents = said - plan.EndingCents;
        return (plan, rows);
    }

    /// <summary>An account's balance on a day with the opening and the rows it would have by then.</summary>
    private async Task<long> BalanceAsync(AccountEntity? account, (DateOnly Date, long Cents) opening, bool moved, IReadOnlyList<ParsedRow> rows, DateOnly day, CancellationToken ct)
    {
        var added = rows.Where(r => r.Date <= day).Sum(r => r.AmountCents);
        if (account is null) return opening.Cents + added;
        var now = (await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), day, ct)).GetValueOrDefault(account.Id)?.Cents;
        return added + (now is null ? opening.Cents : moved ? opening.Cents + now.Value - account.OpeningBalanceCents : now.Value);
    }

    /// <summary>
    /// What a file's balance says about its possible duplicates: with every one of them it comes out, or without any. Null, or anything else, and
    /// someone has to look. Two that cancel out say nothing either way.
    /// </summary>
    /// <param name="difference">The file's balance less the account's with the new rows only.</param>
    /// <param name="plan">The rows.</param>
    internal static ImportRepeats Settle(long? difference, IReadOnlyList<PlannedRow> plan)
    {
        var similar = plan.Where(p => p.State == RowState.PossibleDuplicate).Sum(p => p.Row.AmountCents);
        return similar == 0 ? ImportRepeats.Unspecified : difference == similar ? ImportRepeats.Separate : difference == 0 ? ImportRepeats.TheSame : ImportRepeats.Unspecified;
    }

    /// <summary>The same for two files with the same rows, whatever they are called.</summary>
    private static string PrintOf(ParsedFile file)
    {
        var text = new StringBuilder();
        foreach (var r in file.Rows.Select(r => (r.Date, r.AmountCents, Text: MatchText.From(r.Description))).OrderBy(r => r.Date).ThenBy(r => r.AmountCents).ThenBy(r => r.Text, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"{r.Date.DayNumber}:{r.AmountCents}:{r.Text}\n");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The words the rows have, the commonest first, with what each means: as someone said, or as it plainly does.</summary>
    private async Task<IReadOnlyList<BankCategory>> WordsAsync(IEnumerable<ParsedRow> rows, CancellationToken ct)
    {
        var found = rows.Where(r => r.BankCategory is not null && !BankWords.IsTransfer(r.BankCategory)).GroupBy(r => BankWords.Key(r.BankCategory!))
            .Select(g => (g.Key, Name: g.First().BankCategory!, Count: g.Count())).OrderByDescending(w => w.Count).ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase).Take(MaxWords).ToList();
        if (found.Count == 0) return [];
        var categories = (await db.Categories.AsNoTracking().Where(c => !c.Archived).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).ConvertAll(c => (c.Id, c.Name));
        var inUse = categories.Select(c => c.Id).ToHashSet();
        var keys = found.ConvertAll(w => w.Key);
        var chosen = await db.BankCategories.AsNoTracking().Where(c => keys.Contains(c.Name)).ToDictionaryAsync(c => c.Name, c => c.CategoryId, ct);
        return found.ConvertAll(w =>
        {
            var message = new BankCategory { Name = w.Name, TransactionCount = w.Count };
            // One that was archived since has to be chosen again.
            if (chosen.TryGetValue(w.Key, out var said) && (said is null || inUse.Contains(said.Value))) (message.CategoryId, message.Answer) = (said?.ToString() ?? "", BankCategoryAnswer.Chosen);
            else if (BankWords.Meaning(w.Name, categories) is { } meant) (message.CategoryId, message.Answer) = (meant.ToString(), BankCategoryAnswer.Offered);
            return message;
        });
    }

    /// <summary>The categories that someone has said the rows' words mean. What is only offered sorts nothing.</summary>
    private async Task<IReadOnlyDictionary<string, Guid>> AnswersAsync(IEnumerable<ParsedRow> rows, CancellationToken ct)
    {
        var keys = rows.Select(r => r.BankCategory).OfType<string>().Where(w => !BankWords.IsTransfer(w)).Select(BankWords.Key).Distinct().ToList();
        if (keys.Count == 0) return new Dictionary<string, Guid>();
        return await db.BankCategories.AsNoTracking().Where(c => keys.Contains(c.Name) && c.CategoryId != null && db.Categories.Any(k => k.Id == c.CategoryId && !k.Archived))
            .ToDictionaryAsync(c => c.Name, c => c.CategoryId!.Value, ct);
    }
}
