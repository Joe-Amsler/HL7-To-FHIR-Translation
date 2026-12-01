using System.Text.Json;
using Microsoft.Extensions.Logging;
using V2Fhir.Core.Ingest;
using V2Fhir.Core.Mapping;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Pipeline;
using V2Fhir.Core.Report;

namespace V2Fhir.Golden.Tests;

/// <summary>Cross-cutting guarantees: determinism, idempotency, batch isolation, data safety.</summary>
public class BehaviourTests
{
    private static string Fixture(string name) => Path.Combine(GoldenHarness.TestData, "adt_a01", name);

    [Fact]
    public void Same_input_and_config_gives_byte_identical_output()
    {
        var a = GoldenHarness.Produce("adt_a01/full.hl7");
        var b = GoldenHarness.Produce("adt_a01/full.hl7");
        Assert.Equal(a, b);
    }

    /// <summary>Output must not depend on the OS: no CRLF from Environment.NewLine (caught on Windows once).</summary>
    [Fact]
    public void Output_uses_lf_line_endings_on_every_os()
    {
        foreach (var (name, content) in GoldenHarness.Produce("adt_a01/full.hl7"))
        {
            Assert.False(content.Contains('\r', StringComparison.Ordinal), $"{name} contains a carriage return");
        }
    }

    [Fact]
    public void Only_the_injected_bundle_id_changes_between_runs_with_different_id_generators()
    {
        var profile = GoldenHarness.ProfileFor(Fixture("full.hl7"));
        var bytes = File.ReadAllBytes(Fixture("full.hl7"));
        var b1 = GoldenHarness.Pipeline(profile, bundleId: Guid.Parse("11111111-1111-4111-8111-111111111111")).TranslateBatch(bytes, new PipelineOptions()).Single().Bundle!;
        var b2 = GoldenHarness.Pipeline(profile, bundleId: Guid.Parse("22222222-2222-4222-8222-222222222222")).TranslateBatch(bytes, new PipelineOptions()).Single().Bundle!;
        Assert.NotEqual(b1.Id, b2.Id);
        b2.Id = b1.Id;
        Assert.Equal(FhirJson.Serialize(b1), FhirJson.Serialize(b2));
    }

