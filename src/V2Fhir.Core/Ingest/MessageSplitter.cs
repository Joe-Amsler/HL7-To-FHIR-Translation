using System.Text;
using V2Fhir.Core.Diagnostics;

namespace V2Fhir.Core.Ingest;

/// <summary>One message cut out of an input stream, already decoded to text.</summary>
/// <param name="Index">0-based position of the message in the input.</param>
/// <param name="Text">The message text (segments separated by CR).</param>
/// <param name="Charset">Character set the message was decoded with (from MSH-18 or the default).</param>
/// <param name="IngestIssues">Problems found while framing/decoding this message.</param>
public sealed record RawMessage(int Index, string Text, Encoding Charset, IReadOnlyList<Issue> IngestIssues);

/// <summary>
/// Splits an input (a file or a stream payload) into individual messages:
/// strips MLLP framing (0x0B ... 0x1C 0x0D), skips batch envelopes (FHS/BHS/BTS/FTS),
/// splits at each MSH and decodes each message with the charset named in its MSH-18.
/// </summary>
public static class MessageSplitter
{
    private const byte MllpStart = 0x0B;
    private const byte MllpEnd = 0x1C;

    private static readonly string[] EnvelopeSegments = ["FHS", "BHS", "BTS", "FTS"];

    static MessageSplitter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static IReadOnlyList<RawMessage> Split(byte[] input, Encoding defaultCharset)
    {
        // Bytes → Latin-1 text is lossless (1 byte = 1 char), so we can find segment boundaries
        // before we know each message's charset, then re-decode each message's bytes properly.
        var latin1 = Encoding.Latin1.GetString(StripBom(StripMllp(input)));
        var lines = latin1.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        var messages = new List<List<string>>();
        List<string>? current = null;
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            if (line.StartsWith("MSH", StringComparison.Ordinal))
            {
                current = [line];
                messages.Add(current);
            }
            else if (EnvelopeSegments.Any(e => line.StartsWith(e, StringComparison.Ordinal)))
            {
                current = null; // envelope ends the previous message
            }
            else if (current is null)
            {
                // Segment before any MSH: keep it as its own (invalid) message so the batch reports it.
                current = [line];
                messages.Add(current);
            }
            else
            {
                current.Add(line);
            }
        }

        var result = new List<RawMessage>(messages.Count);
        for (var i = 0; i < messages.Count; i++)
        {
            var issues = new List<Issue>();
            var bytes = Encoding.Latin1.GetBytes(string.Join('\r', messages[i]));
            var charset = ResolveCharset(messages[i][0], defaultCharset, issues);
            result.Add(new RawMessage(i, charset.GetString(bytes), charset, issues));
        }

        return result;
    }

    public static IReadOnlyList<RawMessage> Split(string input) =>
        Split(Encoding.UTF8.GetBytes(input), Encoding.UTF8);

    /// <summary>Maps MSH-18 (HL7 table 0211) to an encoding. Read from the Latin-1 view of the MSH line.</summary>
    internal static Encoding ResolveCharset(string mshLine, Encoding defaultCharset, List<Issue> issues)
    {
        if (!mshLine.StartsWith("MSH", StringComparison.Ordinal) || mshLine.Length < 4)
        {
            return defaultCharset;
        }

        var sep = mshLine[3];
        var fields = mshLine.Split(sep);

        // fields[0]="MSH", fields[1]=MSH-2, so MSH-n is fields[n-1].
        var msh18 = fields.Length > 17 ? fields[17] : string.Empty;
        var rep = fields.Length > 1 && fields[1].Length > 1 ? fields[1][1] : '~';
        var first = msh18.Split(rep)[0].Trim();

        switch (first.ToUpperInvariant())
        {
            case "":
                return defaultCharset;
            case "ASCII":
                return Encoding.ASCII;
            case "8859/1":
                return Encoding.Latin1;
            case "UNICODE UTF-8":
            case "UTF-8":
                return new UTF8Encoding(false);
            case "8859/15":
                return Encoding.GetEncoding("iso-8859-15");
            default:
                issues.Add(Issue.Error(
                    IssueCodes.UnsupportedCharset,
                    "ingest",
                    new Parsing.V2Position("MSH", 1, 18),
                    "MSH-18 names a character set this translator does not support (supported: ASCII, 8859/1, 8859/15, UNICODE UTF-8)"));
                return defaultCharset;
        }
    }

    private static byte[] StripMllp(byte[] input) =>
        input.Where(b => b != MllpStart && b != MllpEnd).ToArray();

    private static byte[] StripBom(byte[] input) =>
        input.Length >= 3 && input[0] == 0xEF && input[1] == 0xBB && input[2] == 0xBF ? input[3..] : input;
}
