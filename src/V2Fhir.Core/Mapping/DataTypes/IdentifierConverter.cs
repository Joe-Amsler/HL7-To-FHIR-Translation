using Hl7.Fhir.Model;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Terminology;

namespace V2Fhir.Core.Mapping.DataTypes;

/// <summary>CX → Identifier, HD → Identifier.system / Organization, EI → Identifier.</summary>
[IgMap(IgMaps.CxIdentifier)]
[IgMap(IgMaps.HdUri)]
[IgMap(IgMaps.HdOrganization)]
public static class IdentifierConverter
{
    private const string CheckDigitUrl = "http://hl7.org/fhir/StructureDefinition/identifier-checkDigit";

    /// <summary>CX → Identifier per IG CX[Identifier]. Returns null when CX.1 is empty.</summary>
    public static Identifier? FromCx(MappingContext ctx, V2Repetition cx, string path)
    {
        const string ig = IgMaps.CxIdentifier;
        var value = V2Read.Take(ctx, cx, 1, $"{path}.value", ig);
        if (value is null)
        {
            return null; // nothing to identify; other components (if any) remain Unmapped in the report
        }

        var id = new Identifier { Value = value };

        if (V2Read.Take(ctx, cx, 2, $"{path}.extension(identifier-checkDigit)", ig) is { } check)
        {
            id.Extension.Add(new Extension(CheckDigitUrl, new FhirString(check)));
        }

        // CX.3 (check digit scheme): the IG target extension namingsystem-checkDigit is only allowed on NamingSystem,
        // so it is left Unmapped (MD-012).
        ApplyAssigningAuthority(ctx, id, cx.Comp(4), path);

        if (cx.Comp(5).HasValue)
        {
            var code = CodeConverter.TranslateCode(ctx, cx.Comp(5), $"{path}.type.coding.code", "table-hl70203-to-v2-0203", CodingSystems.V2Table(203));
            if (code is not null)
            {
                id.Type = new CodeableConcept(CodingSystems.V2Table(203), code);
            }
        }

        var start = V2Read.TakeDateTime(ctx, cx.Comp(7), $"{path}.period.start", ig);
        var end = V2Read.TakeDateTime(ctx, cx.Comp(8), $"{path}.period.end", ig);
        if (start is not null || end is not null)
        {
            id.Period = new Period { Start = start, End = end };
        }

        return id;
    }

    /// <summary>
    /// CX.4 / XCN.9 (HD) → Identifier.system, or → Identifier.assigner when no system can be determined.
    /// IG: "If not in the identifier registry then determine whether organization or system". Resolution order (MD-007):
    /// site identifierSystems rule; HD.2 with HD.3 ISO/UUID; HD.1 if it is an absolute URI; else assigner Organization.
    /// </summary>
    public static void ApplyAssigningAuthority(MappingContext ctx, Identifier id, V2Component hdComponent, string path)
    {
        if (!hdComponent.IsPopulated)
        {
            return;
        }

        var hd = hdComponent.AsComposite();
        var system = ResolveSystem(ctx, hd, out var used);
        if (system is not null)
        {
            id.System = system;
            foreach (var c in used)
            {
                ctx.Claim(V2Read.LeafPos(hd.Comp(c)), $"{path}.system", IgMaps.HdUri);
            }

            return;
        }

        ctx.Warn(IssueCodes.UnresolvedIdentifierSystem, hdComponent.Position,
            "assigning authority does not resolve to an Identifier.system (add a site identifierSystems rule); mapped to Identifier.assigner");
        var org = ToOrganization(ctx, hd, $"{path}.assigner");
        if (org is not null)
        {
            id.Assigner = org.Reference();
        }
    }

