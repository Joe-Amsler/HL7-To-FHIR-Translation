namespace V2Fhir.Core.Parsing;

/// <summary>A parsed HL7 v2 message. Immutable after parsing.</summary>
public sealed class V2Message
{
    internal V2Message(V2Encoding encoding, IReadOnlyList<V2Segment> segments)
    {
        Encoding = encoding;
        Segments = segments;
    }

    public V2Encoding Encoding { get; }

    /// <summary>Segments in message order.</summary>
    public IReadOnlyList<V2Segment> Segments { get; }

    public V2Segment Msh => Segments[0];

    public V2Segment? First(string name) => Segments.FirstOrDefault(s => s.Name == name);

    public IEnumerable<V2Segment> All(string name) => Segments.Where(s => s.Name == name);

    /// <summary>Every populated leaf in message order (used by the completeness pass).</summary>
    public IEnumerable<(V2Position Position, V2Value Value)> PopulatedLeaves() =>
        Segments.SelectMany(s => s.PopulatedLeaves());
}

/// <summary>A segment. Fields are 1-based: <c>Field(3)</c> is PID-3. For MSH, <c>Field(1)</c> is the field separator.</summary>
public sealed class V2Segment
{
    private readonly IReadOnlyList<V2Field> _fields;

    internal V2Segment(string name, int ordinal, int occurrence, IReadOnlyList<V2Field> fields)
    {
        Name = name;
        Ordinal = ordinal;
        Occurrence = occurrence;
        _fields = fields;
    }

    public string Name { get; }

    /// <summary>0-based position of the segment in the message.</summary>
    public int Ordinal { get; }

    /// <summary>1-based occurrence among segments with the same name.</summary>
    public int Occurrence { get; }

    public int FieldCount => _fields.Count;

    public bool IsZSegment => Name.StartsWith('Z');

    public V2Position Position => new(Name, Occurrence);

    /// <summary>Returns the field, or an empty field when the segment is shorter.</summary>
    public V2Field Field(int number) =>
        number >= 1 && number <= _fields.Count ? _fields[number - 1] : V2Field.Empty(Position.WithField(number));

    public IEnumerable<V2Field> Fields => _fields;

    public IEnumerable<(V2Position Position, V2Value Value)> PopulatedLeaves() => _fields.SelectMany(f => f.PopulatedLeaves());
}

/// <summary>A field with its repetitions (1-based).</summary>
public sealed class V2Field
{
    private readonly IReadOnlyList<V2Repetition> _reps;

    internal V2Field(V2Position position, IReadOnlyList<V2Repetition> reps)
    {
        Position = position;
        _reps = reps;
    }

    internal static V2Field Empty(V2Position position) => new(position, []);

    public V2Position Position { get; }

    public IReadOnlyList<V2Repetition> Repetitions => _reps;

    /// <summary>Repetitions that contain at least one value (skips empty <c>~~</c> slots and <c>""</c>).</summary>
    public IEnumerable<V2Repetition> ValuedRepetitions => _reps.Where(r => r.HasValue);

    public V2Repetition Rep(int number) =>
        number >= 1 && number <= _reps.Count ? _reps[number - 1] : V2Repetition.Empty(Position.WithRepetition(number));

    /// <summary>The whole field is the v2 explicit null <c>""</c>.</summary>
    public bool IsExplicitNull => _reps.Count == 1 && _reps[0].IsExplicitNull;

    public bool IsPopulated => _reps.Any(r => r.IsPopulated);

    public bool HasValue => _reps.Any(r => r.HasValue);

    /// <summary>First component/subcomponent of the first repetition.</summary>
    public V2Value Value => Rep(1).Value(1);

    public IEnumerable<(V2Position Position, V2Value Value)> PopulatedLeaves() => _reps.SelectMany(r => r.PopulatedLeaves());
}

/// <summary>One repetition of a field; components are 1-based.</summary>
public sealed class V2Repetition
{
    private readonly IReadOnlyList<V2Component> _comps;

    internal V2Repetition(V2Position position, IReadOnlyList<V2Component> comps)
    {
        Position = position;
        _comps = comps;
    }

    internal static V2Repetition Empty(V2Position position) => new(position, []);

    public V2Position Position { get; }

    public int ComponentCount => _comps.Count;

    public V2Component Comp(int number) =>
        number >= 1 && number <= _comps.Count ? _comps[number - 1] : V2Component.Empty(Position.WithComponent(number));

    /// <summary>Value of the first subcomponent of the given component.</summary>
    public V2Value Value(int component) => Comp(component).Value;

    /// <summary>Decoded text of a component (first subcomponent), or null if absent / explicit null.</summary>
    public string? Text(int component) => Comp(component).Value.Text;

    public bool IsExplicitNull => _comps.Count == 1 && _comps[0].IsExplicitNull;

    public bool IsPopulated => _comps.Any(c => c.IsPopulated);

    public bool HasValue => _comps.Any(c => c.HasValue);

    public IEnumerable<(V2Position Position, V2Value Value)> PopulatedLeaves() => _comps.SelectMany(c => c.PopulatedLeaves());
}

/// <summary>A component; subcomponents are 1-based.</summary>
public sealed class V2Component
{
    private readonly IReadOnlyList<V2Value> _subs;

    internal V2Component(V2Position position, IReadOnlyList<V2Value> subs)
    {
        Position = position;
        _subs = subs;
    }

    internal static V2Component Empty(V2Position position) => new(position, []);

    public V2Position Position { get; }

    public int SubcomponentCount => _subs.Count;

    public V2Value Sub(int number) => number >= 1 && number <= _subs.Count ? _subs[number - 1] : V2Value.Absent;

    public V2Value Value => Sub(1);

    public bool IsExplicitNull => _subs.Count == 1 && _subs[0].IsExplicitNull;

    public bool IsPopulated => _subs.Any(s => s.IsPopulated);

    public bool HasValue => _subs.Any(s => s.HasValue);

    /// <summary>
    /// View this component as a repetition whose components are this component's subcomponents.
    /// Used for composite components such as CX.4 (HD) where the sub-type's parts are subcomponents.
    /// </summary>
    public V2Repetition AsComposite() =>
        new(Position,
            _subs.Select((v, i) => new V2Component(Position.WithSubcomponent(i + 1), [v])).ToList());

    public IEnumerable<(V2Position Position, V2Value Value)> PopulatedLeaves()
    {
        for (var i = 0; i < _subs.Count; i++)
        {
            if (_subs[i].IsPopulated)
            {
                yield return (Position.WithSubcomponent(i + 1), _subs[i]);
            }
        }
    }
}
