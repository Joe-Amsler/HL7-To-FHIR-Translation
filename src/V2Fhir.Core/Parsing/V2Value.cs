namespace V2Fhir.Core.Parsing;

/// <summary>The three states of an HL7 v2 leaf value.</summary>
public enum V2ValueKind
{
    /// <summary>Not sent (empty between delimiters, or beyond the last delimiter). Means "no information".</summary>
    Absent,

    /// <summary>The v2 explicit null <c>""</c>. Means "this value is deliberately empty / delete it".</summary>
    ExplicitNull,

    /// <summary>A populated value (escape sequences already decoded).</summary>
    Value,
}

/// <summary>A decoded HL7 v2 leaf (subcomponent) value.</summary>
public readonly record struct V2Value
{
    private V2Value(V2ValueKind kind, string? text)
    {
        Kind = kind;
        Text = text;
    }

    public static V2Value Absent { get; } = new(V2ValueKind.Absent, null);

    public static V2Value ExplicitNull { get; } = new(V2ValueKind.ExplicitNull, null);

    public static V2Value Of(string decoded) =>
        string.IsNullOrEmpty(decoded) ? Absent : new V2Value(V2ValueKind.Value, decoded);

    public V2ValueKind Kind { get; }

    /// <summary>Decoded text; non-null only when <see cref="Kind"/> is <see cref="V2ValueKind.Value"/>.</summary>
    public string? Text { get; }

    public bool HasValue => Kind == V2ValueKind.Value;

    public bool IsExplicitNull => Kind == V2ValueKind.ExplicitNull;

    /// <summary>True when the sender put something in the position (a value or <c>""</c>).</summary>
    public bool IsPopulated => Kind != V2ValueKind.Absent;

    // Deliberately does not print the value: values must never leak into logs via ToString().
    public override string ToString() => Kind.ToString();
}
