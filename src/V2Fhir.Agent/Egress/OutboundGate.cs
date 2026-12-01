using System.Text;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using V2Fhir.Core.Ingest;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Agent.Egress;

/// <summary>
/// The single path from this process to the Claude API.
/// <list type="number">
/// <item>Type level: the conversation can only be built from <see cref="Payload"/> objects (structural metadata, repository
/// text, allowlisted synthetic fixtures) plus the model's own replies. There is no API that accepts a raw string.</item>
/// <item>Transport level: the HttpClient given to the SDK runs <see cref="EgressScanHandler"/>, which refuses to send any
/// request whose body contains a value from the (non-allowlisted) message under analysis.</item>
/// </list>
/// </summary>
public sealed class OutboundGate : IDisposable
{
    private readonly AnthropicClient _client;
    private readonly HttpClient _http;
    private readonly AgentSettings _settings;
    private readonly List<BetaMessageParam> _messages = [];
    private string _system = string.Empty;

    /// <param name="sensitiveValues">Values that must never leave the process (from <see cref="SensitiveValues.FromMessage"/>).</param>
    /// <param name="innerHandler">Transport for tests (a fake handler); null = real network.</param>
    public OutboundGate(AgentSettings settings, IReadOnlySet<string> sensitiveValues, HttpMessageHandler? innerHandler = null)
    {
        _settings = settings;
        _http = new HttpClient(new EgressScanHandler(sensitiveValues, innerHandler ?? new HttpClientHandler()));
        _client = new AnthropicClient { ApiKey = settings.ApiKey, HttpClient = _http, MaxRetries = 2 };
    }

    public IReadOnlyList<BetaMessageParam> Messages => _messages;

    /// <summary>Starts the conversation. The system prompt is text written in this repository.</summary>
    public void Start(RepoText systemPrompt, IReadOnlyList<Payload> userContent)
    {
        _system = systemPrompt.Render();
        _messages.Clear();
        _messages.Add(new BetaUserMessageParam
        {
            Content = userContent.Select(p => (BetaContentBlockParam)new BetaTextBlockParam { Text = p.Render() }).ToList(),
        });
    }

    /// <summary>Echoes the model's reply into the conversation (its content originates from what we already sent).</summary>
    public void AddAssistant(BetaMessage reply)
    {
        List<BetaContentBlockParam> blocks = [];
        foreach (var b in reply.Content)
        {
            if (b.TryPickText(out var t)) blocks.Add(new BetaTextBlockParam { Text = t.Text });
            else if (b.TryPickThinking(out var th)) blocks.Add(new BetaThinkingBlockParam { Thinking = th.Thinking, Signature = th.Signature });
            else if (b.TryPickRedactedThinking(out var rt)) blocks.Add(new BetaRedactedThinkingBlockParam { Data = rt.Data });
            else if (b.TryPickToolUse(out var tu)) blocks.Add(new BetaToolUseBlockParam { ID = tu.ID, Name = tu.Name, Input = tu.Input });
        }

        _messages.Add(new BetaAssistantMessageParam { Content = blocks });
    }

    /// <summary>
    /// Adds the results of one turn's tool calls, all in one user message. Each result is a typed payload; an optional note
    /// (repository-defined text, e.g. a turn-budget reminder) follows the results in the same message.
    /// </summary>
    public void AddToolResults(IReadOnlyList<ToolOutcome> results, RepoText? note = null)
    {
        List<BetaContentBlockParam> content = [.. results.Select(r => (BetaContentBlockParam)new BetaToolResultBlockParam
        {
            ToolUseID = r.ToolUseId,
            Content = r.Payload.Render(),
            IsError = r.IsError,
        })];
        if (note is not null) content.Add(new BetaTextBlockParam { Text = note.Render() });
        _messages.Add(new BetaUserMessageParam { Content = content });
    }

    public Task<BetaMessage> Send(IReadOnlyList<BetaToolUnion> tools, CancellationToken ct = default) =>
        _client.Beta.Messages.Create(
            new MessageCreateParams
            {
                Model = _settings.Model,
                MaxTokens = 16000,
                System = _system,
                Messages = [.. _messages],
                Tools = tools.Count > 0 ? [.. tools] : null,
                OutputConfig = new BetaOutputConfig { Effort = _settings.Effort },

                // Automatic prompt caching: each turn re-sends the conversation, so the unchanged prefix is read from cache.
                CacheControl = new BetaCacheControlEphemeral(),
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
            },
            ct);

    public void Dispose()
    {
        _http.Dispose();
    }
}

