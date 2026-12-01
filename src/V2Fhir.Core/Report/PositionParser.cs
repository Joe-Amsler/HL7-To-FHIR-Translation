using System.Globalization;
using System.Text.RegularExpressions;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Report;

/// <summary>Parses the textual form produced by <see cref="V2Position.ToString"/>, e.g. <c>PID[1]-3[2].4.1</c>.</summary>
public static partial class PositionParser
{
    [GeneratedRegex(@"^(?<s>[A-Z][A-Z0-9]{2})\[(?<o>\d+)\](?:-(?<f>\d+)(?:\[(?<r>\d+)\](?:\.(?<c>\d+)(?:\.(?<sc>\d+))?)?)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static V2Position Parse(string text)
    {
        var m = Pattern().Match(text);
        if (!m.Success)
        {
            throw new FormatException("not a v2 position");
        }

        int G(string g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        return new V2Position(m.Groups["s"].Value, G("o"), G("f"), G("r"), G("c"), G("sc"));
    }
}
