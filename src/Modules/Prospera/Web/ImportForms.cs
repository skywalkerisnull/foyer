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

    /// <summary>The largest file with the rest of its form around it, and one a little larger, which then gets its message in the form.</summary>
    public const long MaxUploadBytes = ImportText.MaxBytes + (1024 * 1024);

    public const string TooLarge = "The file is larger than 5 MB. Export a shorter period.";

    public const string OneAtATime = "One file at a time.";

    public static void MapImportForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/import/upload", "/prospera/import", async (HttpContext context, [FromForm(Name = "account_id")] string? accountId, ProsperaApiClient api, CancellationToken ct) =>
        {
            var file = context.Request.Form.Files["content"];
            var errors = new Dictionary<string, string>();
            if (context.Request.Form.Files.Count > 1) errors["content"] = OneAtATime;
            else if (file is null) errors["content"] = "Choose a file.";
            else if (file.Length == 0) errors["content"] = "The file is empty.";
            else if (file.Length > ImportText.MaxBytes) errors["content"] = TooLarge;
            Check(errors);

            await using var stream = file!.OpenReadStream();
            var import = await api.StartImportAsync(new()
            {
                AccountId = accountId ?? "", FileName = file.FileName, Content = await Google.Protobuf.ByteString.FromStreamAsync(stream, ct),
            }, ct);
            return Results.Redirect($"/prospera/import/{import.Id}");
        })
        .WithUploadLimit(MaxUploadBytes);

        // Another page of the rows, or the same one again with its sums, keeping the ticks.
        app.MapForm(Draft + "/rows", Draft, (Guid id, HttpContext context) =>
        {
            var form = context.Request.Form;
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

        if (preview.Import.Version != version) throw new ApiStaleException("The draft changed.");
        var choices = Chosen(context);
        // If this is refused, the page comes back with the ticks as they were sent.
        context.Request.QueryString = choices.ToQuery(PageOf(context.Request.Query));
        var selection = new ImportSelection(preview, choices);
        // Leaving every possible repeat out, with nothing else to decide, is an answer worth keeping.
        if (selection.TickedCount == 0 && (selection.ExcludeLines.Any() || preview.Counts.PossibleDuplicates == 0)) throw new ApiValidationException("Nothing to import. Tick at least one row.", new Dictionary<string, string>());

        var form = context.Request.Form;
        var request = new ConfirmImportRequest { Id = id.ToString(), Version = version, PlanToken = form["plan"].ToString(), IncludeLines = { selection.IncludeLines }, ExcludeLines = { selection.ExcludeLines } };
        if (selection.BeforeOpening > 0 || (preview.FirstImport && form.ContainsKey("set_opening"))) request.NewOpening = ReadOpening(form);
        else if (preview is { FirstImport: true, SuggestedOpening: { } offered } && form.ContainsKey("new_opening") && !offered.Equals(ReadOpening(form)))
        {
            // Edited, but the box isn't ticked: say so rather than drop what was typed.
            Check(new() { ["new_opening"] = "Tick the box above to use this opening date and balance." });
        }

        await api.ConfirmImportAsync(request, ct);
        return Results.Redirect($"/prospera/import/{id}");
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

    public static RouteHandlerBuilder WithUploadLimit(this RouteHandlerBuilder form, long maxBytes)
    {
        form.WithMetadata(new RequestSizeLimitAttribute(maxBytes)).WithFormOptions(valueCountLimit: 16, multipartBodyLengthLimit: maxBytes);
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
