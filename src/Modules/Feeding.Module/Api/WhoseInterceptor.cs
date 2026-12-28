using Feeding.Contracts.V1;
using Feeding.Data;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>
/// Which child a call is about, settled before its method runs. A request with <c>baby_id</c> is about one, and nothing in it can then read
/// or write another's. One without is about none, and fails if it tries.
/// </summary>
internal sealed class WhoseInterceptor(IDbContextFactory<FeedingContext> contexts) : Interceptor
{
    public const string Field = "baby_id";

    /// <summary>What's shared by every child, or is about the children themselves. Any other request must have the field: a test looks.</summary>
    public static readonly IReadOnlySet<MessageDescriptor> AboutNoChild = new HashSet<MessageDescriptor>
    {
        ListBabiesRequest.Descriptor, CreateBabyRequest.Descriptor, DeleteBabyRequest.Descriptor, RestoreBabyRequest.Descriptor,
        ListFoodKindsRequest.Descriptor, DeleteFoodRequest.Descriptor, DeleteMealRequest.Descriptor, DeleteMedicineRequest.Descriptor,
        GetRecordsKeptRequest.Descriptor, ClearDeletedRequest.Descriptor, GetRoomRequest.Descriptor, ListRoomTemperaturesRequest.Descriptor, GetLumenRequest.Descriptor,
    };

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        using var whose = request is IMessage message && message.Descriptor.FindFieldByName(Field) is { } field
            ? WhoseRecords.Of(await OneAsync((int)field.Accessor.GetValue(message), context))
            : WhoseRecords.Nobody();
        try
        {
            return await continuation(request, context);
        }
        catch (ChildGoneException)
        {
            throw Problems.NotFound("Child");
        }
    }

    private async Task<int> OneAsync(int said, ServerCallContext context)
    {
        var (ct, problems) = (context.CancellationToken, new Problems());
        // A request that's all body has it there. In its address nothing reads it, and that isn't the same as nobody having said.
        if (said == 0 && context.GetHttpContext().Request.Query.Any(q => q.Key.Replace("_", "", StringComparison.Ordinal).Equals("babyId", StringComparison.OrdinalIgnoreCase) && q.Value != "0")) problems.Add(Field, "Say which child in the body, not in the address.");
        // Said in both, it has to be the same one.
        else if (said != 0 && context.GetHttpContext().Request.Query.Any(q => q.Key.Replace("_", "", StringComparison.Ordinal).Equals("babyId", StringComparison.OrdinalIgnoreCase) && q.Value.Any(v => v != $"{said}"))) problems.Add(Field, "The address says one child and the body another.");
        problems.ThrowIfAny();
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (said != 0) return await db.Babies.AnyAsync(b => b.Id == said, ct) ? said : throw Problems.NotFound("Child");
        // One who's been put away is still one it could have been about.
        if (await db.Babies.Select(b => b.Id).Take(2).ToListAsync(ct) is [var only]) return only;
        problems.Add(Field, "Say which child.");
        problems.ThrowIfAny();
        return 0;
    }
}
