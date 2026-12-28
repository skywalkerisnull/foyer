using Prospera.Contracts.V1;

namespace Prospera.Server.Imports;

/// <summary>What is wrong with the answers for a plan's accounts, found before anything is added.</summary>
internal static class ImportAnswers
{
    /// <summary>Whether someone has to say which account this is: it isn't known, and something of it can be saved.</summary>
    public static bool IsAsked(ImportPlanAccount account) => account.AccountId.Length == 0 && account.TransactionCount > 0;

    /// <summary>What a plan's account is called by: the first of its drafts.</summary>
    public static string Key(ImportPlanAccount account) => account.Files[0].Import.Id;

    /// <summary>The first thing wrong with each answer, by its field.</summary>
    /// <param name="asked">The accounts somebody has to say.</param>
    /// <param name="answers">What was answered.</param>
    /// <param name="accounts">The household's.</param>
    /// <param name="mismatch">How a draft disagrees with an account; empty when it doesn't.</param>
    /// <param name="differ">Whether two drafts give full numbers that can't be one account's.</param>
    public static IReadOnlyDictionary<string, string> Check(
        IReadOnlyList<ImportPlanAccount> asked, IReadOnlyList<ImportAccountAnswer> answers, IReadOnlyList<MatchAccount> accounts, Func<Guid, MatchAccount, string> mismatch,
        Func<Guid, Guid, bool> differ)
    {
        var errors = new Dictionary<string, string>();
        var byKey = answers.GroupBy(a => a.ImportId).ToDictionary(g => g.Key, g => g.First());
        if (byKey.Count != answers.Count || asked.Any(a => !byKey.ContainsKey(Key(a))) || answers.Any(a => asked.All(k => Key(k) != a.ImportId)))
        {
            errors["answers"] = "Say once which account each of the files is for.";
            return errors;
        }

        foreach (var (at, answer) in answers.Index())
        {
            switch (answer.AnswerCase)
            {
                case ImportAccountAnswer.AnswerOneofCase.NewAccount:
                    if (answer.NewAccount.Owners.Count == 0) errors[$"answers[{at}].owners"] = "Say whose this account is.";
                    if (!asked.Single(a => Key(a) == answer.ImportId).OpeningKnown && !answer.NewAccount.HasLatestBalanceCents) errors[$"answers[{at}].latest_balance_cents"] = "Enter the latest balance: its files give none.";
                    break;
                case ImportAccountAnswer.AnswerOneofCase.SameAs:
                    if (answer.SameAs == answer.ImportId || !byKey.TryGetValue(answer.SameAs, out var other)
                        || other.AnswerCase is not (ImportAccountAnswer.AnswerOneofCase.NewAccount or ImportAccountAnswer.AnswerOneofCase.AccountId))
                    {
                        errors[$"answers[{at}].account_id"] = "Choose one that is itself a new account, or one of yours.";
                    }
                    else if (Of(answer.ImportId).Any(one => Of(answer.SameAs).Any(two => differ(one, two))))
                    {
                        errors[$"answers[{at}].account_id"] = "Their account numbers aren't the same.";
                    }

                    break;
                case ImportAccountAnswer.AnswerOneofCase.AccountId:
                    if (accounts.FirstOrDefault(a => a.Id.ToString() == answer.AccountId) is not { CanImport: true } chosen) errors[$"answers[{at}].account_id"] = "Choose an open account whose balance comes from transactions.";
                    else if (Files(answer).Select(f => mismatch(Guid.Parse(f.Import.Id), chosen)).FirstOrDefault(m => m.Length > 0) is not null)
                    {
                        errors[$"answers[{at}].account_id"] = "The file's account number isn't this account's. If it is the right one all the same, choose it on the file's own page.";
                    }

                    break;
                default:
                    errors[$"answers[{at}].account_id"] = "Say which account this is.";
                    break;
            }
        }

        return errors;

        IEnumerable<Guid> Of(string key) => asked.Single(a => Key(a) == key).Files.Select(f => Guid.Parse(f.Import.Id));

        IEnumerable<ImportPlanFile> Files(ImportAccountAnswer answer) =>
            asked.Where(a => Key(a) == answer.ImportId || answers.Any(o => o.ImportId == Key(a) && o.SameAs == answer.ImportId)).SelectMany(a => a.Files);
    }
}
