using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The form posts of the budget pages.</summary>
internal static class BudgetForms
{
    private const string WeekPage = BudgetAddress.Page;
    private const string EnvelopePage = "/prospera/week/envelopes/{id:guid}";
    private const string SettingsPage = "/prospera/week/settings";
    public const string WeekStartsPage = "/prospera/week/starts";
    private const string AccountPage = "/prospera/week/settings/accounts/{id:guid}";

    /// <summary>The choice, in a move, of money that isn't in an envelope. An empty choice is one not made yet.</summary>
    public const string NoJob = "none";

    public static void MapBudgetForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/week/add", WeekPage, async (IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new CreateEnvelopeRequest
            {
                BudgetId = form["budget_id"].ToString(),
                Name = Name(typed, form),
                Kind = Kind(form["kind"]),
                WeeklyCents = typed.PositiveCents("weekly_cents", form["weekly_cents"], orZero: true),
                OpeningCents = string.IsNullOrWhiteSpace(form["opening_cents"]) ? 0 : typed.PositiveCents("opening_cents", form["opening_cents"], orZero: true),
                StartWeek = typed.Day("start_week", form["start_week"]),
                CategoryIds = { Ids(form, "category_ids") },
                AccountIds = { Ids(form, "account_ids") },
                WeekNumber = WeekNumber(form),
            };
            typed.ThrowIfWrong();
            await api.CreateEnvelopeAsync(request, ct);
        });

        app.MapForm("/prospera/week/setup", WeekPage, async (IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            foreach (var (row, request) in EnvelopeSetup.Read(form))
            {
                try
                {
                    await api.CreateEnvelopeAsync(request, ct);
                }
                catch (ApiValidationException ex)
                {
                    // Beside the row it is about. Those before it are added, so they are no longer offered.
                    throw new ApiValidationException(ex.Message, ex.Fields.ToDictionary(f => f.Key switch
                    {
                        "name" => EnvelopeSetup.Name(row),
                        "weekly_cents" => EnvelopeSetup.Weekly(row),
                        _ => EnvelopeSetup.Kind(row),
                    }, f => f.Value));
                }
            }
        });

        app.MapForm("/prospera/week/move", WeekPage, MoveAsync);
        // Where the form on each row was.
        app.MapGet(ProsperaAddress.Within("/prospera/week/move/{envelopeId:guid}"), (Guid envelopeId, HttpContext context) => Results.Redirect($"/prospera/week/envelopes/{envelopeId}/move{context.Request.QueryString}"));
        app.MapForm("/prospera/week/envelopes/{id:guid}/move", EnvelopePage, MoveAsync);

        app.MapForm("/prospera/week/envelopes/{id:guid}/moves/{moveId:guid}/delete", EnvelopePage, (Guid id, Guid moveId, ProsperaApiClient api, CancellationToken ct) =>
            api.DeleteMoveAsync(moveId.ToString(), ct));

        app.MapForm("/prospera/week/envelopes/{id:guid}/amount", EnvelopePage, async (Guid id, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new SetEnvelopeAmountRequest
            {
                Id = id.ToString(),
                WeeklyCents = typed.PositiveCents("weekly_cents", form["weekly_cents"], orZero: true),
                FromWeek = typed.Day("from_week", form["from_week"]),
                WeekNumber = WeekNumber(form),
            };
            typed.ThrowIfWrong();
            await api.SetEnvelopeAmountAsync(request, ct);
        });

        app.MapForm("/prospera/week/envelopes/{id:guid}/edit", EnvelopePage, async (Guid id, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            if (!int.TryParse(form["position"], out var position)) typed.Wrong("position", "Enter a whole number, such as 1 for the first.");
            var request = new UpdateEnvelopeRequest
            {
                Id = id.ToString(),
                Version = version,
                Name = Name(typed, form),
                Kind = Kind(form["kind"]),
                Position = position,
                CategoryIds = { Ids(form, "category_ids") },
                AccountIds = { Ids(form, "account_ids") },
            };
            typed.ThrowIfWrong();
            await api.UpdateEnvelopeAsync(request, ct);
        });

        app.MapForm("/prospera/week/envelopes/{id:guid}/stop", EnvelopePage, async (Guid id, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new ArchiveEnvelopeRequest { Id = id.ToString(), Version = version, FromWeek = typed.Day("from_week", form["from_week"]), WeekNumber = WeekNumber(form) };
            typed.ThrowIfWrong();
            await api.ArchiveEnvelopeAsync(request, ct);
        });

        app.MapForm("/prospera/week/envelopes/{id:guid}/restore", EnvelopePage, (Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.RestoreEnvelopeAsync(new() { Id = id.ToString(), Version = version }, ct));

        app.MapForm("/prospera/week/settings/{budgetId:guid}/start", SettingsPage, async (Guid budgetId, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new UpdateBudgetRequest { Id = budgetId.ToString(), Version = version, StartWeek = typed.Day("start_week", form["start_week"]), WeekNumber = WeekNumber(form) };
            typed.ThrowIfWrong();
            await api.UpdateBudgetAsync(request, ct);
        });

        app.MapForm("/prospera/week/starts/change", WeekStartsPage, async (IFormCollection form, ProsperaApiClient api, HttpContext context, CancellationToken ct) =>
        {
            var starts = Day(form["starts"])?.ToProto() ?? Google.Type.DayOfWeek.Unspecified;
            await api.ChangeWeekStartAsync(new() { Starts = starts, Number = WeekNumber(form) }, ct);
            return Results.Redirect(WeekStartsPage + "?changed=true");
        });

        foreach (var (act, inBudget) in new[] { ("count", true), ("leave", false) })
        {
            app.MapForm($"/prospera/week/settings/accounts/{{id:guid}}/{act}", AccountPage, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
            {
                await api.SetBudgetAccountAsync(new() { AccountId = id.ToString(), InBudget = inBudget }, ct);
                return Results.Redirect(SettingsPage);
            });
        }
    }

    private static async Task MoveAsync(HttpContext context, IFormCollection form, ProsperaApiClient api, CancellationToken ct)
    {
        var typed = new TypedFields();
        var request = new MoveMoneyRequest
        {
            BudgetId = form["budget_id"].ToString(),
            FromEnvelopeId = Side("from_envelope_id", "Choose where it comes from."),
            ToEnvelopeId = Side("to_envelope_id", "Choose where it goes."),
            AmountCents = typed.PositiveCents("amount_cents", form["amount_cents"]),
            Date = typed.Day("date", form["date"]),
            Note = form["note"].ToString(),
        };
        typed.ThrowIfWrong();
        await api.MoveMoneyAsync(request, ct);
        if (context.Request.IsFromPanel())
        {
            var to = (await api.ListEnvelopesAsync(request.BudgetId, ct: ct)).FirstOrDefault(e => e.Id == request.ToEnvelopeId)?.Name;
            context.Say(to is null ? $"Moved {MoneyText.Format(request.AmountCents)} out" : $"Moved {MoneyText.Format(request.AmountCents)} to {to}");
        }

        string Side(string field, string missing)
        {
            var chosen = form[field].ToString();
            if (chosen.Length == 0) typed.Wrong(field, missing);
            return chosen == NoJob ? "" : chosen;
        }
    }

    /// <summary>Which weeks the form was drawn up with (<see cref="Budgets.WeekRule"/>). Without one it's those there were before anyone chose, so it's refused once someone has.</summary>
    internal static uint WeekNumber(IFormCollection form) => uint.TryParse(form["week_number"], out var number) ? number : 0;

    private static string Name(TypedFields typed, IFormCollection form)
    {
        var name = form["name"].ToString();
        // The API says so too, but only once everything here can be read.
        if (string.IsNullOrWhiteSpace(name)) typed.Wrong("name", "Enter a name.");
        return name;
    }

    /// <summary>A day by its name, as the address and the form have it.</summary>
    internal static DayOfWeek? Day(string? name) => ProsperaSettings.WeekStarts.Choices!.Any(c => c.Value == name) ? Enum.Parse<DayOfWeek>(name!) : null;

    private static EnvelopeKind Kind(string? text) => Enum.TryParse<EnvelopeKind>(text, out var kind) ? kind : EnvelopeKind.Unspecified;

    private static IEnumerable<string> Ids(IFormCollection form, string name) => form[name].OfType<string>().Where(id => id.Length > 0);
}
