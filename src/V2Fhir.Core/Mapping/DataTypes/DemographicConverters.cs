using System.Globalization;
using Hl7.Fhir.Model;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Mapping.DataTypes;

/// <summary>XPN → HumanName, XAD → Address, XTN → ContactPoint.</summary>
[IgMap(IgMaps.XpnHumanName)]
[IgMap(IgMaps.XadAddress)]
[IgMap(IgMaps.XtnContactPoint)]
public static class DemographicConverters
{
    /// <summary>
    /// XPN → HumanName per IG XPN[HumanName]. Returns 0..2 names: the name itself and, if XPN.15 is valued,
    /// a second HumanName with use = nickname (IG row XPN.15 → [2].given / [2].use).
    /// XPN.3 is kept as one given name; the IG leaves splitting "Mary Anne" open and we do not guess (MD-013).
    /// </summary>
    public static List<HumanName> ToHumanNames(MappingContext ctx, V2Repetition xpn, string path)
    {
        const string ig = IgMaps.XpnHumanName;
        var names = new List<HumanName>();
        var n = new HumanName();

        // XPN.1 is FN; FN.1 (surname) → family. Other FN subcomponents have no IG target and stay Unmapped.
        var fn = xpn.Comp(1).AsComposite();
        n.Family = V2Read.Take(ctx, fn, 1, $"{path}.family", ig);
        if (V2Read.Take(ctx, xpn, 2, $"{path}.given[1]", ig) is { } g1) n.GivenElement.Add(new FhirString(g1));
        if (V2Read.Take(ctx, xpn, 3, $"{path}.given[2]", ig) is { } g2) n.GivenElement.Add(new FhirString(g2));
        if (V2Read.Take(ctx, xpn, 4, $"{path}.suffix[1]", ig) is { } s1) n.SuffixElement.Add(new FhirString(s1));
        if (V2Read.Take(ctx, xpn, 5, $"{path}.prefix", ig) is { } p) n.PrefixElement.Add(new FhirString(p));
        if (V2Read.Take(ctx, xpn, 6, $"{path}.suffix[2]", ig) is { } s2) n.SuffixElement.Add(new FhirString(s2));
        if (V2Read.Take(ctx, xpn, 14, $"{path}.suffix[3]", ig) is { } s3) n.SuffixElement.Add(new FhirString(s3));

        n.Use = CodeConverter.ToEnum<HumanName.NameUse>(ctx, xpn.Comp(7), $"{path}.use", "table-hl70200-to-name-use", "http://hl7.org/fhir/name-use");

        if (xpn.Comp(11).HasValue)
        {
            var order = CodeConverter.TranslateCode(ctx, xpn.Comp(11), $"{path}.extension(humanname-assembly-order)", "table-hl70444-to-v2-0444", "http://terminology.hl7.org/CodeSystem/v2-0444");
            if (order is not null) n.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/humanname-assembly-order", new Code(order)));
        }

        n.Period = ReadPeriod(ctx, xpn, 10, 12, 13, $"{path}.period", ig);

        if (HasContent(n)) names.Add(n);

        if (V2Read.Take(ctx, xpn, 15, $"{path}[2].given", ig) is { } nick)
        {
            var nn = new HumanName { Use = HumanName.NameUse.Nickname };
            nn.GivenElement.Add(new FhirString(nick));
            names.Add(nn);
        }

        return names;
    }

