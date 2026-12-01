using Hl7.Fhir.Model;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Terminology;

namespace V2Fhir.Core.Mapping.DataTypes;

/// <summary>XCN → Practitioner and PL → Location, created as Bundle entries.</summary>
[IgMap(IgMaps.XcnPractitioner)]
[IgMap(IgMaps.PlLocation)]
public static class EntityConverters
{
    private const string PhysicalTypeSystem = "http://terminology.hl7.org/CodeSystem/location-physical-type";

    /// <summary>
    /// XCN → Practitioner per IG XCN[Practitioner]. Identity: XCN.1 + resolved XCN.9 system when available
    /// (conditional create in transaction mode); otherwise keyed to this message and created unconditionally (MD-010).
    /// </summary>
    public static OutputEntry? ToPractitioner(MappingContext ctx, V2Repetition xcn, string path)
    {
        const string ig = IgMaps.XcnPractitioner;
        if (!xcn.HasValue)
        {
            return null;
        }

        var p = new Practitioner();
        Identifier? id = null;
        if (V2Read.Take(ctx, xcn, 1, $"{path}.identifier[1].value", ig) is { } idValue)
        {
            id = new Identifier { Value = idValue };
            IdentifierConverter.ApplyAssigningAuthority(ctx, id, xcn.Comp(9), $"{path}.identifier[1]");
            if (xcn.Comp(13).HasValue)
            {
                var code = CodeConverter.TranslateCode(ctx, xcn.Comp(13), $"{path}.identifier[1].type", "table-hl70203-to-v2-0203", CodingSystems.V2Table(203));
                if (code is not null) id.Type = new CodeableConcept(CodingSystems.V2Table(203), code);
            }

            if (V2Read.Take(ctx, xcn, 11, $"{path}.identifier[1].extension(identifier-checkDigit)", ig) is { } check)
            {
                id.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/identifier-checkDigit", new FhirString(check)));
            }

            p.Identifier.Add(id);
        }

        var name = new HumanName { Family = V2Read.Take(ctx, xcn.Comp(2).AsComposite(), 1, $"{path}.name.family", ig) };
        if (V2Read.Take(ctx, xcn, 3, $"{path}.name.given[1]", ig) is { } g1) name.GivenElement.Add(new FhirString(g1));
        if (V2Read.Take(ctx, xcn, 4, $"{path}.name.given[2]", ig) is { } g2) name.GivenElement.Add(new FhirString(g2));
        if (V2Read.Take(ctx, xcn, 5, $"{path}.name.suffix[1]", ig) is { } s1) name.SuffixElement.Add(new FhirString(s1));
        if (V2Read.Take(ctx, xcn, 6, $"{path}.name.prefix", ig) is { } pre) name.PrefixElement.Add(new FhirString(pre));
        if (V2Read.Take(ctx, xcn, 21, $"{path}.name.suffix[2]", ig) is { } s2) name.SuffixElement.Add(new FhirString(s2));
        name.Use = xcn.Comp(10).HasValue
            ? CodeConverter.ToEnum<HumanName.NameUse>(ctx, xcn.Comp(10), $"{path}.name.use", "table-hl70200-to-name-use", "http://hl7.org/fhir/name-use")
            : null;
        if (name.Family is not null || name.GivenElement.Count > 0 || name.PrefixElement.Count > 0 || name.SuffixElement.Count > 0)
        {
            p.Name.Add(name);
        }

        if (xcn.Comp(7).HasValue)
        {
            // XCN.7 degree (v2-0360) → qualification.code
            var degree = CodeConverter.ToCodeableConcept(ctx, xcn.Comp(7).AsComposite(), $"{path}.qualification.code", 360);
            if (degree is not null) p.Qualification.Add(new Practitioner.QualificationComponent { Code = degree });
        }

        if (p.Identifier.Count == 0 && p.Name.Count == 0)
        {
            return null;
        }

        if (id?.System is not null && id.Value is not null)
        {
            return ctx.Add(p, $"id|{id.System}|{id.Value}", RequestPlan.ConditionalCreate("Practitioner", id.System, id.Value));
        }

        // No system: identity is only meaningful within this message (the same XCN in PV1-7 and PV1-17 still merges).
        var key = $"msg|{ctx.MessageKey}|{id?.Value}|{name.Family}|{string.Join(' ', name.Given)}";
        if (ctx.Mode == OutputMode.Transaction)
        {
            ctx.Warn(IssueCodes.NoStableIdentity, xcn.Position, "Practitioner has no identifier system; transaction will create it unconditionally");
        }

        return ctx.Add(p, key, RequestPlan.Create("Practitioner"));
    }

