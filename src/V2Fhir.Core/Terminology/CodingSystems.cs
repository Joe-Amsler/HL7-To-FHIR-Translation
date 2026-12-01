using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace V2Fhir.Core.Terminology;

/// <summary>
/// Resolves a CWE.3 / CWE.6 "name of coding system" (HL7 table 0396) to a FHIR code system URI.
/// IG CWE[CodeableConcept]: CWE.3 → coding.system is "only an indirect mapping", so the URI comes from this table
/// plus the site's <c>codingSystems</c> configuration.
/// </summary>
public sealed partial class CodingSystems
{
    // A deliberately small, well-known subset of table 0396. Everything else must come from site config.
    private static readonly FrozenDictionary<string, string> BuiltIn = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["LN"] = "http://loinc.org",
        ["SCT"] = "http://snomed.info/sct",
        ["SNM"] = "http://snomed.info/sct",
        ["UCUM"] = "http://unitsofmeasure.org",
        ["I10"] = "http://hl7.org/fhir/sid/icd-10",
        ["I10C"] = "http://hl7.org/fhir/sid/icd-10-cm",
        ["I9C"] = "http://hl7.org/fhir/sid/icd-9-cm",
        ["CPT"] = "http://www.ama-assn.org/go/cpt",
        ["RXNORM"] = "http://www.nlm.nih.gov/research/umls/rxnorm",
        ["CVX"] = "http://hl7.org/fhir/sid/cvx",
        ["NDC"] = "http://hl7.org/fhir/sid/ndc",
        ["ISO3166_1"] = "urn:iso:std:iso:3166",
        ["ISO+"] = "urn:iso:std:iso:11073:10101",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private readonly IReadOnlyDictionary<string, string> _site;

    public CodingSystems(IReadOnlyDictionary<string, string> site) => _site = site;

    [GeneratedRegex(@"^HL7(\d{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex Hl7Table();

    private static readonly FrozenDictionary<string, (bool Complete, FrozenSet<string> Codes)> ThoV2 = LoadThoV2();

    /// <summary>URI for an HL7 v2 table number, e.g. 1 → http://terminology.hl7.org/CodeSystem/v2-0001.</summary>
    public static string V2Table(int table) => $"http://terminology.hl7.org/CodeSystem/v2-{table:D4}";

    /// <summary>
    /// The THO code system for a v2 table, or null when HL7 Terminology has none (user-defined tables such as 0023 or 0296).
    /// We never invent a v2-nnnn URI that does not exist (MD-025).
    /// </summary>
    public static string? KnownV2Table(int table) => ThoV2.ContainsKey(V2Table(table)) ? V2Table(table) : null;

    /// <summary>System for a table's codes: site config "HL7nnnn" first, then THO; null if neither knows it.</summary>
    public string? ForTable(int table) =>
        _site.TryGetValue($"HL7{table:D4}", out var site) ? site : KnownV2Table(table);

    /// <summary>
    /// Whether <paramref name="code"/> exists in a THO v2 code system: true/false for complete code systems,
    /// null when <paramref name="system"/> is not a THO v2 table or its content is not complete (cannot tell).
    /// </summary>
    public static bool? V2CodeExists(string system, string code) =>
        ThoV2.TryGetValue(system, out var t) && t.Complete ? t.Codes.Contains(code) : null;

    /// <summary>True when <paramref name="code"/> is a code in any HL7 Terminology v2 table (public vocabulary).</summary>
    public static bool IsAnyV2Code(string code) => ThoV2.Values.Any(t => t.Codes.Contains(code));

    private static FrozenDictionary<string, (bool, FrozenSet<string>)> LoadThoV2()
    {
        using var s = typeof(CodingSystems).Assembly.GetManifestResourceStream("tho-v2-codes.json")!;
        using var doc = System.Text.Json.JsonDocument.Parse(s);
        var result = new Dictionary<string, (bool, FrozenSet<string>)>(StringComparer.Ordinal);
        foreach (var t in doc.RootElement.GetProperty("tables").EnumerateObject())
        {
            var complete = t.Value.GetProperty("content").GetString() == "complete";
            var codes = t.Value.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToFrozenSet(StringComparer.Ordinal);
            result[V2Table(int.Parse(t.Name, System.Globalization.CultureInfo.InvariantCulture))] = (complete, codes);
        }

        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>Returns the system URI, or null when the coding system name is unknown (caller reports it).</summary>
    public string? Resolve(string name)
    {
        if (_site.TryGetValue(name, out var site))
        {
            return site; // site config wins, e.g. for 99zzz local systems
        }

        if (BuiltIn.TryGetValue(name, out var uri))
        {
            return uri;
        }

        var m = Hl7Table().Match(name);
        if (m.Success)
        {
            return KnownV2Table(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        return null; // includes local 99zzz systems not configured for this site
    }
}
