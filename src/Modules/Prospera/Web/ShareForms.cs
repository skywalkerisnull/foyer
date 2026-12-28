using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The forms of the shares pages.</summary>
internal static class ShareForms
{
    public const string ListPage = "/prospera/shares", AddPage = "/prospera/shares/add", PricesPage = "/prospera/shares/prices", PastePage = "/prospera/shares/prices/paste";
    public const string HoldingPage = "/prospera/shares/{account:guid}/{security:guid}";
    /// <summary>Chosen in place of a security, to type a new one.</summary>
    public const string New = "new";

    /// <summary>The input for one security's price where many are typed at once.</summary>
    public static string PriceName(string securityId) => $"price_{securityId}";

    /// <summary>What ShareAccountFields asks for.</summary>
    public static CreateAccountRequest NewAccount(IFormCollection form)
    {
        var typed = new AccountFormReader(form);
        var request = new CreateAccountRequest { Name = form["name"].ToString(), Institution = form["institution"].ToString(), Kind = AccountKind.Shares, Source = BalanceSource.Holdings, Owners = { typed.Owners() } };
        typed.ThrowIfInvalid();
        return request;
    }

    public static void MapShareForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/shares/account/add", ListPage, async (IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var account = await api.CreateAccountAsync(NewAccount(form), ct);
            return Results.LocalRedirect(ShareText.Add(HoldingEntryKind.AlreadyOwn, account.Id));
        });

        app.MapForm("/prospera/shares/add/{kind}", AddPage, async (string kind, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            if (ShareText.KindOf(kind) is var what && what == HoldingEntryKind.Unspecified) throw new ApiNotFoundException();
            var entry = await api.CreateEntryAsync(new EntryInput(form, what).Create(), ct);
            return Results.LocalRedirect(ShareText.Link(entry.AccountId, entry.SecurityId));
        });

        app.MapForm(HoldingPage + "/entries/{entry:guid}/edit", HoldingPage, async (Guid account, Guid security, Guid entry, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var kind = (await api.ListEntriesAsync($"{account}", $"{security}", ct)).FirstOrDefault(e => e.Id == $"{entry}")?.Kind ?? throw new ApiNotFoundException();
            var request = new EntryInput(form, kind).Update();
            (request.Id, request.Version) = ($"{entry}", version);
            await api.UpdateEntryAsync(request, ct);
            // Without the query, which would open the form again.
            return Results.LocalRedirect(ShareText.Link($"{account}", $"{security}"));
        });

        app.MapForm(HoldingPage + "/entries/{entry:guid}/delete", HoldingPage, async (Guid account, Guid security, Guid entry, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DeleteEntryAsync($"{entry}", ct);
            // With its last entry the holding is gone, and its page.
            var left = await api.ListEntriesAsync($"{account}", $"{security}", ct);
            return Results.LocalRedirect(left.Count == 0 ? ListPage : ShareText.Link($"{account}", $"{security}"));
        });

        app.MapForm(HoldingPage + "/price", HoldingPage, async (Guid account, Guid security, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var price = new RecordPriceRequest { SecurityId = $"{security}", Date = typed.Day("date", form["date"]), PriceMicros = Price(typed, "price_micros", form["price_micros"]), FarIsRight = IsRight(form) };
            typed.ThrowIfWrong();
            try
            {
                await api.RecordPricesAsync(new() { Prices = { price } }, ct);
            }
            catch (ApiValidationException ex)
            {
                throw new ApiValidationException(ex.Message, ex.Fields.ToDictionary(f => f.Key.Replace("prices[0].", "", StringComparison.Ordinal), f => f.Value));
            }
        });

        app.MapForm(HoldingPage + "/prices/{date}/delete", HoldingPage, async (Guid account, Guid security, string date, ProsperaApiClient api, CancellationToken ct) =>
        {
            if (!DayText.TryParse(date, out var day)) throw new ApiNotFoundException();
            await api.DeletePriceAsync(new() { SecurityId = $"{security}", Date = day.ToProto() }, ct);
            return Results.LocalRedirect(ShareText.Link($"{account}", $"{security}") + "/prices");
        });

        app.MapForm(HoldingPage + "/security", HoldingPage, async (Guid account, Guid security, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var asked = EntryInput.Security(form);
            var request = new UpdateSecurityRequest
            {
                Id = $"{security}", Version = version, Exchange = asked.Exchange, Code = asked.Code, Name = asked.Name, Kind = asked.Kind,
                NoLongerTradesFrom = string.IsNullOrWhiteSpace(form["no_longer_trades_from"]) ? null : typed.Day("no_longer_trades_from", form["no_longer_trades_from"]),
            };
            typed.ThrowIfWrong();
            await api.UpdateSecurityAsync(request, ct);
        });

        app.MapForm(HoldingPage + "/split", HoldingPage, (Guid account, Guid security, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new RecordSplitRequest { SecurityId = $"{security}", Date = typed.Day("date", form["date"]), NewUnits = Whole("new_units"), OldUnits = Whole("old_units") };
            typed.ThrowIfWrong();
            return api.RecordSplitAsync(request, ct) as Task;

            int Whole(string field)
            {
                if (int.TryParse(form[field], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var units)) return units;
                typed.Wrong(field, "Enter a whole number, such as 2.");
                return 0;
            }
        });

        app.MapForm(HoldingPage + "/splits/{date}/delete", HoldingPage, (Guid account, Guid security, string date, ProsperaApiClient api, CancellationToken ct) =>
            DayText.TryParse(date, out var day) ? api.DeleteSplitAsync(new() { SecurityId = $"{security}", Date = day.ToProto() }, ct) : throw new ApiNotFoundException());

        // Saves nothing: the page shows what was read, with a form that does.
        app.MapForm("/prospera/shares/prices/preview", PastePage, (HttpContext _) => FormEndpoints.ShowPage());

        app.MapForm(PastePage, PastePage, async (HttpContext context, IFormCollection form, ProsperaApiClient api, PersonClock clock, CancellationToken ct) =>
        {
            // Read again, as the lines were, so what is saved is what the page said it would be.
            var lines = PriceLines.Read(form["lines"], await api.ListSecuritiesAsync(ct), clock.Today, await clock.LatestAsync(ct));
            var prices = lines.Where(l => l.Problem is null).Select(l => new RecordPriceRequest { SecurityId = l.Security!.Id, Date = l.Date.ToProto(), PriceMicros = l.Micros, FarIsRight = IsRight(form) }).ToList();
            if (prices.Count == 0) throw new ApiPreconditionException("None of those lines could be read as a price.");
            try
            {
                await api.RecordPricesAsync(new() { Prices = { prices } }, ct);
            }
            catch (ApiValidationException ex) when (ex.Fields.Values.All(f => f == ShareText.FarPrice))
            {
                // The table says which. Once is enough here.
                throw new ApiValidationException(ex.Message, new Dictionary<string, string> { [FarIsRight] = ShareText.FarPrices });
            }

            context.Say(prices.Count == 1 ? "1 price saved" : $"{prices.Count} prices saved");
            return Results.LocalRedirect(ListPage);
        });

        app.MapForm("/prospera/shares/prices/record", PricesPage, async (HttpContext context, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var date = typed.Day("date", form["date"]);
            var request = new RecordPricesRequest();
            foreach (var (name, text) in form.Where(f => f.Key.StartsWith("price_", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(f.Value)))
                request.Prices.Add(new RecordPriceRequest { SecurityId = name["price_".Length..], Date = date, PriceMicros = Price(typed, name, text), FarIsRight = IsRight(form) });
            if (request.Prices.Count == 0) typed.Wrong("date", "Enter at least one price.");
            typed.ThrowIfWrong();
            try
            {
                await api.RecordPricesAsync(request, ct);
            }
            catch (ApiValidationException ex)
            {
                // All have the one date, and each price its own input.
                throw new ApiValidationException(ex.Message, ex.Fields.GroupBy(f => Beside(f.Key)).ToDictionary(g => g.Key, g => g.First().Value));
            }

            context.Say(request.Prices.Count == 1 ? "1 price saved" : $"{request.Prices.Count} prices saved");
            return Results.LocalRedirect(ListPage);

            string Beside(string field)
            {
                for (var i = 0; i < request.Prices.Count; i++)
                {
                    if (field == $"prices[{i}].price_micros") return PriceName(request.Prices[i].SecurityId);
                }

                return "date";
            }
        });
    }

    /// <summary>The tick that a price far from the last one is right. FarPriceCheck draws it.</summary>
    internal const string FarIsRight = "far_is_right";

    internal static bool IsRight(IFormCollection form) => form.ContainsKey(FarIsRight);

    internal static long Price(TypedFields typed, string field, string? text)
    {
        if (UnitText.TryPrice(text, out var micros)) return micros;
        typed.Wrong(field, string.IsNullOrWhiteSpace(text) ? "Enter a price." : "Enter the price of one unit in dollars, such as 98.765.");
        return 0;
    }
}

