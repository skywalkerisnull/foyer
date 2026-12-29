using Google.Rpc;
using Grpc.Core;
using Timestamp = Google.Protobuf.WellKnownTypes.Timestamp;

namespace Feeding.Module.Api;

/// <summary>What's wrong with a request, by field: the first thing found for each.</summary>
internal sealed class Problems
{
    private readonly Dictionary<string, string> found = [];

    public void Add(string field, string message) => found.TryAdd(field, message);

    public bool Any => found.Count > 0;

    public void Unless(bool fine, string field, string message)
    {
        if (!fine) Add(field, message);
    }

    /// <summary>INVALID_ARGUMENT carrying google.rpc.BadRequest, so a form can show each message beside its field.</summary>
    public void ThrowIfAny()
    {
        if (found.Count == 0) return;
        var bad = new BadRequest { FieldViolations = { found.Select(e => new BadRequest.Types.FieldViolation { Field = e.Key, Description = e.Value }) } };
        throw new Google.Rpc.Status
        {
            Code = (int)Code.InvalidArgument, Message = string.Join(" ", found.Values), Details = { Google.Protobuf.WellKnownTypes.Any.Pack(bad) },
        }.ToRpcException();
    }

    public static RpcException NotFound(string what) => new(new Grpc.Core.Status(StatusCode.NotFound, $"{what} not found."));
    public static RpcException Changed() => new(new Grpc.Core.Status(StatusCode.Aborted, "This was changed somewhere else after you opened it."));
    public static RpcException NotNow(string why) => new(new Grpc.Core.Status(StatusCode.FailedPrecondition, why));

    // What several records share.

    /// <summary>When something happened. Phones' clocks differ, so a few minutes ahead is let through.</summary>
    public DateTime Time(Timestamp? sent, string field, DateTime now, bool required = false)
    {
        if (sent is null)
        {
            if (required) Add(field, "Say when it was.");
            return now;
        }

        var at = sent.ToDateTime();
        Unless(at <= now + Feeding.Services.MedicationService.Ahead, field, "That time hasn't come yet.");
        Unless(at.Year >= 2000, field, "Check the date.");
        return at;
    }

    public Guid? ClientId(string sent)
    {
        if (sent.Length == 0) return null;
        if (Guid.TryParse(sent, out var id) && id != Guid.Empty) return id;
        Add("client_id", "Send a UUID.");
        return null;
    }

    public string? Notes(string sent, string? was, int max)
    {
        var notes = sent.Trim();
        Unless(notes.Length <= max || notes == was, "notes", $"Use {max} characters or fewer.");
        return notes.Length == 0 ? null : notes;
    }

    public (DateTime From, DateTime To) Range(Timestamp? from, Timestamp? to, DateTime now)
    {
        // Past now by what Time lets through.
        var end = to?.ToDateTime() ?? now.AddMinutes(6);
        var start = from?.ToDateTime() ?? (end.Year > 1 ? end.AddDays(-7) : end);
        Unless(start < end, "from", "Start before the end.");
        // An hour more, as the clocks may have gone back in them.
        Unless(end - start <= TimeSpan.FromDays(92) + TimeSpan.FromHours(1), "from", "Ask for 92 days or fewer.");
        ThrowIfAny();
        return (start, end);
    }
}
