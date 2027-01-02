using Microsoft.AspNetCore.Http;

namespace Foyer;

/// <summary>The id a phone gives what it sends, so that it's done once however often it comes (js/offline.js).</summary>
public static class SentIds
{
    /// <summary>On what was kept and is sent later: nobody is at the page that would say what's wrong.</summary>
    public const string Later = "X-Foyer-Change";
    /// <summary>On a form sent with a tap. If its answer doesn't come in time the phone keeps it, and sends it later with the same id.</summary>
    public const string Tapped = "X-Foyer-Tap";

    public static Guid? Of(HttpRequest request) => HttpMethods.IsPost(request.Method) && (Guid.TryParse(request.Headers[Later], out var id) || Guid.TryParse(request.Headers[Tapped], out id)) ? id : null;
}
