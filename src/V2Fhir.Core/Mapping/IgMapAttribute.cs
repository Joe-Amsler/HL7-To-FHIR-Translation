namespace V2Fhir.Core.Mapping;

/// <summary>
/// Cites the IG 1.0.0 map a class implements. <paramref name="conceptMapId"/> is the ConceptMap id in package
/// <c>hl7.fhir.uv.v2mappings#1.0.0</c>; the page is <c>http://hl7.org/fhir/uv/v2mappings/STU1/ConceptMap-{id}.html</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class IgMapAttribute(string conceptMapId) : Attribute
{
    public string ConceptMapId { get; } = conceptMapId;

    public string Url => IgMaps.Url(ConceptMapId);
}

public static class IgMaps
{
    public const string Base = "http://hl7.org/fhir/uv/v2mappings/STU1/";

    public static string Url(string conceptMapId) => $"{Base}ConceptMap-{conceptMapId}.html";

    // Data types
    public const string CxIdentifier = "datatype-cx-to-identifier";
    public const string XpnHumanName = "datatype-xpn-to-humanname";
    public const string XadAddress = "datatype-xad-to-address";
    public const string XtnContactPoint = "datatype-xtn-to-contactpoint";
    public const string CweCodeableConcept = "datatype-cwe-to-codeableconcept";
    public const string CweCoding = "datatype-cwe-to-coding";
    public const string CweCode = "datatype-cwe-to-code";
    public const string HdOrganization = "datatype-hd-to-organization";
    public const string HdUri = "datatype-hd-to-uri";
    public const string HdSourceEndpoint = "datatype-hd-endpoint-to-messageheader-source";
    public const string HdDestinationEndpoint = "datatype-hd-endpoint-to-messageheader-destination";
    public const string XcnPractitioner = "datatype-xcn-to-practitioner";
    public const string PlLocation = "datatype-pl-to-location";
    public const string DtmDateTime = "datatype-dtm-to-datetime";
    public const string MsgMessageHeader = "datatype-msg-to-messageheader";
    public const string MsgCoding = "datatype-msg-to-coding";

    // Segments
    public const string MshBundle = "segment-msh-to-bundle";
    public const string MshMessageHeader = "segment-msh-to-messageheader";
    public const string MshProvenanceSource = "segment-msh-source-to-provenance";
    public const string MshProvenanceTransformation = "segment-msh-transformation-to-provenance";
    public const string MshProvenanceOperator = "segment-msh-operator-to-provenance";
    public const string EvnProvenance = "segment-evn-to-provenance";
    public const string PidPatient = "segment-pid-to-patient";
    public const string PidAccount = "segment-pid-to-account";
    public const string PidProvenance = "segment-pid-patient-to-provenance";
    public const string Pv1Encounter = "segment-pv1-to-encounter";
    public const string Pv1Patient = "segment-pv1-to-patient";

    // Messages
    public const string AdtA01 = "message-adt-a01-to-bundle";
}
