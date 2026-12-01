using Hl7.Fhir.Model;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Mapping.DataTypes;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Mapping.Segments;

/// <summary>
/// MSH → Bundle (identifier, timestamp), MessageHeader, and the two MSH Provenance resources.
/// FHIR modelling: MessageHeader is the envelope of a FHIR message (entry[0]); it says what event happened
/// (eventCoding), who sent it (source/sender) and to whom (destination).
/// </summary>
[IgMap(IgMaps.MshBundle)]
[IgMap(IgMaps.MshMessageHeader)]
[IgMap(IgMaps.MshProvenanceSource)]
[IgMap(IgMaps.MshProvenanceTransformation)]
public static class MshMapper
{
    public const string ProvenanceActivitySystem = "http://hl7.org/fhir/uv/v2mappings/CodeSystem/provenance-activity-type-v2-to-fhir";
    private const string ParticipantTypeSystem = "http://terminology.hl7.org/CodeSystem/provenance-participant-type";

    public static OutputEntry Map(MappingContext ctx)
    {
        var msh = ctx.Message.Msh;
        var p = msh.Position;

        ctx.Ignore(p.WithField(1), "field separator: defines the encoding, not content");
        ctx.Ignore(p.WithField(2), "encoding characters: define the encoding, not content");
        if (msh.Field(12).IsPopulated) ctx.Ignore(p.WithField(12), "v2 version: no FHIR target in IG 1.0.0; the FHIR output is version-independent");
        if (msh.Field(15).IsPopulated) ctx.Ignore(p.WithField(15), "accept acknowledgment type: v2 transport behaviour, no FHIR target");
        if (msh.Field(16).IsPopulated) ctx.Ignore(p.WithField(16), "application acknowledgment type: v2 transport behaviour, no FHIR target");
        if (msh.Field(18).IsPopulated) ctx.Ignore(p.WithField(18), "character set: consumed while decoding the message");

        // ---- Bundle (IG MSH[Bundle])
        if (V2Read.Take(ctx, msh.Field(10).Rep(1), 1, "Bundle.identifier.value", IgMaps.MshBundle) is { } controlId)
        {
            ctx.BundleIdentifier = new Identifier(ctx.Profile.MessageControlIdSystem, controlId);
        }

        var msh7 = msh.Field(7).Rep(1).Comp(1);
        var timestamp = V2Read.TakeInstant(ctx, msh7, "Bundle.timestamp", IgMaps.MshBundle);
        if (timestamp is not null)
        {
            ctx.BundleTimestamp = DateTimeOffset.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture);
        }

        // ---- MessageHeader (IG MSH[MessageHeader])
        var mh = new MessageHeader();
        var msg = msh.Field(9).Rep(1);
        var trigger = V2Read.Take(ctx, msg, 2, "MessageHeader.eventCoding.code", IgMaps.MsgCoding);
        var display = string.Join('^', new[] { V2Read.Peek(msg, 1), V2Read.Peek(msg, 2), V2Read.Peek(msg, 3) }.Where(s => s is not null));

        // IG MSG[Coding] assigns display = MSG.1^MSG.2^MSG.3, but that is not the v2-0003 display for the code and the
        // validator rejects it. The coding carries no display; message code and structure go to Provenance.activity (MD-023).
        mh.Event = new Coding("http://terminology.hl7.org/CodeSystem/v2-0003", trigger);
        if (msg.Comp(1).HasValue) ctx.Ignore(V2Read.LeafPos(msg.Comp(1)), "message code is implied by the trigger event (MD-023)");
        if (msg.Comp(3).HasValue) ctx.Ignore(V2Read.LeafPos(msg.Comp(3)), "message structure is implied by the trigger event and IG message map (MD-023)");

        mh.Source = Source(ctx, msh);

        var sender = msh.Field(4).Rep(1);
        var senderOrg = IdentifierConverter.ToOrganization(ctx, sender, "MessageHeader.sender");
        if (senderOrg is not null)
        {
            mh.Sender = senderOrg.Reference();
            if (V2Read.Take(ctx, msh.Field(17).Rep(1), 1, "MessageHeader.sender(Organization.address.country)", IgMaps.MshMessageHeader) is { } country)
            {
                ((Organization)senderOrg.Resource).Address.Add(new Address { Country = country });
            }
        }

        if (Destination(ctx, msh) is { } dest)
        {
            mh.Destination.Add(dest);
        }

