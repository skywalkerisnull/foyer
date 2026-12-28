using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Holdings.Reports;

namespace Prospera.Server.Web;

/// <summary>The pages of a broker's report of shares: their addresses, words and forms.</summary>
internal static class ShareReportForms
{
    /// <summary>What a word under Movement Type is told to be, when it is to be left out.</summary>
    public const string LeaveOut = "leave-out";
    private const string Draft = "/prospera/import/shares/{id:guid}";

    public static string Address(string id) => $"/prospera/import/shares/{id}";

    /// <summary>What a word can mean, for a list to choose from.</summary>
    public static string Meaning(HoldingEntryKind kind) => kind switch
    {
        HoldingEntryKind.Buy => "A buy",
        HoldingEntryKind.Sell => "A sale",
        HoldingEntryKind.Reinvested => "A dividend taken as shares",
        HoldingEntryKind.TransferIn => "Units that came in another way",
        HoldingEntryKind.TransferOut => "Units that left another way",
        _ => "Leave it out",
    };

    /// <summary>"4 buys, sales and other entries and 3 prices".</summary>
    public static string Brought(int entries, int prices) => (entries, prices) switch
    {
        (0, 0) => "Nothing",
        (_, 0) => ImportWords.Count(entries, "entry", "entries"),
        (0, _) => ImportWords.Count(prices, "price"),
        _ => $"{ImportWords.Count(entries, "entry", "entries")} and {ImportWords.Count(prices, "price")}",
    };

    /// <summary>Reads an uploaded report as a draft.</summary>
    public static async Task<ShareReport> StartAsync(IFormFile file, ProsperaApiClient api, CancellationToken ct)
    {
        if (file.Length > ReportFile.MostBytes) throw new ApiValidationException("That wasn't saved.", new Dictionary<string, string> { ["content"] = "The file is larger than 8 MB. Export a shorter period." });
        await using var stream = file.OpenReadStream();
        return await api.StartShareReportAsync(new() { FileName = file.FileName, Content = await Google.Protobuf.ByteString.FromStreamAsync(stream, ct) }, ct);
    }

    /// <summary>Whether an uploaded file is an old Excel file, by how it starts.</summary>
    public static async Task<bool> IsReportAsync(IFormFile file, CancellationToken ct)
    {
        var start = new byte[8];
        await using var stream = file.OpenReadStream();
        return await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct) == start.Length && ReportFile.IsOldExcel(start);
    }

    public static void MapShareReportForms(this IEndpointRouteBuilder app)
    {
        app.MapForm(Draft + "/account", Draft, async (Guid id, [FromForm] uint version, [FromForm(Name = "account_id")] string? accountId, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SetShareReportAccountAsync(new() { Id = id.ToString(), Version = version, AccountId = accountId ?? "" }, ct);
            return Results.Redirect(Address(id.ToString()));
        });

        app.MapForm(Draft + "/new-account", Draft, async (Guid id, [FromForm(Name = "draft_version")] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var request = ShareForms.NewAccount(form);
            // Before the account is made, not after.
            if ((await api.GetShareReportAsync(id.ToString(), ct)).Report is not { State: ImportState.Draft } draft || draft.Version != version) throw new ApiStaleException("The draft changed.");
            var account = await api.CreateAccountAsync(request, ct);
            await api.SetShareReportAccountAsync(new() { Id = id.ToString(), Version = version, AccountId = account.Id }, ct);
            return Results.Redirect(Address(id.ToString()));
        });

        app.MapForm(Draft + "/words", Draft, async (Guid id, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var request = new SetMovementWordsRequest { Id = id.ToString(), Version = version };
            // The API names a wrong one by its place among those sent, so all of them must be said.
            var errors = new Dictionary<string, string>();
            for (var i = 0; form.TryGetValue($"answers[{i}].word", out var word); i++)
            {
                var said = form[$"answers[{i}].kind"].ToString();
                var kind = Movement.Choices.FirstOrDefault(k => ShareText.Slug(k) == said);
                if (kind == HoldingEntryKind.Unspecified && said != LeaveOut) errors[$"answers[{i}].kind"] = "Choose what it means.";
                request.Answers.Add(new MovementWordAnswer { Word = word.ToString(), Kind = kind, LeaveOut = said == LeaveOut });
            }

            if (errors.Count > 0) throw new ApiValidationException("That wasn't saved.", errors);
            await api.SetMovementWordsAsync(request, ct);
            return Results.Redirect(Address(id.ToString()));
        });

        app.MapForm(Draft + "/confirm", Draft, async (Guid id, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.ConfirmShareReportAsync(new() { Id = id.ToString(), Version = version, PlanToken = form["plan_token"].ToString(), Codes = { form["codes"].OfType<string>() } }, ct);
            return Results.Redirect(Address(id.ToString()));
        });

        app.MapForm(Draft + "/discard", Draft, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DiscardShareReportAsync(id.ToString(), ct);
            return Results.Redirect("/prospera/import");
        });

        app.MapForm(Draft + "/undo", Draft, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UndoShareReportAsync(id.ToString(), ct);
            return Results.Redirect(Address(id.ToString()));
        });
    }

    /// <summary>Why a security can't come in.</summary>
    public static string Why(ShareReportProblem problem) => problem switch
    {
        ShareReportProblem.TooFewUnits => "On some day more units would be sold or moved out than there are. A split or a movement that is missing here is the likely reason.",
        ShareReportProblem.NothingToCorrect => "A correction to its units would be left with nothing to correct.",
        ShareReportProblem.NoPrice => "There is no price for a day that units would be held. Enter one, then come back to this.",
        ShareReportProblem.TooLarge => "It comes to more than can be kept.",
        _ => "",
    };

    /// <summary>Why taking a report out is refused because of a security.</summary>
    public static string Stops(ShareReportProblem problem) => problem switch
    {
        ShareReportProblem.TooFewUnits => "A later sale or transfer would take more units than there are. Delete that one first.",
        ShareReportProblem.NothingToCorrect => "A later correction would have nothing to correct. Delete the correction first.",
        ShareReportProblem.NoPrice => "There would be no price for a day that units are held. Enter one for that day first.",
        _ => "What is left would come to more than can be kept.",
    };

    /// <summary>Whether it ends at the units the report has.</summary>
    public static string Ends(PlannedShare share)
    {
        var ends = $"{UnitText.Units(share.UnitsE8)} units";
        if (!share.HasReportUnitsE8) return $"Ends at {ends}. The report doesn't say how many are held.";
        if (share.OutByE8 == 0) return $"Ends at {ends}, as the report has.";
        var by = UnitText.Units(Math.Abs(share.OutByE8));
        return $"Would end at {ends}. The report has {UnitText.Units(share.ReportUnitsE8)}, which is {by} {(share.OutByE8 > 0 ? "fewer" : "more")}. A split, or a movement that was left out, is the likely reason.";
    }

    /// <summary>"Rows 4 and 9".</summary>
    public static string Rows(IReadOnlyList<int> rows)
    {
        var list = rows.Select(r => r.ToString(CultureInfo.InvariantCulture)).ToList();
        return list.Count == 1 ? $"Row {list[0]}" : $"Rows {string.Join(", ", list[..^1])} and {list[^1]}";
    }
}
