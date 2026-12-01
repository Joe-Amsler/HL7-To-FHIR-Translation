using Hl7.Fhir.Model;
using Hl7.Fhir.Utility;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Terminology;

namespace V2Fhir.Core.Mapping.DataTypes;

/// <summary>CWE/CE/IS/ID → CodeableConcept, Coding and code, with IG vocabulary ConceptMaps.</summary>
[IgMap(IgMaps.CweCodeableConcept)]
[IgMap(IgMaps.CweCoding)]
[IgMap(IgMaps.CweCode)]
public static class CodeConverter
{
    public const string OriginalTextUrl = "http://hl7.org/fhir/StructureDefinition/originalText";

    /// <summary>
    /// CWE → CodeableConcept per IG CWE[CodeableConcept].
    /// When <paramref name="vocabMap"/> is given and translates CWE.1, the translated coding comes first and the
    /// original v2 coding is kept as a second coding (MD-011), so no information is lost.
    /// </summary>
    /// <param name="defaultTable">HL7 table number used as the system of CWE.1 when CWE.3 is empty.</param>
    public static CodeableConcept? ToCodeableConcept(MappingContext ctx, V2Repetition cwe, string path, int? defaultTable = null, string? vocabMap = null)
    {
        const string ig = IgMaps.CweCodeableConcept;
        var cc = new CodeableConcept();

        var primary = ReadCoding(ctx, cwe, 1, 2, 3, 7, $"{path}.coding[1]", defaultTable, ig);
        if (primary is not null && vocabMap is not null && primary.Code is not null && IsV2TableSystem(primary.System, defaultTable))
        {
            var r = ctx.Maps.Translate(vocabMap, primary.Code);
            if (r.First is { } t && (t.System != primary.System || t.Code != primary.Code))
            {
                cc.Coding.Add(new Coding(t.System, t.Code, t.Display));
            }
            else if (r.Outcome != MapOutcome.Mapped)
            {
                ctx.Info(IssueCodes.UnmappedCode, cwe.Comp(1).Position, $"code not in IG ConceptMap {vocabMap}; original v2 coding kept");
            }
        }

        if (primary is not null) cc.Coding.Add(primary);
        if (ReadCoding(ctx, cwe, 4, 5, 6, 8, $"{path}.coding[2]", null, ig) is { } alt) cc.Coding.Add(alt);
        if (ReadCoding(ctx, cwe, 10, 11, 12, 13, $"{path}.coding[3]", null, ig) is { } alt2) cc.Coding.Add(alt2);
        cc.Text = V2Read.Take(ctx, cwe, 9, $"{path}.text", ig);

        return cc.Coding.Count == 0 && cc.Text is null ? null : cc;
    }

    /// <summary>CWE → Coding (CWE.1/2/3/7) per IG CWE[Coding].</summary>
    public static Coding? ToCoding(MappingContext ctx, V2Repetition cwe, string path, int? defaultTable = null) =>
        ReadCoding(ctx, cwe, 1, 2, 3, 7, path, defaultTable, IgMaps.CweCoding);

    /// <summary>
    /// A coded v2 value → FHIR <c>code</c> through a required-binding ConceptMap (e.g. gender, name use).
    /// Returns null when the code is not mapped; the position is then <b>not</b> claimed, so the report shows it as Unmapped.
    /// </summary>
    public static T? ToEnum<T>(MappingContext ctx, V2Component code, string path, string conceptMap, string targetSystem)
        where T : struct, Enum
    {
        var target = TranslateCode(ctx, code, path, conceptMap, targetSystem);
        if (target is null) return null;
        var parsed = EnumUtility.ParseLiteral<T>(target);
        if (parsed is null)
        {
            throw new InvalidOperationException($"ConceptMap {conceptMap} produced a code that {typeof(T).Name} does not define");
        }

        return parsed;
    }

