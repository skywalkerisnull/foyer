namespace Prospera.Server.Web;

/// <summary>
/// A page that opens over the one its link is on, once scripts run (js/panel.js): from the side when wide, up from the bottom on a
/// phone. Its content is one <c>PanelPage</c>. Opened by its address it is a page like any other. See docs/design/README.md.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class PanelAttribute : Attribute
{
    /// <summary>Small and in the middle: for a yes or no, or one or two fields.</summary>
    public bool Modal { get; init; }

    /// <summary>What js/panel.js and app.css call the shape.</summary>
    public string Kind => Modal ? "modal" : "side";
}