/// <summary>Reads the fields of <c>EntryFields</c>. What a kind of entry doesn't have isn't looked at.</summary>
internal sealed class EntryInput(IFormCollection form, HoldingEntryKind kind)
{
    private readonly TypedFields typed = new();

    public static NewSecurity Security(IFormCollection form) => new()
    {
        Code = form["code"].ToString(), Name = form["name"].ToString(),
        Exchange = Enum.TryParse<SecurityExchange>(form["exchange"], out var exchange) ? exchange : SecurityExchange.Unspecified,
        Kind = Enum.TryParse<SecurityKind>(form["security_kind"], out var what) ? what : SecurityKind.Unspecified,
    };

    public CreateEntryRequest Create()
    {
        var update = Read();
        var request = new CreateEntryRequest
        {
            AccountId = form["account_id"].ToString(), Kind = kind, Date = update.Date, SettlesOn = update.SettlesOn, UnitsE8 = update.UnitsE8, AmountCents = update.AmountCents, BrokerageCents = update.BrokerageCents,
            CostBasis = update.CostBasis, Reference = update.Reference,
        };
        if (form["security_id"] == ShareForms.New) request.NewSecurity = Security(form);
        else request.SecurityId = form["security_id"].ToString();
        if (Came && !string.IsNullOrWhiteSpace(form["price_micros"])) (request.PriceMicros, request.FarIsRight) = (ShareForms.Price(typed, "price_micros", form["price_micros"]), ShareForms.IsRight(form));
        if (kind == HoldingEntryKind.TransferOut) request.OtherAccountId = form["other_account_id"].ToString();
        if (update.HasFrankingCreditCents) request.FrankingCreditCents = update.FrankingCreditCents;
        if (update.HasFrankedCents) request.FrankedCents = update.FrankedCents;
        if (update.HasUnfrankedCents) request.UnfrankedCents = update.UnfrankedCents;
        if (update.HasWithheldCents) request.WithheldCents = update.WithheldCents;
        if (update.HasCarriedForwardCents) request.CarriedForwardCents = update.CarriedForwardCents;
        if (request.AccountId.Length == 0) typed.Wrong("account_id", "Choose an account.");
        if (request.NewSecurity is null && request.SecurityId.Length == 0) typed.Wrong("security_id", "Choose what it is.");
        typed.ThrowIfWrong();
        return request;
    }