    /// <summary>Translates a v2 code to a target-system code; claims on success. Null (and an issue) otherwise.</summary>
    public static string? TranslateCode(MappingContext ctx, V2Component code, string path, string conceptMap, string targetSystem)
    {
        var v = code.Value;
        var pos = V2Read.LeafPos(code);
        if (v.IsExplicitNull)
        {
            ctx.Claim(pos, path, IgMaps.CweCode);
            return null;
        }

        if (!v.HasValue) return null;

        var r = ctx.Maps.Translate(conceptMap, v.Text!.Trim());
        if (r.InSystem(targetSystem) is { } t)
        {
            ctx.Claim(pos, path, conceptMap);
            return t.Code;
        }

        ctx.Warn(IssueCodes.UnmappedCode, pos,
            r.Outcome == MapOutcome.Unmatched
                ? $"IG ConceptMap {conceptMap} has no equivalent for this code; {path} not populated"
                : $"code not in IG ConceptMap {conceptMap} or site overrides; {path} not populated");
        return null;
    }

    private static Coding? ReadCoding(MappingContext ctx, V2Repetition cwe, int codeC, int displayC, int systemC, int versionC, string path, int? defaultTable, string ig)
    {
        var code = V2Read.Take(ctx, cwe, codeC, $"{path}.code", ig);
        var display = V2Read.Peek(cwe, displayC);
        if (code is null && display is null)
        {
            return null;
        }

        string? system = null;
        var sysComp = cwe.Comp(systemC);
        if (sysComp.HasValue)
        {
            system = ctx.Systems.Resolve(sysComp.Value.Text!.Trim());
            if (system is not null)
            {
                ctx.Claim(V2Read.LeafPos(sysComp), $"{path}.system", ig);
            }
            else
            {
                ctx.Warn(IssueCodes.UnknownCodingSystem, V2Read.LeafPos(sysComp),
                    "coding system name has no known URI (built-in table 0396 subset, HL7 Terminology, or site codingSystems); coding written without a system");
            }
        }
        else if (defaultTable is { } t && code is not null)
        {
            system = ctx.Systems.ForTable(t);
            if (system is null)
            {
                ctx.Info(IssueCodes.UnknownCodingSystem, V2Read.LeafPos(cwe.Comp(codeC)),
                    $"v2 table {t:D4} is user-defined and has no HL7 Terminology code system; coding written without a system (configure codingSystems HL7{t:D4})");
            }
        }

        // Never assert a code in an HL7 table that does not contain it (MD-025): drop the system, keep the code, report it.
        if (system is not null && code is not null && CodingSystems.V2CodeExists(system, code) == false)
        {
            ctx.Warn(IssueCodes.UnmappedCode, V2Read.LeafPos(cwe.Comp(codeC)),
                "code is not in the HL7 Terminology code system for this table; coding written without a system");
            if (sysComp.HasValue) ctx.Unclaim(V2Read.LeafPos(sysComp));
            system = null;
        }

        // MD-028: Coding.display must equal the code system's display, which v2 sender text rarely does (the validator
        // rejects it). With a known system, the sender text goes in the R4 core originalText extension on the Coding.
        var coding = new Coding(system, code);
        if (display is not null)
        {
            if (system is null)
            {
                coding.Display = V2Read.Take(ctx, cwe, displayC, $"{path}.display", ig);
            }
            else
            {
                V2Read.Take(ctx, cwe, displayC, $"{path}.extension(originalText)", ig);
                coding.Extension.Add(new Extension(OriginalTextUrl, new FhirString(display)));
            }
        }
        if (V2Read.Take(ctx, cwe, versionC, $"{path}.version", ig) is { } version)
        {
            coding.Version = version;
        }

        return coding;
    }

    /// <summary>True when the coding is in the v2 table the vocabulary map is keyed on (or has no system at all).</summary>
    private static bool IsV2TableSystem(string? system, int? table) =>
        system is null || (table is { } t && system == CodingSystems.V2Table(t));
}
