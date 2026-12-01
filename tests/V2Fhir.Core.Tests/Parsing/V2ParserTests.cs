using System.Text;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Tests.Parsing;

public class V2ParserTests
{
    private const string Msh = "MSH|^~\\&|SENDAPP|SENDFAC|RECAPP|RECFAC|20260101120000||ADT^A01^ADT_A01|CTRL1|P|2.5.1";

    private static V2Message Parse(string text) => V2Parser.Parse(text).Message;

    [Fact]
    public void Msh1_and_Msh2_are_literal_and_numbering_matches_the_standard()
    {
        var m = Parse(Msh);
        Assert.Equal("|", m.Msh.Field(1).Value.Text);
        Assert.Equal("^~\\&", m.Msh.Field(2).Value.Text);
        Assert.Equal("SENDAPP", m.Msh.Field(3).Value.Text);
        Assert.Equal("ADT", m.Msh.Field(9).Rep(1).Text(1));
        Assert.Equal("A01", m.Msh.Field(9).Rep(1).Text(2));
        Assert.Equal("ADT_A01", m.Msh.Field(9).Rep(1).Text(3));
        Assert.Equal("2.5.1", m.Msh.Field(12).Value.Text);
    }

    [Fact]
    public void Repetitions_components_and_subcomponents_are_split()
    {
        var m = Parse(Msh + "\rPID|1||MRN1^^^HOSP&1.2.3&ISO^MR~SSN9^^^SSA^SS");
        var pid3 = m.First("PID")!.Field(3);
        Assert.Equal(2, pid3.Repetitions.Count);
        Assert.Equal("MRN1", pid3.Rep(1).Text(1));
        var cx4 = pid3.Rep(1).Comp(4);
        Assert.Equal("HOSP", cx4.Sub(1).Text);
        Assert.Equal("1.2.3", cx4.Sub(2).Text);
        Assert.Equal("ISO", cx4.Sub(3).Text);
        Assert.Equal("MR", pid3.Rep(1).Text(5));
        Assert.Equal("SS", pid3.Rep(2).Text(5));
    }

    [Fact]
    public void Explicit_null_is_distinct_from_empty_at_every_level()
    {
        var m = Parse(Msh + "\rPID|1||\"\"||A^\"\"^C|||\"\"~X");
        var pid = m.First("PID")!;
        Assert.True(pid.Field(3).IsExplicitNull);
        Assert.Equal(V2ValueKind.ExplicitNull, pid.Field(3).Value.Kind);
        Assert.Equal(V2ValueKind.Absent, pid.Field(4).Value.Kind);
        Assert.False(pid.Field(4).IsPopulated);
        Assert.Equal(V2ValueKind.ExplicitNull, pid.Field(5).Rep(1).Value(2).Kind);
        Assert.False(pid.Field(5).IsExplicitNull);
        Assert.Equal(V2ValueKind.ExplicitNull, pid.Field(8).Rep(1).Value(1).Kind);
        Assert.False(pid.Field(8).IsExplicitNull); // a repeating field with "" in one repetition is not a field-level null
        Assert.Equal(V2ValueKind.Absent, pid.Field(99).Value.Kind);
    }

    [Fact]
    public void Custom_delimiters_are_honoured()
    {
        var m = Parse("MSH#$*!@#SEND#FAC#R#RF#20260101##ADT$A01$ADT_A01#C1#P#2.5\rPID#1##A$B$C$D@E@F$MR*Z$$$$X#");
        var pid3 = m.First("PID")!.Field(3);
        Assert.Equal('#', m.Encoding.Field);
        Assert.Equal('$', m.Encoding.Component);
        Assert.Equal('*', m.Encoding.Repetition);
        Assert.Equal('!', m.Encoding.Escape);
        Assert.Equal('@', m.Encoding.Subcomponent);
        Assert.Equal("ADT", m.Msh.Field(9).Rep(1).Text(1));
        Assert.Equal("E", pid3.Rep(1).Comp(4).Sub(2).Text);
        Assert.Equal("X", pid3.Rep(2).Text(5));
    }

