namespace Prospera.Server.Web;

/// <summary>A form post that saved nothing: what was typed and what is wrong.</summary>
/// <param name="Action">The address it was posted to, which says which form on the page it was.</param>
/// <param name="Values">What was typed, by input name.</param>
/// <param name="Message">Why, in words for the user.</param>
/// <param name="Errors">What is wrong with each field, by input name. Shown in the form; with none, the message shows at the top of the page.</param>
public sealed record RefusedForm(string Action, IFormCollection Values, string Message, IReadOnlyDictionary<string, string> Errors);
