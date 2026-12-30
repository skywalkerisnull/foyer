using Mise.Contracts.Cooking.V1;

namespace Mise.Server.Web;

/// <summary>What the sheet shows: the chat, a photo to look at before it goes, or exactly what's sent.</summary>
public enum CookHelpView { Talk, Photo, Sent }

/// <summary>Asking Lumen about a step, on a sheet over cook mode or a page of its own without JavaScript.</summary>
/// <param name="Step">The step they're on; 0 for none.</param>
/// <param name="Text">What they've typed and not sent.</param>
public sealed record CookHelpModel(CookHelp Help, CookSession Session, CookHelpView View, int Step, string Text = "", string? Error = null)
{
    public const string Usual = "Does this look right?";
    public static IReadOnlyList<string> Common { get; } = [Usual, "What should I look for?", "Can I leave it longer?", "How do I fix this?"];

    public CookQuestionPreview? Preview { get; init; }

    public string Cook => $"/mise/cook/sessions/{Uri.EscapeDataString(Session.Id)}";
    public string Base => $"{Cook}/help";
    public string BackToCook => Step > 0 ? $"{Cook}?step={Step}" : Cook;
    public string Url(CookHelpView view) => UrlOf(Base, Step, view);
    public static string UrlOf(string root, int step, CookHelpView view) => $"{root}?step={step}&view={view.ToString().ToLowerInvariant()}";

    public bool Finished => Session.State == CookSessionState.Finished;
    public bool Asking => Help.Questions.Any(q => q.State == CookQuestionState.Asking);
    public string PhotoUrl(string id) => $"{Base}/photo/{Uri.EscapeDataString(id)}";

    /// <summary>"Step 2 · 4 servings".</summary>
    public string Where => string.Join(" · ", new[] { Step > 0 ? $"Step {Step}" : "", CookText.Portions(Session) }.Where(t => t.Length > 0));

    /// <summary>What's in the box beside a photo: what they typed, or asked just before, or what most people ask.</summary>
    public string BesidePhoto => Text.Length > 0 ? Text : Help.Questions.LastOrDefault() is { State: CookQuestionState.Failed } failed ? failed.Text : Usual;

    public static string Sureness(CookAnswer answer) => string.Join(' ', new[]
    {
        answer.Sureness switch { CookSureness.Sure => "Sure.", CookSureness.FairlySure => "Fairly sure.", CookSureness.NotSure => "Not sure.", _ => "" }, answer.Unsure,
    }.Where(t => t.Length > 0));

    public static CookHelpView ViewOf(string? said, CookHelp help) => Enum.TryParse<CookHelpView>(said, true, out var v) && v is (CookHelpView.Talk or CookHelpView.Sent) ? v : help.Photo is not null && help.CanAsk ? CookHelpView.Photo : CookHelpView.Talk;
}