    [Fact]
    public void Five_character_msh2_with_truncation_character_is_accepted()
    {
        var m = Parse("MSH|^~\\&#|A|B|C|D|20260101||ADT^A01|1|P|2.7");
        Assert.Equal('#', m.Encoding.Truncation);
        Assert.Equal("^~\\&#", m.Msh.Field(2).Value.Text);
    }

    [Theory]
    [InlineData("LF", "\n")]
    [InlineData("CRLF", "\r\n")]
    [InlineData("CR", "\r")]
    public void Segment_terminators_cr_lf_and_crlf_all_work(string _, string sep)
    {
        var m = Parse(Msh + sep + "EVN|A01" + sep + "PID|1" + sep);
        Assert.Equal(["MSH", "EVN", "PID"], m.Segments.Select(s => s.Name));
    }

    [Fact]
    public void Segment_occurrences_and_positions_are_tracked()
    {
        var m = Parse(Msh + "\rNK1|1|A\rNK1|2|B\rZPI|1|X");
        var nk1s = m.All("NK1").ToList();
        Assert.Equal(2, nk1s[1].Occurrence);
        Assert.Equal("NK1[2]-2[1].1.1", nk1s[1].Field(2).Rep(1).Comp(1).Position.WithSubcomponent(1).ToString());
        Assert.True(m.First("ZPI")!.IsZSegment);
    }

    [Fact]
    public void Populated_leaves_include_explicit_nulls_and_skip_absent()
    {
        var m = Parse("MSH|^~\\&|A\rPID|1||X^^Y||\"\"");
        var pid = m.PopulatedLeaves().Where(l => l.Position.Segment == "PID").Select(l => l.Position.ToString()).ToList();
        Assert.Equal(["PID[1]-1[1].1.1", "PID[1]-3[1].1.1", "PID[1]-3[1].3.1", "PID[1]-5[1].1.1"], pid);
    }

    [Theory]
    [InlineData("", IssueCodes.EmptyInput)]
    [InlineData("PID|1||X", IssueCodes.MissingMsh)]
    [InlineData("MSH|^~|A", IssueCodes.BadEncodingCharacters)]
    [InlineData("MSH|^~^&|A", IssueCodes.BadEncodingCharacters)]
    [InlineData("MSH|^A\\&|A", IssueCodes.BadEncodingCharacters)]
    [InlineData("MSH|^~\\&|A\rpid|1", IssueCodes.BadSegmentName)]
    [InlineData("MSH|^~\\&|A\rPID1", IssueCodes.BadSegmentName)]
    [InlineData("MSH|^~\\&|A\rMSH|^~\\&|B", IssueCodes.BadSegmentName)]
    public void Malformed_messages_throw_a_coded_exception(string text, string code)
    {
        var ex = Assert.Throws<V2ParseException>(() => V2Parser.Parse(text));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Parse_exception_messages_never_contain_values()
    {
        var ex = Assert.Throws<V2ParseException>(() => V2Parser.Parse("MSH|^~\\&|A\rSECRETNAME|x"));
        Assert.DoesNotContain("SECRET", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_only_values_are_absent_and_recorded()
    {
        var r = V2Parser.Parse(Msh + "\rPID|1||   ");
        Assert.False(r.Message.First("PID")!.Field(3).IsPopulated);
        Assert.Contains(r.Issues, i => i.Code == IssueCodes.WhitespaceOnlyValue);
    }

    [Fact]
    public void Value_ToString_does_not_leak_text()
    {
        var m = Parse(Msh + "\rPID|1||SECRET");
        Assert.DoesNotContain("SECRET", m.First("PID")!.Field(3).Value.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Hex_escape_uses_message_charset()
    {
        var latin = V2Parser.Parse(Msh + "\rPID|1||M\\XE9\\LLER", Encoding.Latin1).Message;
        Assert.Equal("MéLLER", latin.First("PID")!.Field(3).Value.Text);
        var utf8 = V2Parser.Parse(Msh + "\rPID|1||M\\XC3A9\\LLER", Encoding.UTF8).Message;
        Assert.Equal("MéLLER", utf8.First("PID")!.Field(3).Value.Text);
    }
}
