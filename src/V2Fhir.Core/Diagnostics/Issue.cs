using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Diagnostics;

public enum IssueSeverity
{
    Information,
    Warning,
    Error,
}

/// <summary>
/// A diagnostic about a message. <b>Must never contain field values or identifiers.</b>
/// <see cref="Detail"/> is a fixed, value-free explanation (codes, counts, lengths, data types only).
/// </summary>
public sealed record Issue(IssueSeverity Severity, string Code, string Stage, V2Position? Position, string Detail)
{
    public static Issue Error(string code, string stage, V2Position? position, string detail) => new(IssueSeverity.Error, code, stage, position, detail);

    public static Issue Warning(string code, string stage, V2Position? position, string detail) => new(IssueSeverity.Warning, code, stage, position, detail);

    public static Issue Info(string code, string stage, V2Position? position, string detail) => new(IssueSeverity.Information, code, stage, position, detail);
}

/// <summary>Stable issue codes. Add new codes here; the agent and docs refer to them.</summary>
public static class IssueCodes
{
    // Ingest / parse
    public const string EmptyInput = "ingest.empty";
    public const string UnsupportedCharset = "ingest.unsupported-charset";
    public const string MissingMsh = "parse.missing-msh";
    public const string BadEncodingCharacters = "parse.bad-encoding-characters";
    public const string BadSegmentName = "parse.bad-segment-name";
    public const string UnterminatedEscape = "parse.unterminated-escape";
    public const string UnknownEscape = "parse.unknown-escape";
    public const string FormattingEscapeStripped = "parse.formatting-escape-stripped";
    public const string LocalEscapeKept = "parse.local-escape-kept";
    public const string CharsetEscapeKept = "parse.charset-escape-kept";
    public const string BadHexEscape = "parse.bad-hex-escape";
    public const string WhitespaceOnlyValue = "parse.whitespace-only-value";

    // Detect
    public const string MissingMessageType = "detect.missing-message-type";
    public const string UnsupportedMessageType = "detect.unsupported-message-type";

    // Structure
    public const string MissingRequiredSegment = "structure.missing-required-segment";

    // Data types
    public const string BadDateTime = "datatype.bad-datetime";
    public const string MissingTimeZone = "datatype.missing-timezone";
    public const string SiteTimeZoneApplied = "datatype.site-timezone-applied";
    public const string AmbiguousLocalTime = "datatype.ambiguous-local-time";
    public const string InvalidLocalTime = "datatype.invalid-local-time";
    public const string SecondsZeroFilled = "datatype.seconds-zero-filled";
    public const string PrecisionTooLow = "datatype.precision-too-low";
    public const string BadNumber = "datatype.bad-number";

    // Mapping
    public const string RequiredSourceMissing = "map.required-source-missing";
    public const string NullFlavorUsed = "map.nullflavor-used";
    public const string SiteDefaultApplied = "map.site-default-applied";
    public const string InvertedPeriod = "map.inverted-period";
    public const string UnmappedCode = "map.unmapped-code";
    public const string UnknownCodingSystem = "map.unknown-coding-system";
    public const string UnresolvedIdentifierSystem = "map.unresolved-identifier-system";
    public const string NoStableIdentity = "map.no-stable-identity";
    public const string RepetitionDropped = "map.repetition-beyond-fhir-cardinality";
    public const string ExplicitNullOmitted = "map.explicit-null";
    public const string MapperException = "map.exception";

    // Validate
    public const string FhirValidation = "validate.fhir";
}
