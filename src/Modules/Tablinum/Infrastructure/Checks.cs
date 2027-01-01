using System.Globalization;
using Google.Rpc;
using Grpc.Core;
using Status = Grpc.Core.Status;

namespace Tablinum.Infrastructure;

/// <summary>Reads what was sent to a method, gathering what's wrong with each field, so all of it is said at once.</summary>
internal sealed class Checks
{
    private static readonly DateOnly Oldest = new(1900, 1, 1), Newest = new(2199, 12, 31);
    private readonly Dictionary<string, string> errors = [];

    public void Wrong(string field, string message) => errors.TryAdd(field, message);

    public string Text(string field, string? said, int most, string? needed = null, bool lines = false)
    {
        var text = (said ?? "").Trim().ReplaceLineEndings("\n");
        if (text.Length == 0 && needed is not null) Wrong(field, needed);
        if (text.Length > most) Wrong(field, $"Use {most} characters or fewer.");
        if (text.Any(c => char.IsControl(c) && !(lines && c is '\n' or '\t'))) Wrong(field, "Use ordinary letters and signs only.");
        return text;
    }

    public DateOnly? Date(string field, string? said)
    {
        if (string.IsNullOrWhiteSpace(said)) return null;
        if (DateOnly.TryParseExact(said.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date >= Oldest && date <= Newest) return date;
        Wrong(field, "Enter a date, such as 2026-03-14.");
        return null;
    }

    /// <summary>A time of day as "09:00".</summary>
    public TimeOnly? Time(string field, string? said)
    {
        if (string.IsNullOrWhiteSpace(said)) return null;
        if (TimeOnly.TryParseExact(said.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return time;
        Wrong(field, "Enter a time, such as 09:30.");
        return null;
    }

    public int Number(string field, int said, int least, int most)
    {
        if (said < least || said > most) Wrong(field, $"Enter a number from {least} to {most}.");
        return said;
    }

    /// <summary>An id that has to be there, or null and nothing wrong when empty.</summary>
    public Guid? Id(string field, string? said, string wrong)
    {
        if (string.IsNullOrEmpty(said)) return null;
        if (Guid.TryParse(said, out var id)) return id;
        Wrong(field, wrong);
        return null;
    }

    public void Done()
    {
        if (errors.Count > 0) throw Invalid(errors);
    }

    /// <summary>INVALID_ARGUMENT carrying google.rpc.BadRequest field violations, so clients can show them per field.</summary>
    private static RpcException Invalid(Dictionary<string, string> errors)
    {
        var bad = new BadRequest();
        bad.FieldViolations.AddRange(errors.Select(e => new BadRequest.Types.FieldViolation { Field = e.Key, Description = e.Value }));
        return new Google.Rpc.Status { Code = (int)Code.InvalidArgument, Message = string.Join(" ", errors.Values), Details = { Google.Protobuf.WellKnownTypes.Any.Pack(bad) } }.ToRpcException();
    }

    public static RpcException Invalid(string field, string message) => Invalid(new Dictionary<string, string> { [field] = message });
    public const string Changed = "Someone changed this while you had it open. Look at it as it is now, then save again if yours is still right.";
    public const string Saved = "That one's already saved. Save again to record this as well.";

    /// <summary>Refuses an update made from a state that has since gone. Asked with the row held.</summary>
    public static void Unchanged(string read, int now)
    {
        if (read.Length > 0 && read != now.ToString(CultureInfo.InvariantCulture)) throw Invalid("revision", Changed);
    }

    /// <summary>The client's own id for what it's adding, or a new one.</summary>
    public static Guid Own(string field, string said) => said.Length == 0 ? Guid.CreateVersion7() : Guid.TryParse(said, out var id) && id != Guid.Empty ? id : throw Invalid(field, "That isn't an id.");

    public static RpcException NotFound(string what) => new(new Status(StatusCode.NotFound, $"{what} not found."));
    public static RpcException NotYours() => new(new Status(StatusCode.PermissionDenied, "That isn't yours to change."));

    /// <summary>The id of something asked for. One that can't be an id isn't there either.</summary>
    public static Guid Known(string? said, string what) => Guid.TryParse(said, out var id) ? id : throw NotFound(what);
}

/// <summary>The household's day, by the time zone in Settings as it is now.</summary>
public sealed class HomeClock(TimeProvider clock, IZones zones)
{
    public DateTimeOffset Now => clock.GetUtcNow();
    public TimeZoneInfo Zone => zones.Home;
    public DateOnly Today => DayOf(Now);
    public DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Zone).DateTime);
}

internal static class Dates
{
    public static string Iso(this DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Iso(this DateOnly? date) => date?.Iso() ?? "";
    public static string Iso(this TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
}
