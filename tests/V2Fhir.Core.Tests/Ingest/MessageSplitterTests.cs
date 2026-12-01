using System.Text;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Ingest;

namespace V2Fhir.Core.Tests.Ingest;

public class MessageSplitterTests
{
    private const string M1 = "MSH|^~\\&|A|B|C|D|20260101||ADT^A01|1|P|2.5\rPID|1";
    private const string M2 = "MSH|^~\\&|A|B|C|D|20260101||ADT^A01|2|P|2.5\rPID|2";

    [Fact]
    public void Splits_multiple_messages_at_each_msh()
    {
        var r = MessageSplitter.Split(M1 + "\r" + M2 + "\r");
        Assert.Equal(2, r.Count);
        Assert.Equal(0, r[0].Index);
        Assert.EndsWith("PID|2", r[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Strips_mllp_framing()
    {
        var bytes = new List<byte> { 0x0B };
        bytes.AddRange(Encoding.ASCII.GetBytes(M1 + "\r"));
        bytes.AddRange([0x1C, 0x0D, 0x0B]);
        bytes.AddRange(Encoding.ASCII.GetBytes(M2 + "\r"));
        bytes.AddRange([0x1C, 0x0D]);
        var r = MessageSplitter.Split([.. bytes], Encoding.UTF8);
        Assert.Equal(2, r.Count);
        Assert.StartsWith("MSH", r[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain('\u000B', r[1].Text);
    }

    [Fact]
    public void Skips_batch_envelopes()
    {
        var input = "FHS|^~\\&|X\rBHS|^~\\&|X\r" + M1 + "\r" + M2 + "\rBTS|2\rFTS|1";
        var r = MessageSplitter.Split(input);
        Assert.Equal(2, r.Count);
        Assert.DoesNotContain("BTS", r[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Segments_before_first_msh_become_their_own_message_so_errors_are_reported()
    {
        var r = MessageSplitter.Split("PID|0\r" + M1);
        Assert.Equal(2, r.Count);
        Assert.StartsWith("PID", r[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Decodes_with_msh18_charset()
    {
        var msh = "MSH|^~\\&|A|B|C|D|20260101||ADT^A01|1|P|2.5||||||8859/1\rPID|1||MÜLLER";
        var r = MessageSplitter.Split(Encoding.Latin1.GetBytes(msh), Encoding.UTF8);
        Assert.Contains("MÜLLER", r[0].Text, StringComparison.Ordinal);
        Assert.Equal(Encoding.Latin1.WebName, r[0].Charset.WebName);
    }

    [Fact]
    public void Utf8_default_survives_splitting()
    {
        var r = MessageSplitter.Split(Encoding.UTF8.GetBytes(M1 + "||Ærøskøbing"), Encoding.UTF8);
        Assert.Contains("Ærøskøbing", r[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Unsupported_charset_is_reported()
    {
        var r = MessageSplitter.Split("MSH|^~\\&|A|B|C|D|20260101||ADT^A01|1|P|2.5||||||ISO IR87\rPID|1");
        Assert.Contains(r[0].IngestIssues, i => i.Code == IssueCodes.UnsupportedCharset && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Bom_is_removed()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(M1)).ToArray();
        Assert.StartsWith("MSH", MessageSplitter.Split(bytes, Encoding.UTF8)[0].Text, StringComparison.Ordinal);
    }
}