        // MSH-11 processing id → meta.tag (IG PT[Meta])
        if (V2Read.Take(ctx, msh.Field(11).Rep(1), 1, "MessageHeader.meta.tag[1].code", "datatype-pt-to-meta") is { } pid)
        {
            mh.Meta = new Meta();
            mh.Meta.Tag.Add(new Coding("http://terminology.hl7.org/CodeSystem/v2-0103", pid));
            if (V2Read.Take(ctx, msh.Field(11).Rep(1), 2, "MessageHeader.meta.tag[2].code", "datatype-pt-to-meta") is { } mode)
            {
                mh.Meta.Tag.Add(new Coding("http://terminology.hl7.org/CodeSystem/v2-0207", mode));
            }
        }

        OutputEntry? responsible = null;
        var xon = msh.Field(22).Rep(1);
        if (xon.HasValue)
        {
            responsible = XonOrganization(ctx, xon, "MessageHeader.responsible");
            if (responsible is not null) mh.Responsible = responsible.Reference();
        }

        var mhEntry = ctx.Add(mh, "mh|" + ctx.MessageKey, RequestPlan.Create("MessageHeader"));

        // ---- Provenance[1]: source of the message (IG MSH[Provenance-Source]); only when a sending org is known.
        // IG: agent from MSH-22 (responsible org) if valued, else MSH-4 (sending facility).
        var author = responsible ?? senderOrg;
        if (author is not null)
        {
            var prov = new Provenance
            {
                Target = [mhEntry.Reference()],
                Activity = new CodeableConcept { Coding = [new Coding { Display = "message - " + display }] },
            };
            if (timestamp is not null)
            {
                prov.RecordedElement = new Instant(DateTimeOffset.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture));
            }
            prov.Agent.Add(new Provenance.AgentComponent
            {
                Type = new CodeableConcept(ParticipantTypeSystem, "author"),
                Who = author.Reference(),
            });

