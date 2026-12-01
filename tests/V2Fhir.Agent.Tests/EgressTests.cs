using System.Net;
using System.Text;
using V2Fhir.Agent;
using V2Fhir.Agent.Egress;
using V2Fhir.Core.Pipeline;
using V2Fhir.Core.Report;

namespace V2Fhir.Agent.Tests;

/// <summary>
/// Data-safety tests for the agent layer. They run the real agent loop against a fake HTTP transport (no API key, no
/// network) and inspect exactly the bytes that would have been sent to the Claude API.
/// </summary>
public sealed class EgressTests : IDisposable
{
    private static readonly string Repo = RepoRoot();
    private static readonly string TestData = Path.Combine(Repo, "tests", "V2Fhir.Golden.Tests", "testdata");
    private readonly string _proposals = Path.Combine(Path.GetTempPath(), "v2fhir-agent-tests-" + Guid.NewGuid().ToString("N"));

    // A message that is NOT in the allowlist, with distinctive values standing in for real patient data.
    private const string PrivateMessage =
        "MSH|^~\\&|EXADT|EXFAC|EXRECV|EXRECVFAC|20260403111700-0400||ADT^A01^ADT_A01|PRIVCTRL9931|P|2.5.1\r"
        + "EVN|A01|20260403111600-0400\r"
        + "PID|1||QZMRN884213^^^EXHOSP^MR||ZORVATH^QUELLINE^^^^^L||19731122|F|||77 HIDDENBROOK LANE^^VELMORE^MA^02999^USA^H||^PRN^PH^^^617^5559876~^NET^Internet^quelline.z@private.test\r"
        + "PV1|1|I|7NORTH^712^B^EXFAC||||XDOC55^PRIVDOC^WENDELL^^^DR^^^EXDOC||||||||||||VQ77123^^^EXVISIT^VN\r"
        + "ZPI|1|SECRETPHARMACY GROVE\r";

    [Fact]
    public async Task Full_agent_run_on_a_private_message_sends_no_field_values()
    {
        var bytes = Encoding.UTF8.GetBytes(PrivateMessage);
        Assert.Null(SyntheticCorpus.Load(TestData).Names().FirstOrDefault(n => SyntheticCorpus.Sha256(File.ReadAllBytes(Path.Combine(TestData, n))) == SyntheticCorpus.Sha256(bytes)));

        var (report, shapes) = Translate(bytes);
        var fake = new FakeClaude(
            ToolUse("read_repo_file", """{"path":"docs/mapping-decisions.md"}"""),
            ToolUse("get_report", "{}"),
            ToolUse("read_ig_map", """{"id":"segment-pid-to-patient"}"""),
            ToolUse("read_synthetic_fixture", """{"name":"adt_a01/full.hl7"}"""),
            ToolUse("submit_proposal", """{"title":"triage","summary_markdown":"ok"}"""),
            EndTurn("done"));

        var result = await RunAgent(bytes, report, shapes, fake);

        Assert.Equal("end_turn", result.StopReason);
        Assert.Equal(6, fake.Bodies.Count);
        var sent = string.Join("\n", fake.Bodies);
        var sensitive = SensitiveValues.FromMessage(bytes, Profile());
        Assert.Contains("ZORVATH", sensitive);
        Assert.Contains("QZMRN884213", sensitive);
        Assert.Contains("20260403111700-0400", sensitive); // MSH-7 stays sensitive
        Assert.DoesNotContain("EXHOSP", sensitive);         // site namespace id: not patient data
        Assert.DoesNotContain("Internet", sensitive);       // HL7 vocabulary
        Assert.NotEmpty(sensitive);
        Assert.All(sensitive, v => Assert.DoesNotContain(v, sent, StringComparison.Ordinal));

        // ...while structure and repository content did go out.
        Assert.Contains("mappedPositionsNotListed", sent, StringComparison.Ordinal);
        Assert.Contains("shape", sent, StringComparison.Ordinal); // value shapes (A9, AxA...) are sent instead of values
        Assert.Contains("MD-002", sent, StringComparison.Ordinal);
        Assert.Contains("TESTPATIENT", sent, StringComparison.Ordinal); // from the allowlisted synthetic fixture
    }