    /// <summary>XAD → Address per IG XAD[Address].</summary>
    public static Address? ToAddress(MappingContext ctx, V2Repetition xad, string path)
    {
        const string ig = IgMaps.XadAddress;
        var a = new Address();

        // XAD.1 is SAD: street/mailing address, street name, dwelling number → line[1-3].
        var sad = xad.Comp(1).AsComposite();
        for (var i = 1; i <= 3; i++)
        {
            if (V2Read.Take(ctx, sad, i, $"{path}.line", ig) is { } l) a.LineElement.Add(new FhirString(l));
        }

        if (V2Read.Take(ctx, xad, 2, $"{path}.line", ig) is { } other) a.LineElement.Add(new FhirString(other));
        if (V2Read.Take(ctx, xad, 19, $"{path}.line", ig) is { } addressee) a.LineElement.Add(new FhirString(addressee));
        a.City = V2Read.Take(ctx, xad, 3, $"{path}.city", ig);
        a.State = V2Read.Take(ctx, xad, 4, $"{path}.state", ig);
        a.PostalCode = V2Read.Take(ctx, xad, 5, $"{path}.postalCode", ig);
        a.Country = V2Read.Take(ctx, xad, 6, $"{path}.country", ig);
        a.District = V2Read.Take(ctx, xad, 9, $"{path}.district", ig);

        if (xad.Comp(7).HasValue)
        {
            // XAD.7 address type maps to both Address.use and Address.type (two IG ConceptMaps). If neither maps, it stays Unmapped.
            var code = xad.Comp(7);
            var use = ctx.Maps.Translate("table-hl70190-to-address-use", code.Value.Text!.Trim()).InSystem("http://hl7.org/fhir/address-use");
            var type = ctx.Maps.Translate("table-hl70190-to-address-type", code.Value.Text!.Trim()).InSystem("http://hl7.org/fhir/address-type");
            if (use is not null) a.Use = CodeConverter.ToEnum<Address.AddressUse>(ctx, code, $"{path}.use", "table-hl70190-to-address-use", "http://hl7.org/fhir/address-use");
            if (type is not null) a.Type = CodeConverter.ToEnum<Address.AddressType>(ctx, code, $"{path}.type", "table-hl70190-to-address-type", "http://hl7.org/fhir/address-type");
            if (use is null && type is null)
            {
                ctx.Warn(Diagnostics.IssueCodes.UnmappedCode, V2Read.LeafPos(code), "address type has no FHIR use or type in the IG ConceptMaps");
            }
        }

        if (V2Read.Take(ctx, xad, 10, $"{path}.extension(iso21090-ADXP-censusTract)", ig) is { } tract)
        {
            a.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/iso21090-ADXP-censusTract", new FhirString(tract)));
        }

        a.Period = ReadPeriod(ctx, xad, 12, 13, 14, $"{path}.period", ig);

        return a.LineElement.Count > 0 || a.City is not null || a.State is not null || a.PostalCode is not null
            || a.Country is not null || a.District is not null || a.Extension.Count > 0
            ? a
            : null;
    }

