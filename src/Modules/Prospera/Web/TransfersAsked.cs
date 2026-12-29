using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Which transfers /transfers shows: what needs a decision, a few of each, or one kind of them in full.</summary>
/// <param name="Show">One of the kinds below; empty for the page itself.</param>
/// <param name="Shown">How many of those linked to list: each "Show 25 more" adds <see cref="Step"/>.</param>
/// <param name="PageToken">Where the list of those linked goes on from; empty for the newest.</param>
/// <param name="LotsToken">The same for what was linked together.</param>
public sealed record TransfersAsked(string Show = "", int Shown = TransfersAsked.Step, string PageToken = "", string LotsToken = "")
{
    public const string Page = "/prospera/transfers";
    public const string Clear = "clear", Unsure = "unsure", Missing = "missing", Joined = "joined", Confirmed = "confirmed", Linked = "linked", Through = "through";

    /// <summary>How many of each the page itself shows.</summary>
    public const int Few = 5;
    public const int Step = 25;
    /// <summary>The longest list on one page. Two of the API's pages make a round number of steps, so the next page starts where it ends.</summary>
    public const int Most = 200;

    public static TransfersAsked Of(IQueryCollection query)
    {
        string Read(string name) => query[name].FirstOrDefault()?.Trim() ?? "";
        // Before the lists had pages of their own, each token stood alone.
        var (confirmed, linked) = (Read("page_token"), Read("prospera_token"));
        var show = Read("show") is Clear or Unsure or Missing or Joined or Confirmed or Linked or Through ? Read("show") : linked.Length > 0 ? Linked : confirmed.Length > 0 ? Confirmed : "";
        var shown = int.TryParse(Read("shown"), NumberStyles.None, CultureInfo.InvariantCulture, out var many) ? Math.Clamp(many / Step * Step, Step, Most) : Step;
        return show is Confirmed or Linked or Through ? new(show, shown, confirmed.Length > 0 ? confirmed : linked, show is Linked or Through ? Read("lots") : "") : new(show);
    }

    /// <summary>Its address, with what was just done when that is to be said.</summary>
    /// <param name="linked">How many a person confirmed.</param>
    /// <param name="lot">What Prospera linked, by itself or when asked to.</param>
    /// <param name="undone">How many of such were undone.</param>
    /// <param name="aside">What a person zeroed out as gone straight through, and how many of those chosen had changed meanwhile.</param>
    public string Url(int? linked = null, LinkedLot? lot = null, int? undone = null, SetStraightThroughResponse? aside = null)
    {
        var query = new Microsoft.AspNetCore.Http.Extensions.QueryBuilder();
        if (Show.Length > 0) query.Add("show", Show);
        if (Shown != Step) query.Add("shown", Shown.ToString(CultureInfo.InvariantCulture));
        if (PageToken.Length > 0) query.Add("page_token", PageToken);
        if (LotsToken.Length > 0) query.Add("lots", LotsToken);
        if (linked is { } count) query.Add("linked", count.ToString(CultureInfo.InvariantCulture));
        if (lot is not null) query.Add("sure", lot.Count.ToString(CultureInfo.InvariantCulture));
        if (lot is { Token.Length: > 0 }) query.Add("lot", lot.Token);
        if (aside is not null)
        {
            query.Add("aside", aside.Lot.Count.ToString(CultureInfo.InvariantCulture));
            if (aside.Lot.Token.Length > 0) query.Add("lot", aside.Lot.Token);
            if (aside.LeftCount > 0) query.Add("left", aside.LeftCount.ToString(CultureInfo.InvariantCulture));
        }

        if (undone is { } many) query.Add("undone", many.ToString(CultureInfo.InvariantCulture));
        return Page + query.ToQueryString();
    }
}
