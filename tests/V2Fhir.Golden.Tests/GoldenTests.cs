namespace V2Fhir.Golden.Tests;

/// <summary>
/// Golden-file tests: input .hl7 → expected Bundle JSON + translation report JSON.
/// To accept a deliberate change: <c>UPDATE_GOLDEN=1 dotnet test --project tests/V2Fhir.Golden.Tests</c>, then review the diff.
/// Never hand-edit expected files to make a test pass.
/// </summary>
public class GoldenTests
{
    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var f in GoldenHarness.Fixtures()) data.Add(f);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Output_matches_golden_files(string fixture)
    {
        var produced = GoldenHarness.Produce(fixture);
        var dir = GoldenHarness.ExpectedDir(fixture);
        var stem = Path.GetFileNameWithoutExtension(fixture);
        Directory.CreateDirectory(dir);

        // Files in expected/ that belong to this fixture (exact stem, or stem.<index>).
        var existing = Directory.EnumerateFiles(dir)
            .Select(f => Path.GetFileName(f))
            .Where(n => n.StartsWith(stem + ".", StringComparison.Ordinal)
                        && (n.Split('.')[1] is "message" or "transaction" or "report" || int.TryParse(n.Split('.')[1], out _)))
            .ToHashSet(StringComparer.Ordinal);

        if (GoldenHarness.Update)
        {
            foreach (var stale in existing.Except(produced.Keys)) File.Delete(Path.Combine(dir, stale));
            foreach (var (name, content) in produced) File.WriteAllText(Path.Combine(dir, name), content);
            return;
        }

        Assert.Empty(existing.Except(produced.Keys)); // stale expected files
        foreach (var (name, content) in produced)
        {
            var path = Path.Combine(dir, name);
            Assert.True(File.Exists(path), $"missing golden file {name}; run with UPDATE_GOLDEN=1 and review");
            Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), content);
        }
    }
}
