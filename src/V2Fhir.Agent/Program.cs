using System.CommandLine;
using V2Fhir.Agent;
using V2Fhir.Agent.Egress;
using V2Fhir.Core.Report;

// v2fhir-agent: optional assistant on top of the translator. Needs ANTHROPIC_API_KEY; the translator itself never does.
var root = new RootCommand("Review agent for the v2→FHIR translator (Claude API). Sends only structural metadata and allowlisted synthetic fixtures.");
root.Subcommands.Add(Command("triage", AgentTask.Triage, "Group report issues by root cause and list next steps", withFocus: false));
root.Subcommands.Add(Command("explain", AgentTask.Explain, "Explain unmapped fields or a Z-segment, with IG context", withFocus: true));
root.Subcommands.Add(Command("propose", AgentTask.Propose, "Propose a mapping change plus tests, saved under proposals/ for review", withFocus: true));
root.Subcommands.Add(AllowlistCommand());
return await root.Parse(args).InvokeAsync();

static Command Command(string name, AgentTask task, string description, bool withFocus)
{
    var report = new Argument<FileInfo>("report") { Description = "A translation report (.report.json) produced by v2fhir translate" };
    var message = new Option<FileInfo?>("--message") { Description = "The source .hl7, used locally for value shapes and to block any of its values from being sent" };
    var focus = new Option<string?>("--focus") { Description = "A field (PID-10), position or segment (ZPI) to focus on" };
    var model = new Option<string>("--model") { Description = "Claude model id", DefaultValueFactory = _ => AgentSettings.DefaultModel };
    var config = new Option<FileInfo>("--config", "-c") { Description = "Site profile used for the translation", DefaultValueFactory = _ => new FileInfo("config/example.site-profile.json") };
    var maxTurns = new Option<int>("--max-turns") { Description = "Maximum model calls for propose (triage and explain always use one call)", DefaultValueFactory = _ => 6 };
    var cmd = new Command(name, description) { report, message, model, config, maxTurns };
    if (withFocus) cmd.Options.Add(focus);

    cmd.SetAction(async (parse, ct) =>
    {
        var apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Console.Error.WriteLine("ANTHROPIC_API_KEY is not set. The agent is optional; the translator (v2fhir) works without it.");
            return 2;
        }

        var repo = RepoRoot();
        var reportFile = parse.GetValue(report)!;
        var messageBytes = parse.GetValue(message) is { } m ? await File.ReadAllBytesAsync(m.FullName, ct) : null;
        var settings = new AgentSettings(apiKey, parse.GetValue(model)!, Anthropic.Models.Beta.Messages.Effort.High).For(task);
        var proposals = Path.Combine(repo, "proposals");
        var corpus = SyntheticCorpus.Load(Path.Combine(repo, "tests", "V2Fhir.Golden.Tests", "testdata"));

        try
        {
            var parsedReport = TranslationReport.FromJson(await File.ReadAllTextAsync(reportFile.FullName, ct));
            var structural = StructuralInfo.FromReport(parsedReport, messageBytes is null ? null : Shapes.FromMessage(messageBytes));
            var focusValue = withFocus ? parse.GetValue(focus) : null;
            var fields = StructuralInfo.ProblemFields(parsedReport)
                .Where(f => focusValue is null || f == focusValue || f.StartsWith(focusValue + "-", StringComparison.Ordinal))
                .ToList();

            // A synthetic fixture may be shown in full; any other message stays local and its values are blocked at transport level.
            var isSynthetic = messageBytes is not null && corpus.Names().Any(n => corpus.TryGet(n)?.Sha256 == SyntheticCorpus.Sha256(messageBytes));
            var profile = V2Fhir.Core.Config.SiteProfile.Load(parse.GetValue(config)!.FullName);
            using var gate = new OutboundGate(settings, isSynthetic ? new HashSet<string>() : SensitiveValues.FromMessage(messageBytes, profile));
            var tools = new AgentTools(repo, corpus, structural, proposals);
            var runner = new AgentRunner(gate, tools, proposals, parse.GetValue(maxTurns), m => Console.Error.WriteLine(m));
            var result = await runner.Run(task, focusValue,
                [structural, ContextBuilder.IgRowsFor(repo, fields), ContextBuilder.DecisionIndex(repo)], ct);

            Console.WriteLine($"model requested: {settings.Model}; answered by: {string.Join(", ", result.Models)}");
            Console.WriteLine($"stop: {result.StopReason} after {result.Turns} turn(s); tokens in {result.InputTokens:N0} / out {result.OutputTokens:N0}");
            foreach (var f in result.Files) Console.WriteLine($"wrote {Path.GetRelativePath(repo, f)}");
            Console.WriteLine("Review the files; nothing has been applied or committed.");
            return result.StopReason is "end_turn" or "tool_use" ? 0 : 1;
        }
        catch (EgressViolationException ex)
        {
            Console.Error.WriteLine($"blocked: {ex.Message}");
            return 3;
        }
    });
    return cmd;
}

// Regenerates the synthetic-fixture allowlist. Run only after reviewing that new fixtures contain no real data.
static Command AllowlistCommand()
{
    var cmd = new Command("allowlist", "Rewrite tests/V2Fhir.Golden.Tests/testdata/synthetic-allowlist.json from the current fixtures (review first!)");
    cmd.SetAction(_ =>
    {
        var dir = Path.Combine(RepoRoot(), "tests", "V2Fhir.Golden.Tests", "testdata");
        Console.WriteLine(Allowlist.Write(dir));
        return 0;
    });
    return cmd;
}

static string RepoRoot()
{
    var d = new DirectoryInfo(Environment.CurrentDirectory);
    while (d is not null && !File.Exists(Path.Combine(d.FullName, "V2Fhir.slnx"))) d = d.Parent;
    return d?.FullName ?? throw new InvalidOperationException("run inside the repository (V2Fhir.slnx not found)");
}