    /// <summary>XTN → ContactPoint per IG XTN[ContactPoint], including its value-selection conditions.</summary>
    public static ContactPoint? ToContactPoint(MappingContext ctx, V2Repetition xtn, string path, ContactPoint.ContactPointUse? defaultUse)
    {
        const string ig = IgMaps.XtnContactPoint;
        var mark = ctx.Mark();
        var cp = new ContactPoint();
        var equip = V2Read.Peek(xtn, 3);
        var isEmail = equip is "Internet" or "X.400";

        // System (XTN.3), with the IG fallbacks.
        if (equip is not null)
        {
            var r = ctx.Maps.Translate("table-hl70202-to-contact-point-system", equip);
            if (r.InSystem("http://hl7.org/fhir/contact-point-system") is { } sys)
            {
                cp.System = Hl7.Fhir.Utility.EnumUtility.ParseLiteral<ContactPoint.ContactPointSystem>(sys.Code);
                ctx.Claim(V2Read.LeafPos(xtn.Comp(3)), $"{path}.system", "table-hl70202-to-contact-point-system");
            }

            if (r.InSystem("http://hl7.org/fhir/contact-point-use") is { } use)
            {
                // e.g. CP (cellular phone) → use = mobile. The IG gives it no system; see below.
                cp.Use = Hl7.Fhir.Utility.EnumUtility.ParseLiteral<ContactPoint.ContactPointUse>(use.Code);
                ctx.Claim(V2Read.LeafPos(xtn.Comp(3)), $"{path}.use", "table-hl70202-to-contact-point-system");
            }

            if (r.Targets.Count == 0)
            {
                ctx.Warn(Diagnostics.IssueCodes.UnmappedCode, V2Read.LeafPos(xtn.Comp(3)), "telecommunication equipment type not in IG ConceptMap table-hl70202-to-contact-point-system");
            }
        }
        else if (V2Read.Valued(xtn, 4))
        {
            cp.System = ContactPoint.ContactPointSystem.Email; // IG: IF XTN.3 NOT VALUED AND XTN.4 VALUED
            isEmail = true;
        }

        // Value
        if (isEmail)
        {
            cp.Value = V2Read.Take(ctx, xtn, 4, $"{path}.value", ig);
        }
        else
        {
            var country = V2Read.Peek(xtn, 5);
            var area = V2Read.Peek(xtn, 6);
            var local = V2Read.Peek(xtn, 7);
            var ext = V2Read.Peek(xtn, 8);
            if (V2Read.Valued(xtn, 12))
            {
                cp.Value = V2Read.Take(ctx, xtn, 12, $"{path}.value", ig);
            }
            else if (area is not null && local is not null)
            {
                cp.Value = (country is not null ? "+" + country + " " : string.Empty) + area + " " + local + (ext is not null ? " X" + ext : string.Empty);
            }
            else if (local is not null)
            {
                cp.Value = local + (ext is not null ? " X" + ext : string.Empty); // MD-014: IG has no row for XTN.7 without XTN.6
            }
            else
            {
                cp.Value = V2Read.Take(ctx, xtn, 1, $"{path}.value", ig);
            }

            if (xtn.Comp(1).HasValue && (V2Read.Valued(xtn, 7) || V2Read.Valued(xtn, 12)))
            {
                ctx.Ignore(V2Read.LeafPos(xtn.Comp(1)), "IG XTN[ContactPoint]: XTN.1 is used only when XTN.7 and XTN.12 are empty");
            }

            AddPartExtension(ctx, cp, xtn, 5, "contactpoint-country", path);
            AddPartExtension(ctx, cp, xtn, 6, "contactpoint-area", path);
            AddPartExtension(ctx, cp, xtn, 7, "contactpoint-local", path);
            AddPartExtension(ctx, cp, xtn, 8, "contactpoint-extension", path);
        }

        if (cp.ValueElement is not null && cp.System is null)
        {
            // FHIR cpt-2: a system is required when a value is present. The IG's data-absent-reason on system fails R4
            // validation (required binding), so we use the site's default or do not emit the ContactPoint (MD-027).
            if (ctx.Profile.DefaultTelecomSystem is { } def)
            {
                cp.System = Hl7.Fhir.Utility.EnumUtility.ParseLiteral<ContactPoint.ContactPointSystem>(def);
                ctx.Info(Diagnostics.IssueCodes.SiteDefaultApplied, xtn.Position, "no telecom equipment type; site defaultTelecomSystem applied");
            }
            else
            {
                ctx.Warn(Diagnostics.IssueCodes.RequiredSourceMissing, xtn.Position,
                    "telecom has a number but no equipment type (XTN.3) and no defaultTelecomSystem is configured; not emitted");
                ctx.Rollback(mark);
                return null;
            }
        }

        if (xtn.Comp(2).HasValue)
        {
            var use = CodeConverter.ToEnum<ContactPoint.ContactPointUse>(ctx, xtn.Comp(2), $"{path}.use", "table-hl70201-to-contact-point-use", "http://hl7.org/fhir/contact-point-use");
            if (use is not null) cp.Use = use;
        }
        else if (cp.Use is null && defaultUse is not null)
        {
            cp.Use = defaultUse; // IG PID-13 → home / PID-14 → work when XTN.2 is not valued
        }

        cp.Period = V2Read.Period(ctx, xtn.Comp(13), xtn.Comp(14), $"{path}.period", ig);

        if (V2Read.Peek(xtn, 18) is { } rank)
        {
            if (int.TryParse(rank, NumberStyles.None, CultureInfo.InvariantCulture, out var rk) && rk > 0)
            {
                cp.Rank = rk;
                V2Read.Take(ctx, xtn, 18, $"{path}.rank", ig);
            }
            else
            {
                ctx.Warn(Diagnostics.IssueCodes.BadNumber, V2Read.LeafPos(xtn.Comp(18)), "XTN.18 is not a positive integer");
            }
        }

        return cp.ValueElement is null && cp.System is null ? null : cp;
    }

    public static Extension DataAbsent(string reason) =>
        new("http://hl7.org/fhir/StructureDefinition/data-absent-reason", new Code(reason));

    /// <summary>
    /// XTN.5-8 → contactpoint-country/area/local/extension. The IG puts them on ContactPoint, but the current definitions
    /// (hl7.fhir.uv.extensions.r4, a dependency of the IG package) restrict them to ContactPoint.value (MD-024).
    /// </summary>
    private static void AddPartExtension(MappingContext ctx, ContactPoint cp, V2Repetition xtn, int comp, string ext, string path)
    {
        if (V2Read.Take(ctx, xtn, comp, $"{path}.value.extension({ext})", IgMaps.XtnContactPoint) is { } v)
        {
            cp.ValueElement ??= new FhirString();
            cp.ValueElement.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/" + ext, new FhirString(v)));
        }
    }

    private static Period? ReadPeriod(MappingContext ctx, V2Repetition r, int drComp, int startComp, int endComp, string path, string ig)
    {
        if (V2Read.Valued(r, startComp) || V2Read.Valued(r, endComp))
        {
            return V2Read.Period(ctx, r.Comp(startComp), r.Comp(endComp), path, ig);
        }

        var dr = r.Comp(drComp).AsComposite(); // DR: start & end as subcomponents
        return V2Read.Period(ctx, dr.Comp(1), dr.Comp(2), path, ig);
    }

    private static bool HasContent(HumanName n) =>
        n.Family is not null || n.GivenElement.Count > 0 || n.PrefixElement.Count > 0 || n.SuffixElement.Count > 0;
}