    /// <summary>
    /// PL → a chain of Location resources per IG PL[Location]:
    /// bed (PL.3) → room (PL.2) → floor (PL.8) → point of care (PL.1) → building (PL.7) → facility (PL.4), linked by partOf.
    /// Returns the most specific Location, which is what Encounter.location references.
    /// </summary>
    public static OutputEntry? ToLocation(MappingContext ctx, V2Repetition pl, string path)
    {
        const string ig = IgMaps.PlLocation;
        if (!pl.HasValue)
        {
            if (pl.IsExplicitNull) ctx.Claim(V2Read.LeafPos(pl.Comp(1)), $"{path}(Location)", ig); // "" → reported as ExplicitNull
            return null;
        }

        // General → specific, so partOf can point at the already-created parent.
        (int Comp, string? PhysicalType, string Label)[] levels =
        [
            (4, "si", "facility"),
            (7, "bu", "building"),
            (1, null, "point of care"), // IG assigns "/extension??-poc/", which is not a code (MD-015)
            (8, "lvl", "floor"),
            (2, "ro", "room"),
            (3, "bd", "bed"),
        ];

        OutputEntry? parent = null;
        var chainKey = string.Empty;
        foreach (var (comp, physicalType, label) in levels)
        {
            var c = pl.Comp(comp);
            if (!c.HasValue)
            {
                if (c.IsPopulated) V2Read.Take(ctx, c.AsComposite(), 1, $"{path}({label}).identifier.value", ig); // claim "" as ExplicitNull
                continue;
            }

            // Each PL component is an HD in v2.5+; HD.1 is the location's own id. Other HD parts stay Unmapped.
            var value = V2Read.Take(ctx, c.AsComposite(), 1, $"{path}({label}).identifier.value", ig);
            if (value is null)
            {
                continue;
            }

            chainKey += "/" + label + ":" + value;
            var loc = new Location
            {
                Mode = Location.LocationMode.Instance,
                Identifier = [new Identifier { Value = value }],
            };
            if (physicalType is not null)
            {
                loc.PhysicalType = new CodeableConcept(PhysicalTypeSystem, physicalType);
            }

            if (parent is not null)
            {
                loc.PartOf = parent.Reference();
            }

            parent = ctx.Add(loc, "pl|" + chainKey, RequestPlan.Create("Location"));
        }

        if (parent is null)
        {
            return null;
        }

        var leaf = (Location)parent.Resource;
        leaf.Description = V2Read.Take(ctx, pl, 9, $"{path}.description", ig);

        // PL.10 comprehensive location identifier (EI) → identifier[2] of the most specific location only (MD-015).
        var ei = pl.Comp(10).AsComposite();
        if (V2Read.Take(ctx, ei, 1, $"{path}.identifier[2].value", ig) is { } comprehensive)
        {
            leaf.Identifier.Add(new Identifier { Value = comprehensive });
        }

        if (ctx.Mode == OutputMode.Transaction)
        {
            ctx.Info(IssueCodes.NoStableIdentity, pl.Position, "Locations have no identifier system; transaction will create them unconditionally (MD-010)");
        }

        return parent;
    }
}
