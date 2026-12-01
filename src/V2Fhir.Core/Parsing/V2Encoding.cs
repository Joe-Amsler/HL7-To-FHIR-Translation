namespace V2Fhir.Core.Parsing;

/// <summary>Delimiters declared in MSH-1 and MSH-2. Any characters are allowed as long as they are distinct and not alphanumeric.</summary>
public sealed record V2Encoding(char Field, char Component, char Repetition, char Escape, char Subcomponent, char? Truncation)
{
    public static V2Encoding Default { get; } = new('|', '^', '~', '\\', '&', null);

    /// <summary>The MSH-2 text as declared (4 or 5 characters).</summary>
    public string EncodingCharacters =>
        Truncation is { } t
            ? string.Concat(Component, Repetition, Escape, Subcomponent, t)
            : string.Concat(Component, Repetition, Escape, Subcomponent);

    /// <summary>Validates delimiters; returns null when valid, else a value-free reason.</summary>
    public static string? Validate(char field, string encodingChars)
    {
        if (encodingChars.Length is < 4 or > 5)
        {
            return "MSH-2 must have 4 or 5 characters";
        }

        var all = (field + encodingChars).ToCharArray();
        if (all.Any(char.IsLetterOrDigit) || all.Any(char.IsWhiteSpace))
        {
            return "delimiters must not be letters, digits or whitespace";
        }

        return all.Distinct().Count() != all.Length ? "delimiters must be distinct" : null;
    }
}
