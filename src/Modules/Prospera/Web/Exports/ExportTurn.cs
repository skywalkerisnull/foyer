namespace Prospera.Server.Web;

/// <summary>Lets as many exports run at a time as <see cref="ProsperaSettings.ExportsAtOnce"/> says, one unless it's changed: a few large ones at once would take more memory than the server has.</summary>
internal sealed class ExportTurn(ISettings settings)
{
    private readonly HomesInTurn turns = new(() => settings.Get(ProsperaSettings.ExportsAtOnce));

    /// <returns>The turn, to dispose of when the file is made; null when it didn't come in time. A large export takes a few seconds.</returns>
    public Task<IDisposable?> TakeAsync(CancellationToken ct) => turns.WaitAsync(settings.Get(ProsperaSettings.ExportsWait), ct);
}
