using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>What the page being served needs to know about its request. Filled in before it renders; one for each request.</summary>
public sealed class PageState
{
    /// <summary>Who is signed in. Null on the pages that need no sign-in.</summary>
    public GetMeResponse? Me { get; set; }

    /// <summary>The browser has just signed in again after a change was sent too late.</summary>
    public bool ChangeWasLost { get; set; }

    /// <summary>The form this page is shown again for, because it was refused.</summary>
    public RefusedForm? Refused { get; set; }
}
