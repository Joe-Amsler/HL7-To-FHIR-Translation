using System.Globalization;
using System.Text;
using V2Fhir.Core.Diagnostics;

namespace V2Fhir.Core.Parsing;

/// <summary>
/// Decodes HL7 v2 escape sequences (v2.5.1 chapter 2.7). Applied to each leaf <i>after</i> splitting on delimiters,
/// so an escaped delimiter never creates a new field/component.
/// </summary>
public static class V2Escape
{
    public static string Decode(string raw, V2Encoding enc, Encoding charset, V2Position position, ICollection<Issue> issues)
    {
        var esc = enc.Escape;
        if (raw.IndexOf(esc, StringComparison.Ordinal) < 0)
        {
            return raw;
        }

        var sb = new StringBuilder(raw.Length);
        var i = 0;
        while (i < raw.Length)
        {
            var ch = raw[i];
            if (ch != esc)
            {
                sb.Append(ch);
                i++;
                continue;
            }

            var end = raw.IndexOf(esc, i + 1);
            if (end < 0)
            {
                // No closing escape char: keep the rest literally.
                issues.Add(Issue.Warning(IssueCodes.UnterminatedEscape, "parse", position, "escape sequence has no closing escape character; kept literally"));
                sb.Append(raw, i, raw.Length - i);
                break;
            }

            var seq = raw.Substring(i + 1, end - i - 1);
            AppendSequence(sb, seq, raw.Substring(i, end - i + 1), enc, charset, position, issues);
            i = end + 1;
        }

        return sb.ToString();
    }

    private static void AppendSequence(StringBuilder sb, string seq, string whole, V2Encoding enc, Encoding charset, V2Position position, ICollection<Issue> issues)
    {
        switch (seq)
        {
            case "F": sb.Append(enc.Field); return;
            case "S": sb.Append(enc.Component); return;
            case "T": sb.Append(enc.Subcomponent); return;
            case "R": sb.Append(enc.Repetition); return;
            case "E": sb.Append(enc.Escape); return;
            case "P" when enc.Truncation is { } t: sb.Append(t); return;
            case ".br": sb.Append('\n'); return;
            case ".sp": sb.Append('\n'); return; // ".sp" with no count = one line break
            case "H":
            case "N":
                issues.Add(Issue.Info(IssueCodes.FormattingEscapeStripped, "parse", position, "highlight escape (\\H\\ or \\N\\) removed"));
                return;
            case "":
                // "\\" with nothing between: not a valid sequence; keep literally.
                issues.Add(Issue.Warning(IssueCodes.UnknownEscape, "parse", position, "empty escape sequence kept literally"));
                sb.Append(whole);
                return;
        }

        switch (seq[0])
        {
            case 'X':
                AppendHex(sb, seq[1..], whole, charset, position, issues);
                return;
            case 'Z':
                issues.Add(Issue.Warning(IssueCodes.LocalEscapeKept, "parse", position, "locally defined escape (\\Z..\\) kept undecoded"));
                sb.Append(whole);
                return;
            case 'C':
            case 'M':
                issues.Add(Issue.Warning(IssueCodes.CharsetEscapeKept, "parse", position, "character-set switch escape (\\C..\\ or \\M..\\) is not supported; kept undecoded"));
                sb.Append(whole);
                return;
            case '.':
                // Other formatted-text commands (.sp n, .in, .ti, .sk, .ce, .fi, .nf): layout only.
                if (seq.StartsWith(".sp", StringComparison.Ordinal) && int.TryParse(seq.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and < 100)
                {
                    sb.Append('\n', n);
                    return;
                }

                issues.Add(Issue.Info(IssueCodes.FormattingEscapeStripped, "parse", position, "formatted-text layout command removed"));
                return;
            default:
                issues.Add(Issue.Warning(IssueCodes.UnknownEscape, "parse", position, "unknown escape sequence kept literally"));
                sb.Append(whole);
                return;
        }
    }

    private static void AppendHex(StringBuilder sb, string hex, string whole, Encoding charset, V2Position position, ICollection<Issue> issues)
    {
        if (hex.Length == 0 || hex.Length % 2 != 0)
        {
            issues.Add(Issue.Warning(IssueCodes.BadHexEscape, "parse", position, "hex escape has an odd or zero number of digits; kept literally"));
            sb.Append(whole);
            return;
        }

        var bytes = new byte[hex.Length / 2];
        for (var b = 0; b < bytes.Length; b++)
        {
            if (!byte.TryParse(hex.AsSpan(b * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[b]))
            {
                issues.Add(Issue.Warning(IssueCodes.BadHexEscape, "parse", position, "hex escape contains non-hex characters; kept literally"));
                sb.Append(whole);
                return;
            }
        }

        // \Xhh..\ carries bytes in the message character set.
        sb.Append(charset.GetString(bytes));
    }
}
