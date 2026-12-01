using System.Globalization;
using System.Text;

namespace V2Fhir.Core.Parsing;

/// <summary>
/// The address of a node in a v2 message. All indexes are 1-based; 0 means "the whole level above".
/// Examples: <c>PID[1]-3</c> (all of PID-3), <c>PID[1]-3[2].4.1</c> (second repetition, CX.4, HD.1).
/// </summary>
public readonly record struct V2Position(
    string Segment,
    int SegmentOccurrence,
    int Field = 0,
    int Repetition = 0,
    int Component = 0,
    int Subcomponent = 0) : IComparable<V2Position>
{
    public V2Position WithField(int field) => this with { Field = field, Repetition = 0, Component = 0, Subcomponent = 0 };

    public V2Position WithRepetition(int rep) => this with { Repetition = rep, Component = 0, Subcomponent = 0 };

    public V2Position WithComponent(int comp) => this with { Component = comp, Subcomponent = 0 };

    public V2Position WithSubcomponent(int sub) => this with { Subcomponent = sub };

    /// <summary>True when <paramref name="other"/> is this position or lies underneath it.</summary>
    public bool Covers(V2Position other)
    {
        if (!string.Equals(Segment, other.Segment, StringComparison.Ordinal) || SegmentOccurrence != other.SegmentOccurrence)
        {
            return false;
        }

        return Matches(Field, other.Field)
            && Matches(Repetition, other.Repetition)
            && Matches(Component, other.Component)
            && Matches(Subcomponent, other.Subcomponent);

        static bool Matches(int mine, int theirs) => mine == 0 || mine == theirs;
    }

    /// <summary>Field-level address without occurrence/repetition, e.g. <c>PID-3</c>; used for config keys and IG lookups.</summary>
    public string FieldKey => string.Create(CultureInfo.InvariantCulture, $"{Segment}-{Field}");

    public int CompareTo(V2Position other)
    {
        // Segment order is resolved by the caller (message order); here: name, occurrence, then numeric path.
        var c = string.CompareOrdinal(Segment, other.Segment);
        if (c != 0) return c;
        c = SegmentOccurrence.CompareTo(other.SegmentOccurrence);
        if (c != 0) return c;
        c = Field.CompareTo(other.Field);
        if (c != 0) return c;
        c = Repetition.CompareTo(other.Repetition);
        if (c != 0) return c;
        c = Component.CompareTo(other.Component);
        return c != 0 ? c : Subcomponent.CompareTo(other.Subcomponent);
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Segment).Append('[').Append(SegmentOccurrence.ToString(CultureInfo.InvariantCulture)).Append(']');
        if (Field == 0) return sb.ToString();
        sb.Append('-').Append(Field.ToString(CultureInfo.InvariantCulture));
        if (Repetition == 0) return sb.ToString();
        sb.Append('[').Append(Repetition.ToString(CultureInfo.InvariantCulture)).Append(']');
        if (Component == 0) return sb.ToString();
        sb.Append('.').Append(Component.ToString(CultureInfo.InvariantCulture));
        if (Subcomponent == 0) return sb.ToString();
        sb.Append('.').Append(Subcomponent.ToString(CultureInfo.InvariantCulture));
        return sb.ToString();
    }
}