    public UpdateEntryRequest Update()
    {
        var request = Read();
        typed.ThrowIfWrong();
        return request;
    }

    private bool Came => kind is HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn;

    private UpdateEntryRequest Read()
    {
        var request = new UpdateEntryRequest { Date = typed.Day("date", form["date"]), Reference = form["reference"].ToString() };
        if (!string.IsNullOrWhiteSpace(form["settles_on"])) request.SettlesOn = typed.Day("settles_on", form["settles_on"]);
        if (kind != HoldingEntryKind.Dividend) request.UnitsE8 = Units();
        if (Came)
        {
            var known = !string.IsNullOrWhiteSpace(form["amount_cents"]);
            if (known) request.AmountCents = typed.PositiveCents("amount_cents", form["amount_cents"], orZero: true);
            request.CostBasis = !known ? CostBasis.NotKnown : form.ContainsKey("cost_exact") ? CostBasis.Exact : CostBasis.Estimate;
        }
        else if (kind is HoldingEntryKind.Dividend or HoldingEntryKind.Reinvested)
        {
            request.AmountCents = typed.PositiveCents("amount_cents", form["amount_cents"]);
            if (Tax("franking_credit_cents") is { } credit) request.FrankingCreditCents = credit;
            if (Tax("franked_cents") is { } franked) request.FrankedCents = franked;
            if (Tax("unfranked_cents") is { } unfranked) request.UnfrankedCents = unfranked;
            if (Tax("withheld_cents") is { } withheld) request.WithheldCents = withheld;
            if (kind == HoldingEntryKind.Reinvested && Tax("carried_forward_cents") is { } carried) request.CarriedForwardCents = carried;
        }
        else if (kind is HoldingEntryKind.Buy or HoldingEntryKind.Sell)
        {
            request.AmountCents = typed.PositiveCents("amount_cents", form["amount_cents"], orZero: kind == HoldingEntryKind.Sell);
            if (!string.IsNullOrWhiteSpace(form["brokerage_cents"])) request.BrokerageCents = typed.PositiveCents("brokerage_cents", form["brokerage_cents"], orZero: true);
        }

        return request;
    }

    private long? Tax(string field) => string.IsNullOrWhiteSpace(form[field]) ? null : typed.PositiveCents(field, form[field], orZero: true);

    private long Units()
    {
        if (UnitText.TryUnits(form["units_e8"], out var units)) return units;
        typed.Wrong("units_e8", string.IsNullOrWhiteSpace(form["units_e8"]) ? "Enter the units." : "Enter a number of units, such as 120 or 120.5.");
        return 0;
    }
}