    [Fact]
    public async Task Transport_scanner_blocks_a_request_containing_a_sensitive_value_before_it_is_sent()
    {
        var fake = new FakeClaude(EndTurn("never"));
        using var gate = new OutboundGate(Settings(), new HashSet<string> { "ZORVATH" }, fake);
        gate.Start(RepoText.FromCode("system", "s"), [RepoText.FromCode("leak", "the patient is ZORVATH")]);

        await Assert.ThrowsAsync<EgressViolationException>(() => gate.Send([], TestContext.Current.CancellationToken));
        Assert.Empty(fake.Bodies);
    }

    [Fact]
    public void Tampered_report_with_values_in_structural_fields_is_refused()
    {
        var (report, _) = Translate(Encoding.UTF8.GetBytes(PrivateMessage));
        var json = report.ToJson().Replace("\"PID[1]-5[1].1.1\"", "\"ZORVATH QUELLINE\"", StringComparison.Ordinal);
        Assert.Throws<EgressViolationException>(() => StructuralInfo.FromReport(TranslationReport.FromJson(json)));
    }

    [Fact]
    public void Free_text_in_a_report_is_dropped_not_forwarded()
    {
        var (report, _) = Translate(Encoding.UTF8.GetBytes(PrivateMessage));
        var smuggled = report with
        {
            Issues = [.. report.Issues, V2Fhir.Core.Diagnostics.Issue.Warning("map.unmapped-code", "map", null, "ZORVATH QUELLINE born 19731122")],
            Fields = [.. report.Fields.Select(f => f with { Reason = "ZORVATH" })],
        };
        var rendered = StructuralInfo.FromReport(smuggled).Render();
        Assert.DoesNotContain("ZORVATH", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("19731122", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void Tampered_synthetic_fixture_is_refused()
    {
        var dir = Directory.CreateTempSubdirectory("v2fhir-corpus").FullName;
        try
        {
            File.Copy(Path.Combine(TestData, SyntheticCorpus.AllowlistFile), Path.Combine(dir, SyntheticCorpus.AllowlistFile));
            Directory.CreateDirectory(Path.Combine(dir, "adt_a01"));
            var original = File.ReadAllText(Path.Combine(TestData, "adt_a01", "minimal.hl7"));
            File.WriteAllText(Path.Combine(dir, "adt_a01", "minimal.hl7"), original);
            File.WriteAllText(Path.Combine(dir, "adt_a01", "full.hl7"), original.Replace("TESTPATIENT", "REALPERSON", StringComparison.Ordinal));

            var corpus = SyntheticCorpus.Load(dir);
            Assert.NotNull(corpus.TryGet("adt_a01/minimal.hl7"));   // unchanged bytes: allowed
            Assert.Null(corpus.TryGet("adt_a01/full.hl7"));         // edited bytes: refused
            Assert.Null(corpus.TryGet("../../etc/passwd"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("tests/V2Fhir.Golden.Tests/testdata/adt_a01/full.hl7")]
    [InlineData("../outside.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("src/V2Fhir.Core/bin/Debug/net10.0/V2Fhir.Core.dll")]
    [InlineData(".env")]
    public void Repo_reads_outside_the_allowlist_are_refused(string path) =>
        Assert.Throws<EgressViolationException>(() => RepoText.Load(Repo, path));

    [Fact]
    public void Repo_source_and_docs_are_readable() =>
        Assert.Contains("MD-002", RepoText.Load(Repo, "docs/mapping-decisions.md").Render(), StringComparison.Ordinal);

    [Fact]
    public void Every_golden_fixture_is_on_the_synthetic_allowlist()
    {
        var corpus = SyntheticCorpus.Load(TestData);
        var all = Directory.EnumerateFiles(TestData, "*.hl7", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(TestData, f).Replace('\\', '/'));
        Assert.Equal(all.Order(StringComparer.Ordinal), corpus.Names());
    }

    [Fact]
    public async Task Tool_errors_are_returned_to_the_model_without_crashing_the_run()
    {
        var bytes = Encoding.UTF8.GetBytes(PrivateMessage);
        var (report, shapes) = Translate(bytes);
        var fake = new FakeClaude(ToolUse("read_repo_file", """{"path":"tests/V2Fhir.Golden.Tests/testdata/adt_a01/full.hl7"}"""), EndTurn("ok"));
        var result = await RunAgent(bytes, report, shapes, fake);
        Assert.Equal("end_turn", result.StopReason);
        Assert.Contains("is_error", fake.Bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_stops_at_max_turns_reports_progress_and_still_leaves_a_file()
    {
        var bytes = Encoding.UTF8.GetBytes(PrivateMessage);
        var (report, shapes) = Translate(bytes);
        var fake = new FakeClaude(ToolUse("read_repo_file", """{"path":"CLAUDE.md"}""")); // never ends on its own
        var structural = StructuralInfo.FromReport(report, shapes);
        var lines = new List<string>();
        using var gate = new OutboundGate(Settings(), SensitiveValues.FromMessage(bytes, Profile()), fake);
        var tools = new AgentTools(Repo, SyntheticCorpus.Load(TestData), structural, _proposals);

        var result = await new AgentRunner(gate, tools, _proposals, maxTurns: 3, progress: lines.Add)
            .Run(AgentTask.Propose, null, [structural], TestContext.Current.CancellationToken);

        Assert.Equal("tool_use", result.StopReason);
        Assert.Equal(3, result.Turns);
        Assert.Equal(3, fake.Bodies.Count);
        Assert.Equal(30, result.InputTokens);
        Assert.Contains(lines, l => l.Contains("read_repo_file(CLAUDE.md)", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("stopped after 3 turns", StringComparison.Ordinal));
        Assert.Single(result.Files);
        Assert.True(File.Exists(result.Files[0]));
    }

    [Fact]
    public async Task Triage_is_one_small_request_with_no_tools_and_prompt_caching()
    {
        var bytes = File.ReadAllBytes(Path.Combine(TestData, "adt_a01", "full.hl7"));
        var (report, shapes) = Translate(bytes);
        var fake = new FakeClaude(EndTurn("## Triage"));
        var structural = StructuralInfo.FromReport(report, shapes);
        using var gate = new OutboundGate(Settings(), new HashSet<string>(), fake);
        var tools = new AgentTools(Repo, SyntheticCorpus.Load(TestData), structural, _proposals);
        var context = new Payload[] { structural, ContextBuilder.IgRowsFor(Repo, StructuralInfo.ProblemFields(report)), ContextBuilder.DecisionIndex(Repo) };

        var result = await new AgentRunner(gate, tools, _proposals).Run(AgentTask.Triage, null, context, TestContext.Current.CancellationToken);

        Assert.Equal("end_turn", result.StopReason);
        Assert.Equal(["claude-sonnet-5-5"], result.Models); // the serving model is reported from the response
        Assert.Contains("\"model\":\"claude-sonnet-5-5\"", fake.Bodies[0], StringComparison.Ordinal); // the requested model
        var body = Assert.Single(fake.Bodies);
        Assert.DoesNotContain("\"tools\"", body, StringComparison.Ordinal);
        Assert.Contains("cache_control", body, StringComparison.Ordinal);
        Assert.Contains("[segment-pid-to-patient] -> telecom", body, StringComparison.Ordinal); // IG rows for problem field PID-13

        // Size guard: the whole triage request stays small (measured 8.3K chars ≈ 2-3K tokens for full.hl7; was ~266K tokens as a tool loop).
        Assert.True(body.Length < 20_000, $"triage request is {body.Length} chars");
    }

    [Fact]
    public async Task Propose_gets_a_last_turn_budget_note()
    {
        var bytes = Encoding.UTF8.GetBytes(PrivateMessage);
        var (report, shapes) = Translate(bytes);
        var fake = new FakeClaude(ToolUse("read_repo_file", """{"path":"CLAUDE.md"}"""));
        var structural = StructuralInfo.FromReport(report, shapes);
        using var gate = new OutboundGate(Settings(), SensitiveValues.FromMessage(bytes, Profile()), fake);
        var tools = new AgentTools(Repo, SyntheticCorpus.Load(TestData), structural, _proposals);

        await new AgentRunner(gate, tools, _proposals, maxTurns: 2).Run(AgentTask.Propose, null, [structural], TestContext.Current.CancellationToken);

        Assert.Contains("LAST turn", fake.Bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_report_lists_only_problems()
    {
        var (report, _) = Translate(File.ReadAllBytes(Path.Combine(TestData, "adt_a01", "full.hl7")));
        var compact = StructuralInfo.FromReport(report).Render();
        var full = StructuralInfo.FromReport(report, problemsOnly: false).Render();
        Assert.True(compact.Length * 4 < full.Length, $"compact {compact.Length} vs full {full.Length}");
        Assert.Contains("mappedPositionsNotListed", compact, StringComparison.Ordinal);
    }

    [Fact]
    public void Value_shapes_hide_values()
    {
        Assert.Equal("A9", ValueShape.Of("MRN12345"));
        Assert.Equal("9x9x9", ValueShape.Of("1980-01-02"));
        Assert.Equal("AxA", ValueShape.Of("ZORVATH QUELLINE"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_proposals)) Directory.Delete(_proposals, true);
    }

    private async Task<AgentResult> RunAgent(byte[] message, TranslationReport report, IReadOnlyDictionary<string, string> shapes, FakeClaude fake)
    {
        var structural = StructuralInfo.FromReport(report, shapes);
        using var gate = new OutboundGate(Settings(), SensitiveValues.FromMessage(message, Profile()), fake);
        var tools = new AgentTools(Repo, SyntheticCorpus.Load(TestData), structural, _proposals);
        return await new AgentRunner(gate, tools, _proposals, maxTurns: 10).Run(AgentTask.Propose, null, [structural], TestContext.Current.CancellationToken);
    }

    private static V2Fhir.Core.Config.SiteProfile Profile() => V2Fhir.Core.Config.SiteProfile.Load(Path.Combine(TestData, "site-profile.json"));

    private static (TranslationReport Report, IReadOnlyDictionary<string, string> Shapes) Translate(byte[] message)
    {
        var profile = Profile();
        var r = new TranslationPipeline(profile).TranslateBatch(message, new PipelineOptions()).Single();
        return (r.Report, Shapes.FromMessage(message));
    }

    private static AgentSettings Settings() => new("test-key-not-real", AgentSettings.DefaultModel, Anthropic.Models.Beta.Messages.Effort.High);

    private static string ToolUse(string name, string inputJson) =>
        $$$"""{"id":"msg_{{{Guid.NewGuid():N}}}","type":"message","role":"assistant","model":"claude-sonnet-5-5","content":[{"type":"tool_use","id":"toolu_{{{Guid.NewGuid():N}}}","name":"{{{name}}}","input":{{{inputJson}}}}],"stop_reason":"tool_use","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":5}}""";

    private static string EndTurn(string text) =>
        $$$"""{"id":"msg_{{{Guid.NewGuid():N}}}","type":"message","role":"assistant","model":"claude-sonnet-5-5","content":[{"type":"text","text":"{{{text}}}"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":5}}""";

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "V2Fhir.slnx"))) d = d.Parent;
        return d!.FullName;
    }

    /// <summary>Stands in for the Claude API: records each request body and replays scripted responses.</summary>
    private sealed class FakeClaude(params string[] responses) : HttpMessageHandler
    {
        private int _next;

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            var body = responses[Math.Min(_next++, responses.Length - 1)];
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
