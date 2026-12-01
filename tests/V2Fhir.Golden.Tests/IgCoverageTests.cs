using System.Text.Json;
using System.Text.RegularExpressions;
using V2Fhir.Core.Report;

namespace V2Fhir.Golden.Tests;

/// <summary>
/// Keeps "cite the IG" honest: for each IG 1.0.0 segment map we implement, every field the map covers must either be
/// exercised (mapped, ignored or explicit-null) by at least one golden fixture, or be listed as deferred, with a reason,
/// in docs/mapping-decisions.md ("Deferred IG rows" section, one "- `SEG-n`" bullet per field).
/// </summary>
public partial class IgCoverageTests
{
    public static TheoryData<string> ImplementedMaps() =>
    [
        "segment-msh-to-bundle",
        "segment-msh-to-messageheader",
        "segment-msh-source-to-provenance",
        "segment-evn-to-provenance",
        "segment-pid-to-patient",
        "segment-pid-to-account",
        "segment-pv1-to-encounter",
    ];

    [GeneratedRegex(@"^- `([A-Z][A-Z0-9]{2}-\d+)`", RegexOptions.Multiline)]
    private static partial Regex DeferredBullet();

    [Theory]
    [MemberData(nameof(ImplementedMaps))]
    public void Every_ig_row_is_exercised_by_a_golden_or_listed_as_deferred(string conceptMapId)
    {
        var root = Path.GetFullPath(Path.Combine(GoldenHarness.ProjectDir, "..", ".."));
        var igFields = IgFields(Path.Combine(root, "ig", "hl7.fhir.uv.v2mappings-1.0.0", $"ConceptMap-{conceptMapId}.json"));

        var decisions = File.ReadAllText(Path.Combine(root, "docs", "mapping-decisions.md"));
        var deferredSection = decisions[(decisions.IndexOf("## Deferred IG rows", StringComparison.Ordinal) is var i and >= 0 ? i : decisions.Length)..];
        var deferred = DeferredBullet().Matches(deferredSection).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        var exercised = Directory.EnumerateFiles(GoldenHarness.TestData, "*.report.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains(".transaction.", StringComparison.Ordinal))
            .SelectMany(f => TranslationReport.FromJson(File.ReadAllText(f)).Fields)
            .Where(e => e.Status != FieldStatus.Unmapped)
            .Select(e => e.Field)
            .ToHashSet(StringComparer.Ordinal);

        var missing = igFields.Where(f => !exercised.Contains(f) && !deferred.Contains(f)).ToList();
        Assert.True(missing.Count == 0,
            $"{conceptMapId}: IG rows neither exercised by a golden nor deferred in docs/mapping-decisions.md: {string.Join(", ", missing)}");
    }

    private static SortedSet<string> IgFields(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var set = new SortedSet<string>(Comparer<string>.Create(CompareFieldKeys));
        foreach (var g in doc.RootElement.GetProperty("group").EnumerateArray())
        {
            foreach (var el in g.GetProperty("element").EnumerateArray())
            {
                var code = el.GetProperty("code").GetString()!;
                if (Regex.IsMatch(code, @"^[A-Z][A-Z0-9]{2}-\d+$")) set.Add(code);
            }
        }

        return set;
    }

    private static int CompareFieldKeys(string a, string b)
    {
        var c = string.CompareOrdinal(a[..3], b[..3]);
        return c != 0 ? c : int.Parse(a[4..], System.Globalization.CultureInfo.InvariantCulture).CompareTo(int.Parse(b[4..], System.Globalization.CultureInfo.InvariantCulture));
    }
}
