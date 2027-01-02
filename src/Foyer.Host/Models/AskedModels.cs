using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Parts;

namespace Foyer.Host.Models;

/// <summary>What's the same wherever a part asks from: who's asking, and reading what comes back.</summary>
internal abstract class AskedModels(ModuleSet modules, IHttpContextAccessor accessor) : IModels
{
    protected abstract Task<ModelState> StateAsync(string use, bool alone, CancellationToken ct);
    protected abstract Task<ModelAnswer<string>> SendAsync(Question question, CancellationToken ct);
    protected abstract Task<ModelAnswer<string>> ShowAsync(Question question, CancellationToken ct);

    public Task<ModelState> StateAsync(string use, CancellationToken ct)
    {
        IsAUse(use);
        return NotFor(out var alone) is { } why ? Task.FromResult(new ModelState(null, why)) : StateAsync(use, alone, ct);
    }

    public Task<ModelAnswer<string>> AskAsync(string use, ModelQuestion question, CancellationToken ct) => AskAsync(use, question, null, ct);

    public async Task<ModelAnswer<T>> AskAsync<T>(string use, ModelQuestion question, CancellationToken ct) where T : class
    {
        StrictJson.CheckCanAsk<T>();
        var said = await AskAsync(use, question, StrictJson.SchemaOf<T>(), ct);
        return said.Value is not { } text ? new(null, said.SentTo, said.Why) : StrictJson.Read<T>(text) is { } value ? new(value, said.SentTo, null) : new(null, said.SentTo, NoAnswer.Unreadable);
    }

    public Task<ModelAnswer<string>> PreviewAsync<T>(string use, ModelQuestion question, CancellationToken ct) where T : class
    {
        StrictJson.CheckCanAsk<T>();
        return PutAsync(use, question, StrictJson.SchemaOf<T>(), ShowAsync, ct);
    }

    private Task<ModelAnswer<string>> AskAsync(string use, ModelQuestion question, string? schema, CancellationToken ct) => PutAsync(use, question, schema, SendAsync, ct);

    private Task<ModelAnswer<string>> PutAsync(string use, ModelQuestion question, string? schema, Func<Question, CancellationToken, Task<ModelAnswer<string>>> put, CancellationToken ct)
    {
        IsAUse(use);
        if (question.Pictures.Count > 0)
        {
            if (!modules.ModelUses.First(u => u.Id == use).Pictures) throw new ArgumentException($"'{use}' doesn't say it sends pictures.", nameof(question));
            if (question.Pictures.Any(p => !p.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))) throw new ArgumentException("A picture is sent as a JPEG.", nameof(question));
            if (question.Pictures.Sum(p => (long)p.Length) > ModelQuestion.MostPictures) throw new ArgumentException("That's more picture than can be sent.", nameof(question));
        }

        return NotFor(out var alone) is { } why ? Task.FromResult(new ModelAnswer<string>(null, null, why))
            : put(new(use, question.Instructions, question.Text, question.Hiding?.Kind ?? "", question.Hiding is { } hiding ? [.. hiding.Names] : null, question.Longest, schema, alone) { Pictures = question.Pictures.Count > 0 ? [.. question.Pictures] : null }, ct);
    }

    private void IsAUse(string use)
    {
        if (modules.ModelUses.FirstOrDefault(u => u.Id == use && !ModuleSet.IsChat(u)) is not { } its) throw new ArgumentException($"No part lists '{use}' among its Models.", nameof(use));
        var part = ModuleSet.PartOf(its);
        if (modules.Here.All(m => m.Info.Id != part)) throw new ArgumentException($"'{use}' is for {part}, which isn't in this container.", nameof(use));
        // Every part is trusted code, so this only catches a mistake. Where the address is nobody's, a search or something in the background, there's no telling.
        if (accessor.HttpContext is { } http && PartGate.PartOf(http.Request.Path, modules) is { } asking && asking != part) throw new ArgumentException($"'{use}' is {part}'s, and {asking} is asking.", nameof(use));
    }

    /// <summary>Whether whoever is asking may have no answer, and else whether nobody is.</summary>
    private NoAnswer? NotFor(out bool alone)
    {
        var http = accessor.HttpContext;
        alone = http is null;
        if (http is null) return null;
        // A tool Lumen or an assistant is using runs as the person, with this beside it. Nobody gains by saying it when it isn't so.
        if (http.User.IsAssistant() || http.Items.ContainsKey(AssistantCall.Item) || http.Request.Headers.ContainsKey(AssistantCall.Header)) return NoAnswer.NotForAssistants;
        return http.User.IsMember() ? null : NoAnswer.NobodyAsking;
    }
}

/// <summary>In the front, which has the gateway.</summary>
internal sealed class ModelsHere(ModelDesk desk, ModuleSet modules, IHttpContextAccessor accessor) : AskedModels(modules, accessor)
{
    protected override Task<ModelState> StateAsync(string use, bool alone, CancellationToken ct) => desk.StateAsync(use, alone, ct);
    protected override Task<ModelAnswer<string>> SendAsync(Question question, CancellationToken ct) => desk.AskAsync(question, ct);
    protected override Task<ModelAnswer<string>> ShowAsync(Question question, CancellationToken ct) => desk.ShowAsync(question, ct);
}

/// <summary>In a part's own container, which has neither the gateway nor its key: the front is asked (<see cref="ModelsSetup.MapModelsDoor"/>).</summary>
internal sealed partial class ModelsAtFront(IHttpClientFactory clients, ModelProof proof, OwnCall own, IConfiguration configuration, ISettings settings, ModuleSet modules, IHttpContextAccessor accessor, ILogger<ModelsAtFront> log) : AskedModels(modules, accessor)
{
    public const string Client = "foyer-models";

    protected override async Task<ModelState> StateAsync(string use, bool alone, CancellationToken ct) =>
        await PutAsync<ModelState>(ModelsSetup.State, new(use, "", "", "", null, 1, null, alone), ct) ?? new(null, NoAnswer.NotAnswering);

    protected override async Task<ModelAnswer<string>> SendAsync(Question question, CancellationToken ct) =>
        ModelDesk.IsTooLong(question, settings) ? new(null, null, NoAnswer.TooLong) : await PutAsync<ModelAnswer<string>>(ModelsSetup.Ask, question, ct) ?? new(null, null, NoAnswer.NotAnswering);

    protected override async Task<ModelAnswer<string>> ShowAsync(Question question, CancellationToken ct) =>
        ModelDesk.IsTooLong(question, settings) ? new(null, null, NoAnswer.TooLong) : await PutAsync<ModelAnswer<string>>(ModelsSetup.Show, question, ct) ?? new(null, null, NoAnswer.NotAnswering);

    private async Task<T?> PutAsync<T>(string path, Question question, CancellationToken ct) where T : class
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(question, JsonSerializerOptions.Web);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(configuration.FrontAddress(), path)) { Content = new ByteArrayContent(body) { Headers = { ContentType = new("application/json") } } };
            request.Headers.Add(ModelProof.Header, proof.Make(path, body));
            request.Headers.Add(OwnCall.Header, own.Word());
            using var response = await clients.CreateClient(Client).SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<T>(ct);
            NoFront(log, question.Use, ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            NoFront(log, question.Use, e.GetType().Name);
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The front didn't take a question for {Use}: {Why}")]
    private static partial void NoFront(ILogger log, string use, string why);
}
