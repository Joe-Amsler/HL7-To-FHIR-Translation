using System.Text;
using System.Text.RegularExpressions;
using V2Fhir.Core.Diagnostics;

namespace V2Fhir.Core.Parsing;

/// <summary>Thrown when a message cannot be parsed at all. The message is value-free.</summary>
public sealed class V2ParseException(string code, string detail, V2Position? position = null) : Exception(detail)
{
    public string Code { get; } = code;

    public V2Position? Position { get; } = position;
}

public sealed record V2ParseResult(V2Message Message, IReadOnlyList<Issue> Issues);

/// <summary>
/// Version-agnostic HL7 v2 (ER7 / pipe-and-hat) tokenizer.
/// Splitting order: segment → field → repetition → component → subcomponent, then escape decoding per leaf.
/// </summary>
public static partial class V2Parser
{
    [GeneratedRegex("^[A-Z][A-Z0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentName();

    /// <param name="text">One message. Segments may be separated by CR, LF or CRLF.</param>
    /// <param name="charset">Character set used for <c>\X..\</c> escapes (the message's declared charset).</param>
    public static V2ParseResult Parse(string text, Encoding? charset = null)
    {
        charset ??= Encoding.UTF8;
        var issues = new List<Issue>();
        var lines = SplitSegments(text);
        if (lines.Count == 0)
        {
            throw new V2ParseException(IssueCodes.EmptyInput, "message is empty");
        }

        var first = lines[0];
        if (first.Length < 8 || !first.StartsWith("MSH", StringComparison.Ordinal))
        {
            throw new V2ParseException(IssueCodes.MissingMsh, "message does not start with an MSH segment");
        }

        var fieldSep = first[3];
        var encEnd = first.IndexOf(fieldSep, 4);
        var encChars = encEnd < 0 ? first[4..] : first[4..encEnd];
        if (V2Encoding.Validate(fieldSep, encChars) is { } reason)
        {
            throw new V2ParseException(IssueCodes.BadEncodingCharacters, reason, new V2Position("MSH", 1, 2));
        }

        var enc = new V2Encoding(fieldSep, encChars[0], encChars[1], encChars[2], encChars[3], encChars.Length == 5 ? encChars[4] : null);

        var segments = new List<V2Segment>(lines.Count);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var name = line.Length >= 3 ? line[..3] : line;
            if (!SegmentName().IsMatch(name) || (line.Length > 3 && line[3] != fieldSep))
            {
                throw new V2ParseException(
                    IssueCodes.BadSegmentName,
                    $"segment {segments.Count + 1} does not start with a valid segment name followed by the field separator");
            }

            if (name == "MSH" && segments.Count > 0)
            {
                throw new V2ParseException(IssueCodes.BadSegmentName, "a second MSH segment was found inside one message; split messages before parsing");
            }

            occurrences[name] = occurrences.GetValueOrDefault(name) + 1;
            var segPos = new V2Position(name, occurrences[name]);
            segments.Add(new V2Segment(name, segments.Count, occurrences[name], ParseFields(line, name, segPos, enc, charset, issues)));
        }

        return new V2ParseResult(new V2Message(enc, segments), issues);
    }

    /// <summary>Splits on CR, LF or CRLF and drops empty lines (trailing terminators, blank lines between segments).</summary>
    internal static List<string> SplitSegments(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.Trim().Length > 0)
            .ToList();

    private static List<V2Field> ParseFields(string line, string name, V2Position segPos, V2Encoding enc, Encoding charset, List<Issue> issues)
    {
        var tokens = line.Split(enc.Field);
        var fields = new List<V2Field>();
        if (name == "MSH")
        {
            // MSH-1 is the field separator itself; MSH-2 the encoding characters. Neither is split nor decoded.
            fields.Add(Literal(segPos.WithField(1), enc.Field.ToString()));
            fields.Add(Literal(segPos.WithField(2), tokens.Length > 1 ? tokens[1] : string.Empty));
            for (var t = 2; t < tokens.Length; t++)
            {
                fields.Add(ParseField(tokens[t], segPos.WithField(t + 1), enc, charset, issues));
            }
        }
        else
        {
            for (var t = 1; t < tokens.Length; t++)
            {
                fields.Add(ParseField(tokens[t], segPos.WithField(t), enc, charset, issues));
            }
        }

        return fields;
    }

    private static V2Field Literal(V2Position pos, string text)
    {
        var rp = pos.WithRepetition(1);
        var cp = rp.WithComponent(1);
        return new V2Field(pos, [new V2Repetition(rp, [new V2Component(cp, [V2Value.Of(text)])])]);
    }

    private static V2Field ParseField(string raw, V2Position pos, V2Encoding enc, Encoding charset, List<Issue> issues)
    {
        if (raw.Length == 0)
        {
            return V2Field.Empty(pos);
        }

        var reps = raw.Split(enc.Repetition);
        var list = new List<V2Repetition>(reps.Length);
        for (var r = 0; r < reps.Length; r++)
        {
            var rp = pos.WithRepetition(r + 1);
            var comps = reps[r].Split(enc.Component);
            var cl = new List<V2Component>(comps.Length);
            for (var c = 0; c < comps.Length; c++)
            {
                var cp = rp.WithComponent(c + 1);
                var subs = comps[c].Split(enc.Subcomponent);
                var sl = new List<V2Value>(subs.Length);
                for (var s = 0; s < subs.Length; s++)
                {
                    sl.Add(Leaf(subs[s], cp.WithSubcomponent(s + 1), enc, charset, issues));
                }

                cl.Add(new V2Component(cp, sl));
            }

            list.Add(new V2Repetition(rp, cl));
        }

        return new V2Field(pos, list);
    }

    private static V2Value Leaf(string raw, V2Position pos, V2Encoding enc, Encoding charset, List<Issue> issues)
    {
        if (raw.Length == 0)
        {
            return V2Value.Absent;
        }

        if (raw == "\"\"")
        {
            return V2Value.ExplicitNull;
        }

        var decoded = V2Escape.Decode(raw, enc, charset, pos, issues);

        if (decoded.Trim().Length == 0)
        {
            // Whitespace carries no information and FHIR strings may not be blank; recorded, not silent (MD-004).
            issues.Add(Issue.Info(IssueCodes.WhitespaceOnlyValue, "parse", pos, "whitespace-only value treated as absent"));
            return V2Value.Absent;
        }

        return V2Value.Of(decoded);
    }
}
