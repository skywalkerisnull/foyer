using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Prospera.Contracts.V1;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The import pages' form posts.</summary>
internal static class ImportForms
{
    private const string Draft = "/prospera/import/{id:guid}";

    /// <summary>All the files of one upload with the rest of their form around them.</summary>
    public const long MaxUploadBytes = 41 * 1024 * 1024;

    /// <summary>As js/drop.js has it too.</summary>
    public const int MaxFiles = 20;

    public static string TooLarge(ImportLimits limits) => limits.TooLarge + " Export a shorter period.";

    public static string AllTooLarge(ImportLimits limits) => $"That is more than 40 MB. A file can be up to {limits.Size}, and all of them together 40 MB.";

    public const string TooMany = "Choose up to 20 files at a time.";

    /// <summary>In the request, where the files that were read went, when the page is shown for those that weren't.</summary>
    public const string ReadItem = "prospera.files-read";

    public static void MapImportForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/import/upload", "/prospera/import", async (HttpContext context, [FromForm(Name = "account_id")] string? accountId, ProsperaApiClient api, ISettings settings, CancellationToken ct) =>
        {
            var limits = ImportLimits.Of(settings);
            var files = context.Request.Form.Files.GetFiles("content");
            if (files.Count is 0 or > MaxFiles) Check(new() { ["content"] = files.Count == 0 ? "Choose a file." : TooMany });
            if (files.Count == 1)
            {
                return Results.Redirect(await ShareReportForms.IsReportAsync(files[0], ct) ? ShareReportForms.Address((await ShareReportForms.StartAsync(files[0], api, ct)).Id)
                    : $"/prospera/import/{(await StartAsync(files[0], accountId, api, limits, ct)).Id}");
            }

            // Each by itself: one that can't be read says so, and the others go on.
            var read = new List<Import>();
            // A broker's report has a page of its own, and waits there: the pages for bank files say so.
            var reports = new List<ShareReport>();
            var refused = new List<string>();
            foreach (var file in files)
            {
                try
                {
                    if (await ShareReportForms.IsReportAsync(file, ct)) reports.Add(await ShareReportForms.StartAsync(file, api, ct));
                    else read.Add(await StartAsync(file, accountId, api, limits, ct));
                }
                catch (ApiValidationException ex)
                {
                    refused.Add($"{Imports.ImportReader.FileName(file.FileName)}: {ex.Fields.GetValueOrDefault("content", ex.Message)}");
                }
            }

            var next = read.Count == 0 && reports.Count > 0 ? reports.Count == 1 ? ShareReportForms.Address(reports[0].Id) : "/prospera/import" : read is [{ GroupId.Length: 0 } only] ? $"/prospera/import/{only.Id}" : ImportsTogether.Address;
            if (refused.Count == 0) return Results.Redirect(next);
            var ready = read.Count + reports.Count;
            if (ready > 0) context.Items[ReadItem] = next;
            var others = ready == 0 ? "Nothing was uploaded." : ready == 1 ? "The other file is ready to check." : $"The other {ready} files are ready to check.";
            throw new ApiValidationException($"{ImportWords.Count(refused.Count, "file")} couldn't be read. {string.Join(' ', refused)} {others}", new Dictionary<string, string>());
        })
        .WithUploadLimit(MaxUploadBytes);

        app.MapTogether();

        // Another page of the rows, or the same one again with its sums, keeping the ticks.
        app.MapForm(Draft + "/rows", Draft, async (Guid id, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
        {
            var form = context.Request.Form;
            await ImportsTogether.RememberWordsAsync(form, api, ct);
            var query = Chosen(context).ToQuery(int.TryParse(form["go"], NumberStyles.None, CultureInfo.InvariantCulture, out var page) ? page : 1);
            if (!form.ContainsKey("new_opening")) return Results.Redirect($"/prospera/import/{id}{query}");
            // What was typed for the opening balance isn't put in an address, so the page is shown from this post.
            context.Request.QueryString = query;
            return FormEndpoints.ShowPage();
        });

        app.MapForm(Draft + "/mapping", Draft, async (Guid id, [FromForm] uint version, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SetCsvMappingAsync(new() { Id = id.ToString(), Version = version, Mapping = ReadMapping(context.Request.Form) }, ct);
            return Results.Redirect($"/prospera/import/{id}");
        });

        app.MapForm(Draft + "/account", Draft, async (Guid id, [FromForm] uint version, [FromForm(Name = "account_id")] string? accountId, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
        {
            var accept = context.Request.Form.ContainsKey("accept_mismatch");
            if (!accept)
            {
                // Ask before going against what the file says.
                var preview = await api.GetImportPreviewAsync(id.ToString(), ct);
                if (preview.Suggestions.Any(s => s.AccountId == accountId && s.Mismatch.Length > 0)) return Results.Redirect($"/prospera/import/{id}?ask={accountId}");
            }

            await api.SetImportAccountAsync(new() { Id = id.ToString(), Version = version, AccountId = accountId ?? "", AcceptMismatch = accept }, ct);
            return Results.Redirect($"/prospera/import/{id}");
        });

        app.MapForm(Draft + "/new-account", Draft, async (Guid id, [FromForm(Name = "draft_version")] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new AccountFormReader(form);
            var draft = await api.GetImportPreviewAsync(id.ToString(), ct);
            // Before the account is made, not after.
            if (draft.Import.Version != version) throw new ApiStaleException("The draft changed.");
            var request = draft.Summary.From is null ? typed.New().Request : typed.NewFor(draft.Summary);
            typed.ThrowIfInvalid();
            if (request.Source != BalanceSource.Transactions)
            {
                Check(new() { ["source"] = "An account you import into takes its balance from its transactions." });
            }

            var account = await api.CreateAccountAsync(request, ct);
            await api.SetImportAccountAsync(new() { Id = id.ToString(), Version = version, AccountId = account.Id, AcceptMismatch = true }, ct);
            return Results.Redirect($"/prospera/import/{id}");
        });

        app.MapForm(Draft + "/confirm", Draft, ConfirmAsync);

        app.MapForm(Draft + "/discard", Draft, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DiscardImportAsync(id.ToString(), ct);
            return Results.Redirect("/prospera/import");
        });

        app.MapForm(Draft + "/undo", Draft, async (Guid id, [FromForm] string? shared, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UndoImportAsync(id.ToString(), context.Request.Form[shared == "remove" ? "plan_all" : "plan"].ToString(), shared == "remove", context.Request.Form.ContainsKey("reopen_account"), ct);
            return Results.Redirect($"/prospera/import/{id}");
        });
    }

    private static async Task<IResult> ConfirmAsync(Guid id, [FromForm] uint version, HttpContext context, ProsperaApiClient api, CancellationToken ct)
    {
        ImportPreview preview;
        try
        {
            preview = await api.GetImportPreviewAsync(id.ToString(), ct);
        }
        catch (ApiPreconditionException)
        {
            // No draft any more: the second of a double click, or a file held too long. The page says which.
            return Results.Redirect($"/prospera/import/{id}");
        }

        var isFetch = preview.Import.Format == ImportFileFormat.Feed;
        var choices = Chosen(context);
        if (preview.Import.Version != version)
        {
            if (!isFetch) throw new ApiStaleException("The draft changed.");
            // Its rows are where they were, so what was ticked still is, on the page that says so.
            context.Request.QueryString = choices.For(preview.Import.Version).ToQuery(PageOf(context.Request.Query));
            throw new ApiPreconditionException(Imports.ImportGrpcService.Newer);
        }

        // If this is refused, the page comes back with the ticks as they were sent.
        context.Request.QueryString = choices.ToQuery(PageOf(context.Request.Query));
        var selection = new ImportSelection(preview, choices);
        // Leaving every possible repeat out, with nothing else to decide, is an answer worth keeping.
        if (!isFetch && selection.TickedCount == 0 && (selection.ExcludeLines.Any() || preview.Counts.PossibleDuplicates == 0)) throw new ApiValidationException("Nothing to import. Tick at least one row.", new Dictionary<string, string>());

        var form = context.Request.Form;
        var request = new ConfirmImportRequest { Id = id.ToString(), Version = version, PlanToken = form["plan"].ToString(), IncludeLines = { selection.IncludeLines }, ExcludeLines = { selection.ExcludeLines } };
        if (selection.BeforeOpening > 0 || (preview.FirstImport && form.ContainsKey("set_opening"))) request.NewOpening = ReadOpening(form);
        else if (preview is { FirstImport: true, SuggestedOpening: { } offered } && form.ContainsKey("new_opening") && !offered.Equals(ReadOpening(form)))
        {
            // Edited, but the box isn't ticked: say so rather than drop what was typed.
            Check(new() { ["new_opening"] = "Tick the box above to use this opening date and balance." });
        }

        await ImportsTogether.RememberWordsAsync(form, api, ct);
        await api.ConfirmImportAsync(request, ct);
        return Results.Redirect($"/prospera/import/{id}");
    }

    /// <summary>Uploads one file as a draft, or says on "content" why it can't be one.</summary>
    private static async Task<Import> StartAsync(IFormFile file, string? accountId, ProsperaApiClient api, ImportLimits limits, CancellationToken ct)
    {
        if (file.Length == 0) Check(new() { ["content"] = "The file is empty." });
        if (file.Length > limits.Bytes) Check(new() { ["content"] = TooLarge(limits) });
        await using var stream = file.OpenReadStream();
        return await api.StartImportAsync(new()
        {
            AccountId = accountId ?? "", FileName = file.FileName, Content = await Google.Protobuf.ByteString.FromStreamAsync(stream, ct),
        }, ct);
    }

    public static int PageOf(IQueryCollection query) =>
        int.TryParse(query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page > 0 ? page : 1;

    /// <summary>The choices in the form's address with the ones sent, which are for the version of the draft it showed.</summary>
    private static ImportChoices Chosen(HttpContext context)
    {
        var form = context.Request.Form;
        _ = uint.TryParse(form["version"], NumberStyles.None, CultureInfo.InvariantCulture, out var version);
        var choices = ImportChoices.Of(context.Request.Query);
        if (choices.Version != version) choices = new ImportChoices(version);
        choices.Read(form);
        return choices;
    }

    private static OpeningBalance ReadOpening(IFormCollection form)
    {
        var errors = new Dictionary<string, string>();
        if (!DateOnly.TryParseExact(form["new_opening"].ToString().Trim(), ["yyyy-MM-dd", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            errors["new_opening"] = "Enter the opening date.";
        }

        if (!MoneyText.TryParse(form["new_opening.balance_cents"], out var cents)) errors["new_opening.balance_cents"] = "Enter an amount, such as 1,234.50 or -45.00.";
        else if (cents is < -Fields.MaxCents or > Fields.MaxCents) errors["new_opening.balance_cents"] = "This amount is too large.";
        Check(errors);
        return new() { Date = date.ToProto(), BalanceCents = cents };
    }

    private static CsvFileMapping ReadMapping(IFormCollection form)
    {
        var errors = new Dictionary<string, string>();
        var mapping = new CsvFileMapping
        {
            HasHeader = form.ContainsKey("mapping.has_header"),
            DateColumn = Column("mapping.date_column", required: true) ?? 0,
            DescriptionColumn = Column("mapping.description_column", required: true) ?? 0,
            DateFormat = form["mapping.date_format"].ToString(),
            FlipSigns = form.ContainsKey("mapping.flip_signs"),
        };
        if (Column("mapping.amount_column") is { } amount) mapping.AmountColumn = amount;
        if (Column("mapping.debit_column") is { } debit) mapping.DebitColumn = debit;
        if (Column("mapping.credit_column") is { } credit) mapping.CreditColumn = credit;
        if (Column("mapping.balance_column") is { } balance) mapping.BalanceColumn = balance;
        Check(errors);
        return mapping;

        int? Column(string name, bool required = false)
        {
            if (int.TryParse(form[name], NumberStyles.None, CultureInfo.InvariantCulture, out var index)) return index;
            if (required) errors[name] = "Choose a column.";
            return null;
        }
    }

    private static void Check(Dictionary<string, string> errors)
    {
        if (errors.Count > 0) throw new ApiValidationException("That wasn't saved.", errors);
    }
}

/// <summary>
/// Answers a form that is over its own size limit by going back to its page, which says so. Without this the browser would get
/// a bare refusal. Foyer checks for forgery before the endpoint runs, and reads the whole form to do it: so this form is checked here,
/// after its size.
/// </summary>
internal static class UploadLimit
{
    /// <summary>A browser shows no answer until it has sent the whole form. So up to this much is received, and thrown away.</summary>
    private const long MaxDiscardedBytes = 100 * 1024 * 1024;

    /// <summary>Files count as well as fields. Well over how many files are taken, so that too many get their message.</summary>
    public const int MaxParts = 1000;

    public static RouteHandlerBuilder WithUploadLimit(this RouteHandlerBuilder form, long maxBytes)
    {
        form.WithMetadata(new RequestSizeLimitAttribute(maxBytes)).WithFormOptions(valueCountLimit: MaxParts, multipartBodyLengthLimit: maxBytes);
        form.Finally(endpoint =>
        {
            foreach (var check in endpoint.Metadata.OfType<IAntiforgeryMetadata>().ToList()) endpoint.Metadata.Remove(check);
            var answer = endpoint.RequestDelegate ?? throw new InvalidOperationException("The form has no handler yet.");
            endpoint.RequestDelegate = context => ReceiveAsync(context, maxBytes, answer);
        });
        return form;
    }

    private static async Task ReceiveAsync(HttpContext context, long maxBytes, RequestDelegate answer)
    {
        if (context.Request.ContentLength > maxBytes)
        {
            if (context.Request.ContentLength <= MaxDiscardedBytes)
            {
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxDiscardedBytes;
                await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            }

            context.Response.Redirect(QueryHelpers.AddQueryString(FormPage.Of(context), "too_large", "1"));
            return;
        }

        context.Features.Set<IAntiforgeryValidationFeature>(new Checked(await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context)));
        await answer(context);
    }

    private sealed record Checked(bool IsValid) : IAntiforgeryValidationFeature
    {
        public Exception? Error => null;
    }
}
