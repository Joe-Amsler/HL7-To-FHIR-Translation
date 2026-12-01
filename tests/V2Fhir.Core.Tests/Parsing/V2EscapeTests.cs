using System.Text;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Tests.Parsing;

public class V2EscapeTests
{
    private static readonly V2Position Pos = new("PID", 1, 5, 1, 1, 1);

    private static (string Text, List<Issue> Issues) Decode(string raw, V2Encoding? enc = null)
    {
        var issues = new List<Issue>();
        return (V2Escape.Decode(raw, enc ?? V2Encoding.Default, Encoding.UTF8, Pos, issues), issues);
    }

    [Theory]
    [InlineData("A\\F\\B", "A|B")]
    [InlineData("A\\S\\B", "A^B")]
    [InlineData("A\\T\\B", "A&B")]
    [InlineData("A\\R\\B", "A~B")]
    [InlineData("A\\E\\B", "A\\B")]
    [InlineData("line1\\.br\\line2", "line1\nline2")]
    [InlineData("a\\.sp\\b", "a\nb")]
    [InlineData("a\\.sp3\\b", "a\n\n\nb")]
    [InlineData("O\\X27\\BRIEN", "O'BRIEN")]
    [InlineData("\\E\\\\F\\", "\\|")]
    [InlineData("plain", "plain")]
    public void Standard_escapes_decode(string raw, string expected) => Assert.Equal(expected, Decode(raw).Text);

    [Fact]
    public void Escapes_follow_custom_delimiters()
    {
        var enc = new V2Encoding('#', '$', '*', '!', '@', null);
        Assert.Equal("a#b$c@d*e!f", Decode("a!F!b!S!c!T!d!R!e!E!f", enc).Text);
    }

    [Fact]
    public void Truncation_escape_requires_declared_truncation_char()
    {
        var with = V2Encoding.Default with { Truncation = '#' };
        Assert.Equal("a#b", Decode("a\\P\\b", with).Text);
        var (text, issues) = Decode("a\\P\\b");
        Assert.Equal("a\\P\\b", text);
        Assert.Contains(issues, i => i.Code == IssueCodes.UnknownEscape);
    }

    [Theory]
    [InlineData("\\H\\BOLD\\N\\", "BOLD", IssueCodes.FormattingEscapeStripped)]
    [InlineData("a\\.in+4\\b", "ab", IssueCodes.FormattingEscapeStripped)]
    [InlineData("a\\Zabc\\b", "a\\Zabc\\b", IssueCodes.LocalEscapeKept)]
    [InlineData("a\\C2842\\b", "a\\C2842\\b", IssueCodes.CharsetEscapeKept)]
    [InlineData("a\\X4\\b", "a\\X4\\b", IssueCodes.BadHexEscape)]
    [InlineData("a\\XZZ\\b", "a\\XZZ\\b", IssueCodes.BadHexEscape)]
    [InlineData("a\\Q\\b", "a\\Q\\b", IssueCodes.UnknownEscape)]
    [InlineData("a\\Fb", "a\\Fb", IssueCodes.UnterminatedEscape)]
    public void Unsupported_or_broken_escapes_are_kept_or_stripped_with_an_issue(string raw, string expected, string code)
    {
        var (text, issues) = Decode(raw);
        Assert.Equal(expected, text);
        Assert.Contains(issues, i => i.Code == code && i.Position == Pos);
    }

    [Fact]
    public void Escaped_delimiter_does_not_split_the_field()
    {
        var m = V2Parser.Parse("MSH|^~\\&|A\rPID|1||A\\F\\B\\S\\C\\R\\D").Message;
        var f = m.First("PID")!.Field(3);
        Assert.Single(f.Repetitions);
        Assert.Equal(1, f.Rep(1).ComponentCount);
        Assert.Equal("A|B^C~D", f.Value.Text);
    }
}
