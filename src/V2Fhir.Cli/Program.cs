using System.CommandLine;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using V2Fhir.Core.Config;
using V2Fhir.Core.Mapping;
using V2Fhir.Core.Pipeline;
using V2Fhir.Core.Report;

namespace V2Fhir.Cli;

public static class Program
{
    public static int Main(string[] args) => BuildRoot().Parse(args).Invoke();

    internal static RootCommand BuildRoot()
    {
        var root = new RootCommand("HL7 v2 → FHIR R4 translator (HL7 V2-to-FHIR IG 1.0.0). Deterministic; no network, no LLM.");
        root.Subcommands.Add(TranslateCommand());
        root.Subcommands.Add(ValidateCommand());
        return root;
    }

    private static Command TranslateCommand()
    {
        var input = new Argument<FileSystemInfo>("input") { Description = "An .hl7 file (one or more messages, MLLP/batch framing allowed) or a directory of .hl7 files" };
        var outDir = new Option<DirectoryInfo>("--out", "-o") { Description = "Output directory", Required = true };
        var config = new Option<FileInfo>("--config", "-c") { Description = "Site profile JSON", DefaultValueFactory = _ => new FileInfo("config/example.site-profile.json") };
        var mode = new Option<OutputMode>("--output") { Description = "Bundle type: message (default, per IG) or transaction (conditional create/update)", DefaultValueFactory = _ => OutputMode.Message };
        var noValidate = new Option<bool>("--no-validate") { Description = "Skip in-process Firely validation" };
        var verbose = new Option<bool>("--verbose", "-v") { Description = "Debug logging (still never logs message contents)" };

        var cmd = new Command("translate", "Translate v2 messages to FHIR Bundles plus translation reports") { input, outDir, config, mode, noValidate, verbose };
        cmd.SetAction(parse =>
        {
            using var loggerFactory = LoggerFactory.Create(b => b
                .AddSimpleConsole(o => o.SingleLine = true)
                .SetMinimumLevel(parse.GetValue(verbose) ? LogLevel.Debug : LogLevel.Warning));
            return Translate(
                parse.GetValue(input)!,
                parse.GetValue(outDir)!,
                parse.GetValue(config)!,
                new PipelineOptions { Mode = parse.GetValue(mode), Validate = !parse.GetValue(noValidate) },
                loggerFactory.CreateLogger("v2fhir"));
        });
        return cmd;
    }

    internal static int Translate(FileSystemInfo input, DirectoryInfo outDir, FileInfo config, PipelineOptions options, ILogger logger)
    {
        SiteProfile profile;
        try
        {
            profile = SiteProfile.Load(config.FullName);
        }
        catch (Exception ex) when (ex is SiteProfileException or IOException)
        {
            Console.Error.WriteLine($"config error: {ex.Message}");
            return 2;
        }

        var files = input switch
        {
            DirectoryInfo d => d.EnumerateFiles("*.hl7").OrderBy(f => f.Name, StringComparer.Ordinal).ToList(),
            FileInfo f when f.Exists => [f],
            _ => [],
        };
        if (files.Count == 0)
        {
            Console.Error.WriteLine("no input .hl7 files found");
            return 2;
        }

        outDir.Create();
        var pipeline = new TranslationPipeline(profile, logger: logger);
        int ok = 0, warn = 0, partial = 0, failed = 0;
        foreach (var file in files)
        {
            var stem = Path.GetFileNameWithoutExtension(file.Name);
            var results = pipeline.TranslateBatch(File.ReadAllBytes(file.FullName), options).ToList();
            foreach (var r in results)
            {
                var name = results.Count == 1 ? stem : $"{stem}.{r.Report.MessageIndex}";
                File.WriteAllText(Path.Combine(outDir.FullName, $"{name}.report.json"), r.Report.ToJson());
                if (r.Bundle is not null)
                {
                    File.WriteAllText(Path.Combine(outDir.FullName, $"{name}.{options.Mode.ToString().ToLowerInvariant()}.json"), FhirJson.Serialize(r.Bundle));
                }

                switch (r.Report.Outcome)
                {
                    case MessageOutcome.Success: ok++; break;
                    case MessageOutcome.SuccessWithWarnings: warn++; break;
                    case MessageOutcome.CompletedWithErrors: partial++; break;
                    default: failed++; break;
                }

                // Summary line: name, outcome and counts only.
                var s = r.Report.Summary;
                Console.WriteLine($"{name}: {r.Report.Outcome} ({r.Report.MessageType ?? "?"}) mapped={s.Mapped} ignored={s.Ignored} explicitNull={s.ExplicitNull} unmapped={s.Unmapped} errors={s.Errors} warnings={s.Warnings}");
            }
        }

        Console.WriteLine($"total: {ok + warn + partial + failed} messages, {ok} ok, {warn} with warnings, {partial} with errors, {failed} failed");
        return failed + partial > 0 ? 1 : 0;
    }

    private static Command ValidateCommand()
    {
        var path = new Argument<FileSystemInfo>("path") { Description = "Bundle JSON file or directory" };
        var jar = new Option<FileInfo>("--jar") { Description = "validator_cli.jar (default: $V2FHIR_VALIDATOR_JAR)" };
        var cmd = new Command("validate", "Validate Bundles with the official HL7 FHIR validator (needs Java 17+ and network for packages/terminology)") { path, jar };
        cmd.SetAction(parse =>
        {
            var jarPath = parse.GetValue(jar)?.FullName ?? Environment.GetEnvironmentVariable("V2FHIR_VALIDATOR_JAR");
            if (jarPath is null || !File.Exists(jarPath))
            {
                Console.Error.WriteLine("validator jar not found: pass --jar or set V2FHIR_VALIDATOR_JAR (see scripts/validate.sh)");
                return 2;
            }

            var psi = new ProcessStartInfo("java")
            {
                ArgumentList = { "-jar", jarPath, parse.GetValue(path)!.FullName, "-version", "4.0.1", "-ig", "hl7.fhir.uv.v2mappings#1.0.0" },
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi)!;
            proc.WaitForExit();
            return proc.ExitCode;
        });
        return cmd;
    }
}
