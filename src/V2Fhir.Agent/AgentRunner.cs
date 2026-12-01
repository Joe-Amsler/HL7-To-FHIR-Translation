using Anthropic.Models.Beta.Messages;
using V2Fhir.Agent.Egress;

namespace V2Fhir.Agent;

public enum AgentTask
{
    Triage,
    Explain,
    Propose,
}

public sealed record AgentResult(string StopReason, int Turns, IReadOnlyList<string> Files, string FinalText, long InputTokens, long OutputTokens, IReadOnlyList<string> Models);

/// <summary>
/// Manual tool loop on the Messages API: send → run requested local tools → send results → … until the model stops.
/// All traffic goes through <see cref="OutboundGate"/>.
/// </summary>
public sealed class AgentRunner(OutboundGate gate, AgentTools tools, string proposalDir, int maxTurns = 6, Action<string>? progress = null)
{
    // Tool arguments worth showing: repository paths, IG map ids, fixture names. Never tool results or proposal text.
    private static readonly string[] ShownArgs = ["path", "id", "name", "title"];

    public async Task<AgentResult> Run(AgentTask task, string? focus, IReadOnlyList<Payload> extraContext, CancellationToken ct = default)
    {
        // Triage and explain get all the context they need up front and answer in ONE call with no tools; only propose,
        // which must read code, runs a (budgeted) tool loop.
        var useTools = task == AgentTask.Propose;
        var turns = useTools ? maxTurns : 1;
        var definitions = useTools ? tools.Definitions : [];
        List<Payload> user = [RepoText.FromCode("task", TaskText(task, focus, turns)), .. extraContext];
        gate.Start(RepoText.FromCode("system", SystemPrompt), user);

        var finalText = string.Empty;
        long inTokens = 0, outTokens = 0;
        var models = new List<string>();
        var stop = "max_turns";
        var turn = 0;
        while (++turn <= turns)
        {
            var started = DateTime.UtcNow;
            progress?.Invoke($"turn {turn}/{turns}: waiting for Claude...");
            var reply = await gate.Send(definitions, ct).ConfigureAwait(false);
            gate.AddAssistant(reply);
            inTokens += reply.Usage.InputTokens;
            outTokens += reply.Usage.OutputTokens;
            var text = string.Join("\n", reply.Content.Select(b => b.TryPickText(out var t) ? t.Text : null).Where(t => t is not null));
            if (text.Length > 0) finalText = text;
            stop = StopReasonOf(reply);
            var servedBy = reply.Model.ToString().Trim('"'); // the model that actually answered (may differ after a refusal fallback)
            if (!models.Contains(servedBy)) models.Add(servedBy);

            var calls = reply.Content.Select(b => b.TryPickToolUse(out var tu) ? tu : null).OfType<BetaToolUseBlock>().ToList();
            progress?.Invoke($"turn {turn}: {servedBy}, {stop} in {(DateTime.UtcNow - started).TotalSeconds:F0}s, tokens in {reply.Usage.InputTokens:N0} / out {reply.Usage.OutputTokens:N0} (total in {inTokens:N0} / out {outTokens:N0})"
                + (calls.Count > 0 ? "; tools: " + string.Join(", ", calls.Select(Describe)) : string.Empty));

            if (stop is "tool_use" && calls.Count > 0)
            {
                var results = calls.Select(tools.Run).ToList();
                foreach (var r in results.Where(r => r.IsError)) progress?.Invoke($"  tool error returned to the model: {r.Payload.Render().Split('\n')[^1]}");
                var left = turns - turn;
                gate.AddToolResults(results, left switch
                {
                    1 => RepoText.FromCode("budget", "Budget: this is your LAST turn. Call submit_proposal now with what you have."),
                    2 => RepoText.FromCode("budget", "Budget: 2 turns left. Stop reading and prepare your submission."),
                    _ => null,
                });
                if (tools.Submitted) progress?.Invoke("  proposal submitted");
                continue;
            }

            break; // end_turn, max_tokens, refusal...: stop and keep what was produced
        }

        if (turn > turns)
        {
            turn = turns;
            progress?.Invoke($"stopped after {turns} turns without a final answer (raise --max-turns to allow more)");
        }

        // Always leave something to review: the model's last text, or a note that there was none.
        if (!tools.Submitted)
        {
            Directory.CreateDirectory(proposalDir);
            var path = Path.Combine(proposalDir, $"{DateTime.UtcNow:yyyyMMddTHHmmssZ}-{task.ToString().ToLowerInvariant()}.md");
            var body = finalText.Length > 0 ? finalText : $"(The agent stopped with '{stop}' before writing an answer.)";
            await File.WriteAllTextAsync(path, body, ct).ConfigureAwait(false);
            tools.WrittenFiles.Add(path);
        }

        return new AgentResult(stop, turn, tools.WrittenFiles, finalText, inTokens, outTokens, models);
    }

