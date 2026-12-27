namespace Feeding.Services.Lumen;

/// <summary>
/// Binds the <c>Lumen:LiteLlm</c> configuration section. The app talks ONLY to
/// the LiteLLM gateway (ADR-0001); the base URL + key never reach the browser.
/// </summary>
public sealed class LiteLlmOptions
{
    public const string SectionName = "Lumen:LiteLlm";

    /// <summary>Gateway base URL, e.g. <c>http://litellm:4000</c> (Docker network).</summary>
    public string BaseUrl { get; set; } = "http://litellm:4000";

    /// <summary>LiteLLM master/virtual key sent as a Bearer token.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Default model alias used when a conversation doesn't pin one.</summary>
    public string DefaultModel { get; set; } = "lumen-mock";

    /// <summary>
    /// Model aliases that support tool/function calling. Aliases NOT listed here
    /// get the seeded-context fallback (no tools) per ADR-0002. The mock model is
    /// deliberately absent.
    /// </summary>
    public List<string> ToolCapableModels { get; set; } = new() { "deepseek" };

    /// <summary>Upper bound on completion tokens per turn. Generous so the folded
    /// working (after &lt;&lt;DETAILS&gt;&gt;) isn't truncated; the answer comes first so it's
    /// safe regardless.
    /// <para>
    /// MUST stay well clear of the visible-answer need, because `deepseek-v4-flash`
    /// is a REASONING model and its reasoning tokens are billed against this same
    /// cap before a single visible character is emitted. Measured share on real
    /// analytical prompts: 54–100%. At the old 2048 a heavy prompt was observed
    /// spending all 2048 on reasoning and returning EMPTY content with
    /// finish_reason "length" — which then tripped <see cref="MaxContinuations"/>
    /// re-requests off an empty partial. This is a cap, not a reservation: unused
    /// headroom costs nothing, so it is set to the model's 8192 ceiling.
    /// </para></summary>
    public int MaxTokens { get; set; } = 8192;

    /// <summary>Max tool-call iterations per turn (loop/cost guard, ADR-0002).
    /// Higher = the model can gather more data across rounds before answering.</summary>
    public int MaxToolIterations { get; set; } = 6;

    /// <summary>Max truncation-recovery re-requests per turn. When a reply hits the
    /// token cap (finish_reason "length") it's continued from its partial output, up
    /// to this many times (cost guard). 0 disables auto-continue.</summary>
    public int MaxContinuations { get; set; } = 3;

    public bool IsToolCapable(string model) =>
        ToolCapableModels.Any(m => string.Equals(m, model, StringComparison.OrdinalIgnoreCase));
}
