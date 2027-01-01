using Foyer;

namespace Feeding.Module.Web;

/// <summary>The baby when the household moves (Foyer's ADR-0027): every record stays as it is. A camera or a room's sensor says nothing until it's set up in the new place, so that's all there is to say.</summary>
internal sealed class BabyMove(IFeatures features) : IMovesHome
{
    public string Module => "feeding";

    private bool Watches => features.On(Switches.Camera) || features.On(Switches.Room);

    public Task<MovingLook> LookAsync(HomeMove move, CancellationToken ct) =>
        Task.FromResult(new MovingLook(Watches ? [new("A camera or room sensor", "As you have it", "Quiet, until it’s set up there")] : [], ["Every feed, sleep and growth record"]));

    public Task SwitchAsync(HomeMove move, CancellationToken ct) => Task.CompletedTask;
    public Task TakeBackAsync(HomeMove move, CancellationToken ct) => Task.CompletedTask;
    public Task<bool> HasMovedAsync(HomeMove move, CancellationToken ct) => Task.FromResult(move.SwitchedAt is not null);

    public Task<IReadOnlyList<MovingNeed>> NeedsAsync(HomeMove move, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MovingNeed>>(Watches ? [new("A camera or room sensor, if you have one", "It answers again once it’s set up there", features.On(Switches.Camera) ? "/feeding/camera" : "/feeding")] : []);
}
