using System.Text;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using V2Fhir.Agent.Egress;
using V2Fhir.Core.Diagnostics;

namespace V2Fhir.Agent;

/// <summary>
/// Local tools the model may call. All are read-only except <c>submit_proposal</c>, which writes files under
/// <c>proposals/</c> for a human to review. Nothing is applied to the codebase and nothing is committed.
/// Every result is a typed <see cref="Payload"/>, so the egress rules apply to tool results too.
/// </summary>
public sealed class AgentTools(string repoRoot, SyntheticCorpus corpus, StructuralInfo report, string proposalDir)
{
    public List<string> WrittenFiles { get; } = [];

    public IReadOnlyList<BetaToolUnion> Definitions { get; } =
    [
        Tool("get_report", "The structural translation report under analysis: positions, statuses, v2 data types, value lengths and shapes, issue codes, and which IG maps cover each field. Contains no field values.", new { }),
        Tool("list_issue_codes", "All issue codes the translator can raise, as defined in the source.", new { }),
        Tool("read_repo_file", "Read a repository file: anything under src/, docs/, ig/, config/fhir/, or README.md, CLAUDE.md, config/example.site-profile.json. Test data is not readable here; use read_synthetic_fixture.",
            new { path = new { type = "string", description = "Repository-relative path, e.g. src/V2Fhir.Core/Mapping/Segments/PidMapper.cs or docs/mapping-decisions.md" } }, "path"),
        Tool("read_ig_map", "Read one HL7 v2-to-FHIR IG 1.0.0 ConceptMap (segment, data type or vocabulary map) in compact form.",
            new { id = new { type = "string", description = "ConceptMap id, e.g. segment-pv1-to-encounter, datatype-xtn-to-contactpoint, table-hl70004-to-v3-actcode" } }, "id"),
        Tool("list_synthetic_fixtures", "Names of the synthetic test messages (allowlisted, no real patient data).", new { }),
        Tool("read_synthetic_fixture", "Read one synthetic test message by name, e.g. adt_a01/full.hl7.",
            new { name = new { type = "string" } }, "name"),
        Tool("submit_proposal",
            "Submit your result for human review. For a mapping change, include a unified diff of the code/config change and a unified diff adding tests (unit test and/or golden fixture). Nothing is applied automatically.",
            new
            {
                title = new { type = "string", description = "Short kebab-case title" },
                summary_markdown = new { type = "string", description = "Explanation for the reviewer: what, why, which IG rows, risks" },
                change_diff = new { type = "string", description = "Unified diff of src/ or config changes; empty for explanations only" },
                tests_diff = new { type = "string", description = "Unified diff adding or updating tests; empty for explanations only" },
            },
            "title", "summary_markdown"),
    ];

    public bool Submitted { get; private set; }

    public ToolOutcome Run(BetaToolUseBlock call)
    {
        try
        {
            Payload result = call.Name switch
            {
                "get_report" => report,
                "list_issue_codes" => RepoText.FromCode("issue-codes", IssueCodeCatalog()),
                "read_repo_file" => RepoText.Load(repoRoot, Str(call, "path")),
                "read_ig_map" => IgMap(Str(call, "id")),
                "list_synthetic_fixtures" => RepoText.FromCode("fixtures", string.Join('\n', corpus.Names())),
                "read_synthetic_fixture" => (Payload?)corpus.TryGet(Str(call, "name"))
                    ?? throw new EgressViolationException("not an allowlisted synthetic fixture"),
                "submit_proposal" => Submit(call),
                _ => throw new InvalidOperationException("unknown tool"),
            };
            return new ToolOutcome(call.ID, result, false);
        }
        catch (Exception ex) when (ex is EgressViolationException or FileNotFoundException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            // Error text is our own (exception messages above are value-free); the type name helps the model recover.
            return new ToolOutcome(call.ID, RepoText.FromCode("error", $"{ex.GetType().Name}: {ex.Message}"), true);
        }
    }

    private RepoText IgMap(string id)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9-]{3,100}$"))
        {
            throw new ArgumentException("invalid ConceptMap id");
        }

        var path = Path.Combine(repoRoot, "ig", "hl7.fhir.uv.v2mappings-1.0.0", $"ConceptMap-{id}.json");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("no such IG ConceptMap", id);
        }

        // Compact: one line per source → target row with its condition and assignment.
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var sb = new StringBuilder($"IG 1.0.0 ConceptMap {id} ({V2Fhir.Core.Mapping.IgMaps.Url(id)})\n");
        foreach (var g in doc.RootElement.GetProperty("group").EnumerateArray())
        {
            sb.Append("group ").Append(g.TryGetProperty("source", out var s) ? s.GetString() : "-").Append(" -> ")
              .AppendLine(g.TryGetProperty("target", out var t) ? t.GetString() : "-");
            foreach (var el in g.GetProperty("element").EnumerateArray())
            {
                foreach (var target in el.TryGetProperty("target", out var ts) ? ts.EnumerateArray() : default)
                {
                    sb.Append("  ").Append(el.GetProperty("code").GetString()).Append(" (").Append(el.TryGetProperty("display", out var d) ? d.GetString() : string.Empty).Append(") -> ")
                      .Append(target.TryGetProperty("code", out var tc) ? tc.GetString() : "(no target)");
                    foreach (var dep in target.TryGetProperty("dependsOn", out var deps) ? deps.EnumerateArray() : default)
                    {
                        sb.Append(" | if ").Append(dep.TryGetProperty("value", out var v) ? v.GetString() : string.Empty);
                    }

                    if (target.TryGetProperty("comment", out var c)) sb.Append(" | note: ").Append(c.GetString());
                    sb.AppendLine();
                }
            }
        }

        return RepoText.FromCode($"ig/{id}", sb.ToString());
    }

    private RepoText Submit(BetaToolUseBlock call)
    {
        var title = new string(Str(call, "title").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (title.Length == 0) title = "proposal";
        var dir = Path.Combine(proposalDir, $"{DateTime.UtcNow:yyyyMMddTHHmmssZ}-{title[..Math.Min(40, title.Length)]}");
        Directory.CreateDirectory(dir);
        Write(dir, "summary.md", Str(call, "summary_markdown"));
        if (Opt(call, "change_diff") is { Length: > 0 } change) Write(dir, "change.diff", change);
        if (Opt(call, "tests_diff") is { Length: > 0 } tests) Write(dir, "tests.diff", tests);
        Submitted = true;
        return RepoText.FromCode("submitted", $"Saved for human review in {Path.GetRelativePath(repoRoot, dir)}. Nothing was applied.");
    }

    private void Write(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        WrittenFiles.Add(path);
    }

    private static string IssueCodeCatalog() =>
        string.Join('\n', typeof(IssueCodes).GetFields().Select(f => $"{f.Name} = {f.GetValue(null)}"));

    private static string Str(BetaToolUseBlock call, string key) =>
        call.Input.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new ArgumentException($"missing string input '{key}'");

    private static string? Opt(BetaToolUseBlock call, string key) =>
        call.Input.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static BetaToolUnion Tool(string name, string description, object properties, params string[] required) =>
        new BetaTool
        {
            Name = name,
            Description = description,
            InputSchema = new()
            {
                Properties = JsonSerializer.SerializeToElement(properties).EnumerateObject().ToDictionary(p => p.Name, p => p.Value),
                Required = required,
            },
        };
}
