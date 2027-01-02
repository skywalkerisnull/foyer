using System.Globalization;
using System.Security.Claims;
using Google.Rpc;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Potager.Data;
using Status = Grpc.Core.Status;

namespace Potager.Api;

/// <summary>Everything wrong with what was sent, by field, so a form can say each beside its own box.</summary>
internal sealed class Problems
{
    /// <summary>Of an id that's taken and can't be seen: it's another home's, and nothing is said of whose.</summary>
    public const string NotItsOwn = "That isn't an id of its own.";

    private readonly Dictionary<string, string> found = [];

    /// <summary>What goes before each field, for one of many: "packets[2].".</summary>
    public string In { get; set; } = "";

    public void Add(string field, string says) => found.TryAdd(In + field, says);

    public void Check(bool good, string field, string says)
    {
        if (!good) Add(field, says);
    }

    public string Text(string value, string field, int most, string? required = null)
    {
        var text = value.Trim();
        if (text.Length == 0 && required is not null) Add(field, required);
        Check(text.Length <= most, field, $"Keep it to {most} characters.");
        return text;
    }

    /// <summary>A name as it's written and as it's compared.</summary>
    public (string Name, string Key) Name(string value, string required) => Tidy(Text(value, "name", 60, required));

    public static (string Name, string Key) Tidy(string text)
    {
        var name = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (name, name.ToLowerInvariant());
    }

    /// <summary>Zero is "not said".</summary>
    public short? Number(int value, string field, int most)
    {
        Check(value >= 0 && value <= most, field, $"Between 1 and {most}, or leave it empty.");
        return value is > 0 && value <= most ? (short)value : null;
    }

    public DateOnly? Day(string value, string field)
    {
        if (value.Length == 0) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and < 2200) return day;
        Add(field, "Give a date.");
        return null;
    }

    /// <summary>Today, or a day before it.</summary>
    public DateOnly? Past(string value, DateOnly today)
    {
        var day = Day(value, "on");
        Check(!(day > today), "on", "That day hasn't come yet.");
        return day;
    }

    public void Throw()
    {
        if (found.Count == 0) return;
        var bad = new BadRequest();
        bad.FieldViolations.AddRange(found.Select(e => new BadRequest.Types.FieldViolation { Field = e.Key, Description = e.Value }));
        throw new Google.Rpc.Status { Code = (int)Code.InvalidArgument, Message = string.Join(" ", found.Values), Details = { Google.Protobuf.WellKnownTypes.Any.Pack(bad) } }.ToRpcException();
    }

    public static void Throw(string field, string says)
    {
        var one = new Problems();
        one.Add(field, says);
        one.Throw();
    }
}

/// <summary>Which state of something a change was drawn from.</summary>
internal static class Revisions
{
    public const string Changed = "Someone changed this while you had it open. Look at it as it is now, then save again if yours is still right.";

    /// <summary>To the microsecond, as it's stored, so what's answered now and what's read later are the same revision.</summary>
    public static DateTimeOffset At(DateTimeOffset now) => new(now.UtcTicks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    public static string Of(DateTimeOffset at) => (at.UtcTicks / TimeSpan.TicksPerMicrosecond).ToString(CultureInfo.InvariantCulture);
}

internal static class Rpc
{
    public static RpcException NotFound(string what) => new(new Status(StatusCode.NotFound, $"{what} not found."));
    /// <summary>Not a mistake in what was sent, so a phone's queue keeps it (<see cref="Web.Later"/>).</summary>
    public static RpcException Off(string feature) => new(new Status(StatusCode.FailedPrecondition, Switches.Says(feature)));
    public static Guid Id(string id, string what) => Guid.TryParse(id, out var guid) ? guid : throw NotFound(what);
    public static string Day(this DateOnly? day) => day is { } d ? Day(d) : "";
    public static string Day(this DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static ClaimsPrincipal User(this ServerCallContext context) => context.GetHttpContext().User;

    /// <summary>Saves, and says so of the name when another has just taken it, or of the whole thing when it's just been removed.</summary>
    public static async Task SaveNamedAsync(this DbContext db, string what, string name, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw NotFound(what);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            Problems.Throw("name", $"There's already one called {name}.");
        }
    }

    /// <summary>Saves, when what it points at could have been removed a moment ago.</summary>
    public static async Task SaveLinkedAsync(this DbContext db, string field, string says, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            Problems.Throw(field, says);
        }
    }
}

/// <summary>Who is asking, and the names of those who did things here before.</summary>
public sealed class Gardeners(IPeople people)
{
    /// <summary>Null for a sign-in Foyer hasn't linked to anyone yet.</summary>
    public async Task<Guid?> WhoAsync(ClaimsPrincipal user, CancellationToken ct) => (await people.MeAsync(user, ct))?.Id;

    public Task<HomePeople> EveryoneAsync(CancellationToken ct) => people.AllAsync(ct);
}
