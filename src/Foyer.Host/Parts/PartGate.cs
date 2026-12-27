namespace Foyer.Host.Parts;

/// <summary>
/// A part's addresses answer only while it's on and open to this person. Otherwise the answer is the same as for a page that
/// doesn't exist, so it gives nothing away. Its assets are public files and always answer.
/// </summary>
internal sealed class PartGate(RequestDelegate next, ModuleSet modules, PartsStore parts)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (PartOf(context.Request.Path, modules) is { } id && !IsAsset(context.Request.Path)
            && await parts.StateAsync(id, context.User, ct: context.RequestAborted) == PartState.Hidden)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await next(context);
    }

    /// <summary>The part an address belongs to, if any.</summary>
    public static string? PartOf(PathString path, ModuleSet modules)
    {
        var first = (path.Value ?? "").Split('/', 3) is [_, var piece, ..] ? piece : "";
        return modules.Known.FirstOrDefault(m => string.Equals(m.Id, first, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private static bool IsAsset(PathString path) => path.Value!.Split('/', 4) is [_, _, "_assets", _];
}
