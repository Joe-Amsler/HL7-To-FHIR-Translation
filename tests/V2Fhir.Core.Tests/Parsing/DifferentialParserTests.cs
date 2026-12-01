using V2Fhir.Core.Ingest;
using V2Fhir.Core.Parsing;
using Eff = Efferent.HL7.V2;

namespace V2Fhir.Core.Tests.Parsing;

/// <summary>
/// Differential check of our tokenizer against an independent parser (Efferent HL7-V2, test-only dependency) over the
/// golden fixture corpus. For every message both accept, the tree must agree: segments, repetitions, components,
/// subcomponents. Leaves containing an escape sequence are compared structurally only (decoding policies differ by design).
/// </summary>
public class DifferentialParserTests
{
    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        var dir = Path.Combine(SiteProfileTests.RepoRoot(), "tests", "V2Fhir.Golden.Tests", "testdata");
        foreach (var f in Directory.EnumerateFiles(dir, "*.hl7", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetRelativePath(dir, f));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Tokenizer_agrees_with_independent_parser(string fixture)
    {
        var path = Path.Combine(SiteProfileTests.RepoRoot(), "tests", "V2Fhir.Golden.Tests", "testdata", fixture);
        var compared = 0;
        foreach (var raw in MessageSplitter.Split(File.ReadAllBytes(path), System.Text.Encoding.UTF8))
        {
            V2Message ours;
            IReadOnlyList<Diagnostics.Issue> ourIssues;
            try
            {
                (ours, ourIssues) = V2Parser.Parse(raw.Text, raw.Charset);
            }
            catch (V2ParseException)
            {
                continue; // malformed on purpose; covered by other tests
            }

            var theirs = new Eff.Message(raw.Text);
            bool accepted;
            try
            {
                accepted = theirs.ParseMessage(false);
            }
            catch (Exception)
            {
                accepted = false;
            }

            if (!accepted)
            {
                // Tolerated only where we flagged an unusual-but-legal escape (\Z..\ local, \C/\M charset, \H\ highlight).
                Assert.True(ourIssues.Any(i => i.Code is Diagnostics.IssueCodes.LocalEscapeKept or Diagnostics.IssueCodes.CharsetEscapeKept or Diagnostics.IssueCodes.FormattingEscapeStripped),
                    "independent parser rejected a message we accepted without any escape warning");
                compared++;
                continue;
            }

            var theirSegs = theirs.Segments();
            Assert.Equal(ours.Segments.Select(s => s.Name), theirSegs.Select(s => s.Name));

            for (var s = 0; s < ours.Segments.Count; s++)
            {
                var a = Normalize(ours.Segments[s], ours.Encoding);
                var b = Normalize(theirSegs[s], ours.Encoding.Escape);
                Assert.Equal(b, a);
            }

            compared++;
        }

        // Fixtures with only malformed messages compare nothing; every other fixture must compare something.
        Assert.True(compared > 0 || fixture.Contains("no_msh", StringComparison.Ordinal), "nothing compared");
    }

    private const string Escaped = "<escaped>";

    /// <summary>
    /// Ours → field → rep → comp → sub strings, MSH-1/2 skipped. Explicit null is folded to empty because the other parser
    /// does not distinguish <c>""</c> from empty (that distinction is covered by V2ParserTests). A decoded value containing one
    /// of this message's delimiters or a line break must have come from an escape sequence and is compared structurally only.
    /// </summary>
    private static List<string> Normalize(V2Segment seg, V2Encoding enc)
    {
        char[] decodedMarkers = [enc.Field, enc.Component, enc.Repetition, enc.Escape, enc.Subcomponent, '\n'];
        var rows = new List<string>();
        var first = seg.Name == "MSH" ? 3 : 1;
        for (var f = first; f <= seg.FieldCount; f++)
        {
            var reps = seg.Field(f).Repetitions.Select(r =>
                Enumerable.Range(1, r.ComponentCount).Select(c =>
                {
                    var comp = r.Comp(c);
                    return Enumerable.Range(1, comp.SubcomponentCount).Select(i => comp.Sub(i) switch
                    {
                        { IsExplicitNull: true } => string.Empty,
                        { HasValue: true, Text: var t } when t!.IndexOfAny(decodedMarkers) >= 0 => Escaped,
                        { HasValue: true, Text: var t } => t!,
                        _ => string.Empty,
                    }).ToList();
                }).ToList()).ToList();
            rows.Add(Render(f, reps));
        }

        return Trim(rows);
    }

    private static List<string> Normalize(Eff.Segment seg, char escape)
    {
        var rows = new List<string>();
        var fields = seg.GetAllFields();
        var first = seg.Name == "MSH" ? 3 : 1;
        for (var f = first; f <= fields.Count; f++)
        {
            var field = seg.Fields(f);
            var reps = (field.HasRepetitions ? field.Repetitions() : [field]).Select(r =>
                (r.IsComponentized ? r.Components() : [new Eff.Component(r.UndecodedValue ?? string.Empty, r.Encoding)]).Select(c =>
                    (c.IsSubComponentized ? c.SubComponents().Select(sc => sc.UndecodedValue) : [c.UndecodedValue])
                    .Select(v => v is null ? string.Empty : v.Contains(escape, StringComparison.Ordinal) ? Escaped : v.Trim().Length == 0 && v.Length > 0 ? string.Empty : v)
                    .ToList()).ToList()).ToList();
            rows.Add(Render(f, reps));
        }

        return Trim(rows);
    }

    private static string Render(int field, List<List<List<string>>> reps)
    {
        // Drop trailing empties at every level so "A^^" and "A" compare equal (both parsers allow either form).
        static List<T> TrimEnd<T>(List<T> l, Func<T, bool> empty)
        {
            while (l.Count > 0 && empty(l[^1])) l.RemoveAt(l.Count - 1);
            return l;
        }

        var r = TrimEnd(reps.Select(rep => TrimEnd(rep.Select(c => TrimEnd(c, s => s.Length == 0)).ToList(), c => c.Count == 0)).ToList(), rep => rep.Count == 0);
        return field + "=" + string.Join("~", r.Select(rep => string.Join("^", rep.Select(c => string.Join("&", c)))));
    }

    private static List<string> Trim(List<string> rows)
    {
        while (rows.Count > 0 && rows[^1].EndsWith('=')) rows.RemoveAt(rows.Count - 1);
        return rows;
    }
}
