using Anthropic.Models.Beta.Messages;
using V2Fhir.Agent.Egress;

namespace V2Fhir.Agent;

public enum AgentTask
{
    Triage,
    Explain,
    Propose,
}

public sealed record AgentResult(string StopReason, int Turns, IReadOnlyList<string> Files, string FinalText, long InputTokens, long OutputTokens);

/// <summary>
/// Manual tool loop on the Messages API: send → run requested local tools → send results → … until the model stops.
/// All traffic goes through <see cref="OutboundGate"/>.
/// </summary>
public sealed class AgentRunner(OutboundGate gate, AgentTools tools, string proposalDir, int maxTurns = 12, Action<string>? progress = null)
{
    // Tool arguments worth showing: repository paths, IG map ids, fixture names. Never tool results or proposal text.
    private static readonly string[] ShownArgs = ["path", "id", "name", "title"];

    public async Task<AgentResult> Run(AgentTask task, string? focus, IReadOnlyList<Payload> extraContext, CancellationToken ct = default)
    {
        List<Payload> user = [RepoText.FromCode("task", TaskText(task, focus)), .. extraContext];
        gate.Start(RepoText.FromCode("system", SystemPrompt), user);

        var finalText = string.Empty;
        long inTokens = 0, outTokens = 0;
        var stop = "max_turns";
        var turn = 0;
        while (++turn <= maxTurns)
        {
            var started = DateTime.UtcNow;
            progress?.Invoke($"turn {turn}/{maxTurns}: waiting for Claude...");
            var reply = await gate.Send(tools.Definitions, ct).ConfigureAwait(false);
            gate.AddAssistant(reply);
            inTokens += reply.Usage.InputTokens;
            outTokens += reply.Usage.OutputTokens;
            var text = string.Join("\n", reply.Content.Select(b => b.TryPickText(out var t) ? t.Text : null).Where(t => t is not null));
            if (text.Length > 0) finalText = text;
            stop = StopReasonOf(reply);

            var calls = reply.Content.Select(b => b.TryPickToolUse(out var tu) ? tu : null).OfType<BetaToolUseBlock>().ToList();
            progress?.Invoke($"turn {turn}: {stop} in {(DateTime.UtcNow - started).TotalSeconds:F0}s, tokens in {reply.Usage.InputTokens:N0} / out {reply.Usage.OutputTokens:N0} (total in {inTokens:N0} / out {outTokens:N0})"
                + (calls.Count > 0 ? "; tools: " + string.Join(", ", calls.Select(Describe)) : string.Empty));

            if (stop is "tool_use" && calls.Count > 0)
            {
                var results = calls.Select(tools.Run).ToList();
                foreach (var r in results.Where(r => r.IsError)) progress?.Invoke($"  tool error returned to the model: {r.Payload.Render().Split('\n')[^1]}");
                gate.AddToolResults(results);
                if (tools.Submitted) progress?.Invoke("  proposal submitted");
                continue;
            }

            break; // end_turn, max_tokens, refusal...: stop and keep what was produced
        }

        if (turn > maxTurns)
        {
            turn = maxTurns;
            progress?.Invoke($"stopped after {maxTurns} turns without a final answer (raise --max-turns to allow more)");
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

        return new AgentResult(stop, turn, tools.WrittenFiles, finalText, inTokens, outTokens);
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

        Ground every mapping statement in the IG: read the relevant ConceptMap with read_ig_map and the current mapper with
        read_repo_file, and cite the ConceptMap id. Project rules are in CLAUDE.md and every deviation from the IG is in
        docs/mapping-decisions.md; read them before proposing a change, and if your proposal deviates from the IG, say so and
        add a decision entry to the diff.

        Rules your proposals must keep: never invent data (a required FHIR element with no source follows the IG or is
        reported), never silently drop data (every consumed position is claimed, others stay Unmapped), keep site-specific
        behaviour in the site profile, keep output deterministic, and add tests for every change (unit tests in
        tests/V2Fhir.Core.Tests and/or a synthetic golden fixture in tests/V2Fhir.Golden.Tests/testdata).

        When you are done, call submit_proposal once with a reviewer-facing summary (and diffs when you propose a change).
        """;

    private static string TaskText(AgentTask task, string? focus) => task switch
    {
        AgentTask.Triage => """
            Task: triage this translation report. Group the errors, warnings and unmapped positions by likely root cause
            (sender data problem, site configuration gap, missing mapping in this translator, or IG limitation), say which
            ones block the message, and list concrete next steps in priority order. Do not propose code yet.
            """,
        AgentTask.Explain => $"""
            Task: explain the unmapped positions {(focus is null ? "in this report" : $"for {focus}")}: what the v2 field
            means, what the IG 1.0.0 says about it (or that it is site-defined, for Z-segments), and the options for
            handling it (map, ignore with a reason in the site profile, or defer), with your recommendation.
            """,
        AgentTask.Propose => $"""
            Task: propose a mapping change for {focus ?? "the most important unmapped position in this report"}. Read the IG
            ConceptMap and the current mapper first. Submit a unified diff of the code or site-profile change and a unified
            diff adding tests, plus a summary that cites the IG rows and any deviation.
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(task)),
    };
}