            if (prov.RecordedElement is null)
            {
                // MSH-7 claims belong to Bundle.timestamp and are unaffected; nothing else was claimed for this Provenance.
                V2Read.RequiredMissing(ctx, p.WithField(7), "Provenance.recorded", "message-source Provenance not created");
            }
            else
            {
                ctx.Add(prov, "prov-source|" + ctx.MessageKey, RequestPlan.Create("Provenance"));
            }
        }

        return mhEntry;
    }

    /// <summary>
    /// Provenance[2]: the v2→FHIR transformation itself (IG MSH[Provenance-Transformation]). Added after all other
    /// resources so it can target them (MD-018). recorded = injected clock.
    /// </summary>
    public static void AddTransformationProvenance(MappingContext ctx)
    {
        var device = new Device();
        device.DeviceName.Add(new Device.DeviceNameComponent { Name = ctx.Profile.Transformer.Name, Type = DeviceNameType.ManufacturerName });
        if (ctx.Profile.Transformer.Version is { } v)
        {
            device.Version.Add(new Device.VersionComponent { Value = v });
        }

        var deviceEntry = ctx.Add(device, "transformer|" + ctx.Profile.Transformer.Name + "|" + ctx.Profile.Transformer.Version,
            RequestPlan.Create("Device"));

        var prov = new Provenance
        {
            Recorded = ctx.Clock.UtcNow,
            Activity = new CodeableConcept(ProvenanceActivitySystem, "v2-fhir-transformation"),
        };
        prov.Agent.Add(new Provenance.AgentComponent
        {
            Type = new CodeableConcept(ParticipantTypeSystem, "assembler"),
            Who = deviceEntry.Reference(),
        });

        foreach (var e in ctx.Entries.Where(e => e.Resource is not Provenance && e.Resource is not Device))
        {
            prov.Target.Add(e.Reference());
        }

        ctx.Add(prov, "prov-transform|" + ctx.MessageKey, RequestPlan.Create("Provenance"));
    }

    /// <summary>MSH-3 → MessageHeader.source (IG HD[MessageHeader.source-endpoint], used when MSH-24 is not valued).</summary>
    private static MessageHeader.MessageSourceComponent Source(MappingContext ctx, V2Segment msh)
    {
        const string ig = IgMaps.HdSourceEndpoint;
        var src = new MessageHeader.MessageSourceComponent();
        var hd = msh.Field(3).Rep(1);
        var ns = V2Read.Peek(hd, 1);
        var uid = V2Read.Peek(hd, 2);
        var type = V2Read.Peek(hd, 3);
        var endpoint = Endpoint(uid, type);

        if (endpoint is not null)
        {
            src.Endpoint = endpoint;
            V2Read.Take(ctx, hd, 2, "MessageHeader.source.endpoint", ig);
            V2Read.Take(ctx, hd, 3, "MessageHeader.source.endpoint", ig);
            src.Name = V2Read.Take(ctx, hd, 1, "MessageHeader.source.name", IgMaps.HdOrganization);
        }
        else
        {
            // IG: name = HD.1, or "HD.1 - HD.3:HD.2" when HD.2 has an unrecognised type; endpoint gets data-absent-reason.
            if (uid is not null)
            {
                src.Name = $"{ns} - {type}:{uid}";
                V2Read.Take(ctx, hd, 1, "MessageHeader.source.name", ig);
                V2Read.Take(ctx, hd, 2, "MessageHeader.source.name", ig);
                V2Read.Take(ctx, hd, 3, "MessageHeader.source.name", ig);
            }
            else
            {
                src.Name = V2Read.Take(ctx, hd, 1, "MessageHeader.source.name", ig);
            }

            src.EndpointElement = new FhirUrl();
            src.EndpointElement.Extension.Add(DemographicConverters.DataAbsent("unknown"));
        }

        if (msh.Field(24).IsPopulated)
        {
            ctx.Warn(IssueCodes.UnmappedCode, msh.Position.WithField(24), "MSH-24 sending network address is not mapped in this milestone");
        }

        return src;
    }

    /// <summary>MSH-5 / MSH-6 → MessageHeader.destination (IG HD[MessageHeader.destination-endpoint]; Device target omitted, MD-016).</summary>
    private static MessageHeader.MessageDestinationComponent? Destination(MappingContext ctx, V2Segment msh)
    {
        const string ig = IgMaps.HdDestinationEndpoint;
        var app = msh.Field(5).Rep(1);
        var fac = msh.Field(6).Rep(1);
        if (!app.HasValue && !fac.HasValue)
        {
            return null;
        }

        var d = new MessageHeader.MessageDestinationComponent { Name = V2Read.Take(ctx, app, 1, "MessageHeader.destination.name", ig) };
        var endpoint = Endpoint(V2Read.Peek(app, 2), V2Read.Peek(app, 3));
        if (endpoint is not null && V2Read.Peek(app, 3) is "ISO" or "UUID")
        {
            d.Endpoint = endpoint;
            V2Read.Take(ctx, app, 2, "MessageHeader.destination.endpoint", ig);
            V2Read.Take(ctx, app, 3, "MessageHeader.destination.endpoint", ig);
        }
        else
        {
            d.EndpointElement = new FhirUrl();
            d.EndpointElement.Extension.Add(DemographicConverters.DataAbsent("unknown"));
        }

        if (IdentifierConverter.ToOrganization(ctx, fac, "MessageHeader.destination.receiver") is { } recv)
        {
            d.Receiver = recv.Reference();
        }

        return d;
    }

    private static string? Endpoint(string? uid, string? type) => uid is null
        ? null
        : type switch
        {
            "ISO" => "urn:oid:" + uid,
            "UUID" => "urn:uuid:" + uid,
            "DNS" => "urn:dns:" + uid,
            "URI" when Uri.TryCreate(uid, UriKind.Absolute, out _) => uid, // IG says "urn:uri:"+HD.2, not a URN namespace (MD-019)
            _ => null,
        };

    /// <summary>XON → Organization per IG XON[Organization] (name, identifier).</summary>
    internal static OutputEntry? XonOrganization(MappingContext ctx, V2Repetition xon, string path)
    {
        const string ig = "datatype-xon-to-organization";
        var org = new Organization { Name = V2Read.Take(ctx, xon, 1, $"{path}(Organization).name", ig) };
        var value = V2Read.Take(ctx, xon, 10, $"{path}(Organization).identifier.value", ig) ?? V2Read.Take(ctx, xon, 3, $"{path}(Organization).identifier.value", ig);
        if (value is not null)
        {
            var id = new Identifier { Value = value };
            IdentifierConverter.ApplyAssigningAuthority(ctx, id, xon.Comp(6), $"{path}(Organization).identifier");
            if (xon.Comp(7).HasValue)
            {
                var code = CodeConverter.TranslateCode(ctx, xon.Comp(7), $"{path}(Organization).identifier.type", "table-hl70203-to-v2-0203", Terminology.CodingSystems.V2Table(203));
                if (code is not null) id.Type = new CodeableConcept(Terminology.CodingSystems.V2Table(203), code);
            }

            org.Identifier.Add(id);
        }

        if (org.Name is null && org.Identifier.Count == 0)
        {
            return null;
        }

        var sysId = org.Identifier.FirstOrDefault(i => i.System is not null);
        return ctx.Add(org, $"xon|{org.Name}|{value}",
            sysId is not null ? RequestPlan.ConditionalCreate("Organization", sysId.System, sysId.Value) : RequestPlan.Create("Organization"));
    }
}