    private static string Describe(BetaToolUseBlock call)
    {
        var args = ShownArgs.Where(call.Input.ContainsKey).Select(a => call.Input[a].ToString()).ToList();
        return args.Count > 0 ? $"{call.Name}({string.Join(", ", args)})" : call.Name;
    }

    /// <summary>Wire value of stop_reason ("tool_use", "end_turn", ...). The SDK enum wrapper's ToString() is its JSON form.</summary>
    internal static string StopReasonOf(BetaMessage reply)
    {
        // ToString() yields the JSON literal, e.g. "\"tool_use\""; stop reasons are plain words, so trimming quotes is exact.
        return reply.StopReason is { } sr ? sr.ToString().Trim('"') : "unknown";
    }

    internal const string SystemPrompt = """
        You help maintain a deterministic C# translator from HL7 v2 to FHIR R4 that follows the HL7 Version 2 to FHIR
        Implementation Guide 1.0.0. You never translate patient data yourself: the translator is plain code, and your output is
        advice and proposed code changes that a human reviews and commits.

        What you receive is structural only: positions such as PID[1]-11[2].5.1, statuses, v2 data types, value lengths,
        value shapes (A = letters, 9 = digits, x = other, runs collapsed), issue codes, and which IG maps cover a field. You
        will not see field values from real messages, and you should not ask for them. Synthetic test fixtures are available
        through tools when you need concrete examples.

        Ground every mapping statement in the IG rows you are given (or, when proposing, those you read) and cite the
        ConceptMap id. Deviations from the IG are recorded in docs/mapping-decisions.md (you get its index); if a proposal
        deviates from the IG, say so and add a decision entry to the diff. Be concise: the reader is an experienced HL7 v2
        integration engineer.

        Rules your proposals must keep: never invent data (a required FHIR element with no source follows the IG or is
        reported), never silently drop data (every consumed position is claimed, others stay Unmapped), keep site-specific
        behaviour in the site profile, keep output deterministic, and add tests for every change (unit tests in
        tests/V2Fhir.Core.Tests and/or a synthetic golden fixture in tests/V2Fhir.Golden.Tests/testdata).

        """;

    private static string TaskText(AgentTask task, string? focus, int turns) => task switch
    {
        AgentTask.Triage => """
            Task: triage this translation report. Everything you need is below (the report's problems, the IG rows for those
            fields, and the decision index); there are no tools. Answer in Markdown: group the errors, warnings and unmapped
            positions by likely root cause (sender data problem, site configuration gap, mapping not implemented yet, or IG
            limitation), say which block the message, and list next steps in priority order. Do not propose code.
            """,
        AgentTask.Explain => $"""
            Task: explain the unmapped positions {(focus is null ? "in this report" : $"for {focus}")}. Everything you need is
            below; there are no tools. Answer in Markdown: what the v2 field means, what the IG 1.0.0 rows say (or that it is
            site-defined, for Z-segments), the options (map, ignore with a reason in the site profile, or defer) and your
            recommendation.
            """,
        AgentTask.Propose => $"""
            Task: propose a mapping change for {focus ?? "the most important unmapped position in this report"}. The report's
            problems, the relevant IG rows and the decision index are below. You have a budget of {turns} turns: read only the
            mapper file(s) you need (e.g. src/V2Fhir.Core/Mapping/Segments/PidMapper.cs), then call submit_proposal with a
            unified diff of the change, a unified diff adding tests, and a short summary citing the IG rows.
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(task)),
    };
}
