using System.Text.Json;
using System.Text.Json.Serialization;
using V2Fhir.Core.Diagnostics;

namespace V2Fhir.Core.Report;

public enum FieldStatus
{
    /// <summary>Mapped to the listed FHIR path(s).</summary>
    Mapped,

    /// <summary>Deliberately not mapped; <see cref="ReportEntry.Reason"/> says why (IG condition, site config, delimiter field...).</summary>
    Ignored,

    /// <summary>The sender sent <c>""</c>; the target element was omitted (MD-002).</summary>
    ExplicitNull,

    /// <summary>Populated but nothing maps it. Never silent: this is the agent's work list.</summary>
    Unmapped,
}

public enum MessageOutcome
{
    /// <summary>Bundle produced; no warnings or errors and nothing unmapped.</summary>
    Success,

    /// <summary>Bundle produced; there are warnings or unmapped positions to review.</summary>
    SuccessWithWarnings,

    /// <summary>Bundle produced, but some elements could not be mapped because of errors (e.g. an invalid date).</summary>
    CompletedWithErrors,

    /// <summary>No Bundle: the message could not be parsed, its type is unsupported, or output failed validation.</summary>
    Failed,
}

/// <summary>One populated v2 leaf position. Contains <b>no value</b>, only its length.</summary>
public sealed record ReportEntry(
    string Position,
    string Field,
    string? FieldName,
    string? DataType,
    int Length,
    FieldStatus Status,
    IReadOnlyList<string> FhirPaths,
    IReadOnlyList<string> IgMaps,
    string? Reason);

public sealed record ReportSummary(int Populated, int Mapped, int Ignored, int ExplicitNull, int Unmapped, int Errors, int Warnings);

/// <summary>
/// The translation report for one message. Safe to log and to hand to the agent: it never holds field values.
/// </summary>
public sealed record TranslationReport
{
    public required int MessageIndex { get; init; }

    /// <summary>First 16 hex chars of SHA-256 of the message text: correlates without revealing content.</summary>
    public required string MessageHash { get; init; }

    public string? MessageType { get; init; }

    public string? IgMessageMap { get; init; }

    public required string OutputMode { get; init; }

    public required MessageOutcome Outcome { get; init; }

    public required ReportSummary Summary { get; init; }

    public required IReadOnlyList<Issue> Issues { get; init; }

    /// <summary>Segments present in the message that no mapper handles (all their fields are Unmapped).</summary>
    public required IReadOnlyList<string> UnhandledSegments { get; init; }

    public required IReadOnlyList<ReportEntry> Fields { get; init; }

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        NewLine = "\n", // not Environment.NewLine: output must be byte-identical on every OS (determinism)
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new PositionConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static TranslationReport FromJson(string json) =>
        JsonSerializer.Deserialize<TranslationReport>(json, JsonOptions) ?? throw new JsonException("empty report");

    private sealed class PositionConverter : JsonConverter<Parsing.V2Position?>
    {
        public override Parsing.V2Position? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var s = reader.GetString();
            return s is null ? null : PositionParser.Parse(s);
        }

        public override void Write(Utf8JsonWriter writer, Parsing.V2Position? value, JsonSerializerOptions options)
        {
            if (value is null) writer.WriteNullValue();
            else writer.WriteStringValue(value.Value.ToString());
        }
    }
}
