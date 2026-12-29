using Feeding.Contracts.V1;
using Feeding.Data;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Feeding.Module.Api;

/// <summary>The baby's room now. Which of the house's sensors is the baby's is a setting. <see cref="RoomReadings"/> takes the readings.</summary>
[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Room)]
internal sealed class RoomGrpcService(Records records, IConfiguration configuration, IDbContextFactory<FeedingContext> contexts) : RoomService.RoomServiceBase
{
    /// <summary>Readings come every five minutes. Several missed, and it isn't "now".</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);

    public override async Task<GetRoomResponse> GetRoom(GetRoomRequest request, ServerCallContext context)
    {
        if (configuration.GetValue<int?>("Ecowitt:NurseryChannel") is not { } channel) return new() { State = RoomState.NoSensor };
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var last = await db.EnvironmentReadings.AsNoTracking().Where(r => r.Channel == channel).OrderByDescending(r => r.RecordedAt).FirstOrDefaultAsync(context.CancellationToken);
        if (last is null) return new() { State = RoomState.NoReading };
        var answer = new GetRoomResponse { State = records.Now - last.RecordedAt > Fresh ? RoomState.Old : RoomState.Ready, Sensor = last.SensorName, TemperatureC = (double)last.TemperatureCelsius, Time = last.RecordedAt.ToTimestamp() };
        if (last.HumidityPercent is { } humidity) answer.HumidityPercent = humidity;
        return answer;
    }
}