    /// <summary>Resolves an HD to a URI system. <paramref name="usedComponents"/> lists the HD components consumed.</summary>
    public static string? ResolveSystem(MappingContext ctx, V2Repetition hd, out int[] usedComponents)
    {
        var ns = V2Read.Peek(hd, 1);
        var uid = V2Read.Peek(hd, 2);
        var type = V2Read.Peek(hd, 3);

        foreach (var rule in ctx.Profile.IdentifierSystems)
        {
            var nsOk = rule.NamespaceId is null || string.Equals(rule.NamespaceId, ns, StringComparison.Ordinal);
            var uidOk = rule.UniversalId is null || string.Equals(rule.UniversalId, uid, StringComparison.Ordinal);
            if (nsOk && uidOk && (ns is not null || uid is not null))
            {
                usedComponents = [.. new[] { 1, 2, 3 }.Where(c => hd.Comp(c).HasValue)];
                return rule.System;
            }
        }

        if (uid is not null && type is "ISO" or "UUID")
        {
            usedComponents = [.. new[] { 1, 2, 3 }.Where(c => hd.Comp(c).HasValue)];
            return (type == "ISO" ? "urn:oid:" : "urn:uuid:") + uid;
        }

        if (ns is not null && Uri.TryCreate(ns, UriKind.Absolute, out _) && ns.Contains(':', StringComparison.Ordinal))
        {
            usedComponents = [1];
            return ns;
        }

        usedComponents = [];
        return null;
    }

    /// <summary>
    /// HD → Organization per IG HD[Organization]. HD.2 with HD.3 ISO/UUID becomes a URI identifier
    /// (system urn:ietf:rfc:3986, value prefixed urn:oid:/urn:uuid: so it is a valid URI; MD-008).
    /// </summary>
    public static OutputEntry? ToOrganization(MappingContext ctx, V2Repetition hd, string path)
    {
        const string ig = IgMaps.HdOrganization;
        if (!hd.HasValue)
        {
            return null;
        }

        var org = new Organization();
        var ns = V2Read.Take(ctx, hd, 1, $"{path}(Organization).identifier[1].value", ig);
        string? localSystem = null;
        if (ns is not null)
        {
            var nsId = new Identifier { Value = ns };

            // Site rule for this HD gives the namespace a system, which makes the Organization conditionally creatable (MD-009).
            localSystem = ctx.Profile.IdentifierSystems.FirstOrDefault(r => r.NamespaceId == ns && r.UniversalId is null)?.System;
            nsId.System = localSystem;
            org.Identifier.Add(nsId);
        }

        var uid = V2Read.Peek(hd, 2);
        var type = V2Read.Peek(hd, 3);
        if (uid is not null)
        {
            var uidId = new Identifier();
            V2Read.Take(ctx, hd, 2, $"{path}(Organization).identifier[2].value", ig);
            if (type is "ISO" or "UUID")
            {
                uidId.System = "urn:ietf:rfc:3986";
                uidId.Value = (type == "ISO" ? "urn:oid:" : "urn:uuid:") + uid;
            }
            else
            {
                uidId.Value = uid;
            }

            if (hd.Comp(3).HasValue)
            {
                var code = CodeConverter.TranslateCode(ctx, hd.Comp(3), $"{path}(Organization).identifier[2].type", "table-hl70301-to-v2-0301", CodingSystems.V2Table(301));
                if (code is not null) uidId.Type = new CodeableConcept(CodingSystems.V2Table(301), code);
            }

            org.Identifier.Add(uidId);
        }

        if (org.Identifier.Count == 0)
        {
            return null;
        }

        var key = $"hd|{ns}|{uid}|{type}";
        var best = org.Identifier.FirstOrDefault(i => i.System is not null && i.Value is not null);
        var plan = best is not null
            ? RequestPlan.ConditionalCreate("Organization", best.System, best.Value)
            : RequestPlan.Create("Organization");
        if (best is null && ctx.Mode == OutputMode.Transaction)
        {
            ctx.Warn(IssueCodes.NoStableIdentity, hd.Position, "Organization has no identifier with a system; transaction will create it unconditionally");
        }

        return ctx.Add(org, key, plan);
    }
}