    [Theory]
    [InlineData(OutputMode.Message)]
    [InlineData(OutputMode.Transaction)]
    public void Repeated_message_yields_identical_resources_and_requests(OutputMode mode)
    {
        var profile = GoldenHarness.ProfileFor(Fixture("repeat_message.hl7"));
        var results = GoldenHarness.Pipeline(profile).TranslateBatch(File.ReadAllBytes(Fixture("repeat_message.hl7")), new PipelineOptions { Mode = mode }).ToList();
        Assert.Equal(2, results.Count);
        Assert.Equal(FhirJson.Serialize(results[0].Bundle!), FhirJson.Serialize(results[1].Bundle!));
        if (mode == OutputMode.Transaction)
        {
            var patient = results[0].Bundle!.Entry.Single(e => e.Resource is Hl7.Fhir.Model.Patient);
            Assert.Equal(Hl7.Fhir.Model.Bundle.HTTPVerb.PUT, patient.Request!.Method);
            Assert.StartsWith("Patient?identifier=", patient.Request!.Url, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A01_and_later_message_for_same_mrn_share_the_patient_fullUrl()
    {
        var profile = GoldenHarness.ProfileFor(Fixture("minimal.hl7"));
        var p = GoldenHarness.Pipeline(profile);
        var a = p.TranslateBatch(File.ReadAllBytes(Fixture("minimal.hl7")), new PipelineOptions()).Single().Bundle!;
        var b = p.TranslateBatch(File.ReadAllBytes(Fixture("repeat_message.hl7")), new PipelineOptions()).First().Bundle!;
        Assert.Equal(
            a.Entry.Single(e => e.Resource is Hl7.Fhir.Model.Patient).FullUrl,
            b.Entry.Single(e => e.Resource is Hl7.Fhir.Model.Patient).FullUrl);
    }

    [Fact]
    public void Bad_messages_in_a_batch_produce_structured_errors_and_do_not_stop_the_batch()
    {
        var profile = GoldenHarness.ProfileFor(Fixture("batch_with_bad.hl7"));
        var results = GoldenHarness.Pipeline(profile).TranslateBatch(File.ReadAllBytes(Fixture("batch_with_bad.hl7")), new PipelineOptions()).ToList();
        Assert.Equal(5, results.Count);
        Assert.NotNull(results[0].Bundle);
        Assert.Equal(MessageOutcome.Failed, results[1].Report.Outcome);
        Assert.Contains(results[1].Report.Issues, i => i.Code == "parse.bad-segment-name");
        Assert.Contains(results[2].Report.Issues, i => i.Code == "detect.unsupported-message-type");
        Assert.Contains(results[3].Report.Issues, i => i.Code == "parse.bad-encoding-characters");
        Assert.NotNull(results[4].Bundle);
    }

    /// <summary>Data-safety: no fixture field value may appear in logs or in translation reports.</summary>
    [Fact]
    public void Logs_and_reports_never_contain_field_values()
    {
        var sink = new CapturingLogger();
        var leaks = new List<string>();
        foreach (var fixture in GoldenHarness.Fixtures())
        {
            var files = GoldenHarness.Produce(fixture, sink);
            var values = SensitiveValues(Path.Combine(GoldenHarness.TestData, fixture));
            var reports = string.Join('\n', files.Where(f => f.Key.EndsWith(".report.json", StringComparison.Ordinal)).Select(f => WithoutConstants(f.Value)));
            leaks.AddRange(values.Where(v => reports.Contains(v, StringComparison.Ordinal)).Select(v => $"{fixture} report: {v.Length} chars"));
            leaks.AddRange(values.Where(v => sink.Text.Contains(v, StringComparison.Ordinal)).Select(v => $"{fixture} log: {v.Length} chars"));
        }

        Assert.True(sink.Text.Length > 0, "expected the pipeline to log something");
        Assert.Empty(leaks);
    }

    /// <summary>
    /// Removes report properties whose content is defined by code or the IG, not by the message (IG field names, FHIR
    /// paths, IG map ids), so a value that happens to equal such a constant (e.g. "PART") is not a false positive.
    /// Free-text properties such as detail and reason stay in, because that is where a leak would show up.
    /// </summary>
    private static string WithoutConstants(string reportJson)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(reportJson)!;
        foreach (var f in node["fields"]!.AsArray())
        {
            var o = f!.AsObject();
            o.Remove("fieldName");
            o.Remove("fhirPaths");
            o.Remove("igMaps");
        }

        return node.ToJsonString();
    }

    /// <summary>Every decoded leaf value of 4+ characters, except MSH-9 (message type is deliberately reported).</summary>
    private static HashSet<string> SensitiveValues(string path)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in MessageSplitter.Split(File.ReadAllBytes(path), System.Text.Encoding.UTF8))
        {
            try
            {
                var m = V2Parser.Parse(raw.Text, raw.Charset).Message;
                foreach (var (pos, v) in m.PopulatedLeaves())
                {
                    if (v.Text is { Length: >= 4 } t && !(pos.Segment == "MSH" && pos.Field is 9 or 12 or 2))
                    {
                        set.Add(t);
                    }
                }
            }
            catch (V2ParseException)
            {
                // unparseable messages: fall back to raw tokens
                foreach (var tok in raw.Text.Split(['|', '^', '~', '&', '\r', '\n']).Where(t => t.Length >= 6))
                {
                    set.Add(tok);
                }
            }
        }

        return set;
    }

    [Fact]
    public void Report_round_trips_through_json()
    {
        var files = GoldenHarness.Produce("adt_a01/full.hl7");
        var report = TranslationReport.FromJson(files["full.report.json"]);
        Assert.Equal("ADT^A01", report.MessageType);
        Assert.Equal(report.Fields.Count, report.Summary.Populated);
        _ = JsonDocument.Parse(files["full.message.json"]);
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly System.Text.StringBuilder _sb = new();

        public string Text => _sb.ToString();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _sb.AppendLine(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
    }
}