/// <summary>A tool's result as a typed payload (errors are rendered from repository-defined text).</summary>
public sealed record ToolOutcome(string ToolUseId, Payload Payload, bool IsError);

/// <summary>Agent configuration. The API key comes from the environment only.</summary>
public sealed record AgentSettings(string ApiKey, string Model, Anthropic.Models.Beta.Messages.Effort Effort)
{
    public const string DefaultModel = "claude-sonnet-5-5";

    /// <summary>Returns settings with the effort for a task: medium for triage/explain, high for proposing code.</summary>
    public AgentSettings For(V2Fhir.Agent.AgentTask task) =>
        this with { Effort = task == V2Fhir.Agent.AgentTask.Propose ? Anthropic.Models.Beta.Messages.Effort.High : Anthropic.Models.Beta.Messages.Effort.Medium };
}



/// <summary>Transport-level check: refuses any outbound request whose body contains a sensitive value.</summary>
public sealed class EgressScanHandler(IReadOnlySet<string> sensitive, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is not null && sensitive.Count > 0)
        {
            var body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            // JSON may escape characters, so scan every decoded string in the body as well as the raw text.
            var decoded = DecodedStrings(body);
            if (sensitive.Any(v => body.Contains(v, StringComparison.Ordinal) || decoded.Contains(v, StringComparison.Ordinal)))
            {
                throw new EgressViolationException("outbound request contains a value from the message under analysis; request not sent");
            }

            // ReadAsStringAsync buffered the content; replace it so the inner handler can send it.
            var mediaType = request.Content.Headers.ContentType;
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = mediaType;
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static string DecodedStrings(string json)
    {
        var sb = new StringBuilder();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Walk(doc.RootElement, sb);
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON: the raw-text check above still applies.
        }

        return sb.ToString();

        static void Walk(System.Text.Json.JsonElement e, StringBuilder sb)
        {
            switch (e.ValueKind)
            {
                case System.Text.Json.JsonValueKind.String: sb.Append(e.GetString()).Append('\n'); break;
                case System.Text.Json.JsonValueKind.Array: foreach (var x in e.EnumerateArray()) Walk(x, sb); break;
                case System.Text.Json.JsonValueKind.Object: foreach (var p in e.EnumerateObject()) Walk(p.Value, sb); break;
            }
        }
    }
}

/// <summary>
/// Values that must not leave the process: every leaf of 4+ characters of a non-allowlisted message, except values that are
/// provably not patient data and would otherwise block legitimate repository content:
/// <list type="bullet">
/// <item>MSH envelope fields naming systems and encodings (MSH-1..6, 9, 11, 12, 15..18); MSH-7 and MSH-10 stay sensitive;</item>
/// <item>public HL7 vocabulary: codes in HL7 Terminology v2 tables (e.g. "Internet");</item>
/// <item>the site's own assigning-authority namespace ids from the site profile (e.g. "EXHOSP").</item>
/// </list>
/// </summary>
public static class SensitiveValues
{
    private static readonly HashSet<int> MshEnvelope = [1, 2, 3, 4, 5, 6, 9, 11, 12, 15, 16, 17, 18];

    public static IReadOnlySet<string> FromMessage(byte[]? message, V2Fhir.Core.Config.SiteProfile? profile = null)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (message is null)
        {
            return set;
        }

        var siteIds = (profile?.IdentifierSystems ?? []).SelectMany(r => new[] { r.NamespaceId, r.UniversalId }).OfType<string>().ToHashSet(StringComparer.Ordinal);

        foreach (var raw in MessageSplitter.Split(message, Encoding.UTF8))
        {
            V2Message m;
            try
            {
                m = V2Parser.Parse(raw.Text, raw.Charset).Message;
            }
            catch (V2ParseException)
            {
                // Unparseable: protect every token conservatively.
                foreach (var tok in raw.Text.Split(['|', '^', '~', '&', '\r', '\n']).Where(t => t.Trim().Length >= 4))
                {
                    set.Add(tok.Trim());
                }

                continue;
            }

            foreach (var (pos, v) in m.PopulatedLeaves())
            {
                if (v.Text is not { } t || t.Trim().Length < 4) continue;
                var value = t.Trim();
                if (pos.Segment == "MSH" && MshEnvelope.Contains(pos.Field)) continue;
                if (siteIds.Contains(value) || V2Fhir.Core.Terminology.CodingSystems.IsAnyV2Code(value)) continue;
                set.Add(value);
            }
        }

        return set;
    }
}
