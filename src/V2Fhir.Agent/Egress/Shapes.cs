using System.Text;
using System.Text.Json;
using V2Fhir.Core.Ingest;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Agent.Egress;

/// <summary>Computes value shapes per leaf position, locally. Only the shapes (never the values) reach the request.</summary>
public static class Shapes
{
    public static IReadOnlyDictionary<string, string> FromMessage(byte[] message)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var first = MessageSplitter.Split(message, Encoding.UTF8).FirstOrDefault();
        if (first is null)
        {
            return result;
        }

        try
        {
            foreach (var (pos, v) in V2Parser.Parse(first.Text, first.Charset).Message.PopulatedLeaves())
            {
                if (v.Text is { } t) result[pos.ToString()] = ValueShape.Of(t);
            }
        }
        catch (V2ParseException)
        {
            // no shapes for unparseable messages
        }

        return result;
    }
}

/// <summary>The checked-in list of synthetic fixtures (path → SHA-256) that the agent may send.</summary>
public static class Allowlist
{
    public static string Write(string testDataDir)
    {
        var entries = Directory.EnumerateFiles(testDataDir, "*.hl7", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetRelativePath(testDataDir, f).Replace('\\', '/'), Hash: SyntheticCorpus.Sha256(File.ReadAllBytes(f))))
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ToDictionary(e => e.Name, e => e.Hash);
        var doc = new
        {
            comment = "Synthetic HL7 v2 fixtures the review agent may send to the Claude API, by SHA-256. Every fixture here was written for this project and contains no real patient data. Regenerate with `v2fhir-agent allowlist` only after reviewing new fixtures.",
            fixtures = entries,
        };
        var path = Path.Combine(testDataDir, SyntheticCorpus.AllowlistFile);
        File.WriteAllText(path, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n");
        return $"{entries.Count} fixtures written to {path}";
    }
}
