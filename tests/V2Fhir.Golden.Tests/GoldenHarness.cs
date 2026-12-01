using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using V2Fhir.Core.Config;
using V2Fhir.Core.Identity;
using V2Fhir.Core.Mapping;
using V2Fhir.Core.Pipeline;

namespace V2Fhir.Golden.Tests;

/// <summary>
/// Runs fixtures through the pipeline with an injected clock and Bundle id, so output is byte-stable.
/// Each fixture <c>testdata/&lt;type&gt;/&lt;case&gt;.hl7</c> produces, per message, <c>expected/&lt;name&gt;.message.json</c>,
/// <c>.transaction.json</c> (when a Bundle is produced) and <c>.report.json</c> / <c>.transaction.report.json</c>.
/// A sidecar <c>&lt;case&gt;.profile.json</c> replaces the default test profile for that case.
/// </summary>
public static class GoldenHarness
{
    public static readonly DateTimeOffset FixedNow = new(2026, 1, 15, 14, 0, 0, TimeSpan.Zero);
    public static readonly Guid FixedBundleId = Guid.Parse("00000000-0000-4000-8000-000000000001");

    public static string ProjectDir { get; } = Dir();

    public static string TestData => Path.Combine(ProjectDir, "testdata");

    public static bool Update => Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1";

    public static IEnumerable<string> Fixtures() =>
        Directory.EnumerateFiles(TestData, "*.hl7", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(TestData, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

    public static SiteProfile ProfileFor(string fixturePath)
    {
        var sidecar = Path.ChangeExtension(fixturePath, null) + ".profile.json";
        return SiteProfile.Load(File.Exists(sidecar) ? sidecar : Path.Combine(TestData, "site-profile.json"));
    }

    public static TranslationPipeline Pipeline(SiteProfile profile, ILogger? logger = null, Guid? bundleId = null) =>
        new(profile, new FixedClock(FixedNow), new FixedIdGenerator(bundleId ?? FixedBundleId), logger: logger);

    /// <summary>All output files for one fixture: name → content.</summary>
    public static SortedDictionary<string, string> Produce(string relativeFixture, ILogger? logger = null)
    {
        var path = Path.Combine(TestData, relativeFixture);
        var stem = Path.GetFileNameWithoutExtension(path);
        var pipeline = Pipeline(ProfileFor(path), logger);
        var bytes = File.ReadAllBytes(path);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var mode in new[] { OutputMode.Message, OutputMode.Transaction })
        {
            var results = pipeline.TranslateBatch(bytes, new PipelineOptions { Mode = mode }).ToList();
            foreach (var r in results)
            {
                var name = results.Count == 1 ? stem : $"{stem}.{r.Report.MessageIndex}";
                var m = mode.ToString().ToLowerInvariant();
                files[mode == OutputMode.Message ? $"{name}.report.json" : $"{name}.{m}.report.json"] = r.Report.ToJson() + "\n";
                if (r.Bundle is not null)
                {
                    files[$"{name}.{m}.json"] = FhirJson.Serialize(r.Bundle);
                }
            }
        }

        return files;
    }

    public static string ExpectedDir(string relativeFixture) =>
        Path.Combine(TestData, Path.GetDirectoryName(relativeFixture)!, "expected");

    private static string Dir([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
}
