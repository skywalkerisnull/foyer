namespace Foyer;

/// <summary>
/// What a part adds to Lumen (ADR-0011), on its <see cref="IModule"/>: only a part with it, and with tools, can be turned on there. Everything in it may be left as it is.
/// Where the part has a permission called "{part}.lumen", only those who have it are answered from here.
/// It's used in the front, wherever the part runs, so it uses only what <see cref="IModule.AddClient"/> adds.
/// </summary>
public interface ILumen
{
    /// <summary>What Lumen should know and keep to here, besides <see cref="IModule.ToolsGuide"/>, which it's given too.</summary>
    string? LumenGuide => null;

    /// <summary>Two or three things worth asking, as someone would say them.</summary>
    IReadOnlyList<string> Questions => [];

    /// <summary>The names that never go to the model, such as a child's. Asked before each answer, as the person asking. When it can't be had nothing is sent, and there's no answer until it can.</summary>
    Task<Hidden?> HidingAsync(IServiceProvider services, CancellationToken ct) => Task.FromResult<Hidden?>(null);
}

/// <summary>Names a model is never told. Foyer swaps each for something like "mise-child-1", however it's spelt, and puts it back in what comes from the model.</summary>
/// <param name="Kind">What they are, in one lower-case word: "child".</param>
public sealed record Hidden(string Kind, IReadOnlyCollection<string> Names);
