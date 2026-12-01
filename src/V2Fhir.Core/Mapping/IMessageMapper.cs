namespace V2Fhir.Core.Mapping;

/// <summary>Message code + trigger event from MSH-9 (e.g. ADT^A01).</summary>
public readonly record struct MessageKey(string Code, string Event)
{
    public override string ToString() => $"{Code}^{Event}";
}

/// <summary>
/// Maps one kind of v2 message to FHIR resources. To support a new message type, implement this and register it in
/// <see cref="MessageMapperRegistry.Default"/>; the pipeline does not change.
/// </summary>
public interface IMessageMapper
{
    /// <summary>Message types this mapper handles.</summary>
    IReadOnlyCollection<MessageKey> Handles { get; }

    /// <summary>IG message map id implemented (for the report), e.g. <c>message-adt-a01-to-bundle</c>.</summary>
    string IgMessageMap { get; }

    /// <summary>Segments this mapper processes; any other segment in the message is reported as unhandled.</summary>
    IReadOnlySet<string> HandledSegments { get; }

    void Map(MappingContext ctx);
}

public sealed class MessageMapperRegistry
{
    private readonly Dictionary<MessageKey, IMessageMapper> _mappers = [];

    public MessageMapperRegistry(IEnumerable<IMessageMapper> mappers)
    {
        foreach (var m in mappers)
        {
            foreach (var key in m.Handles)
            {
                if (!_mappers.TryAdd(key, m))
                {
                    throw new InvalidOperationException($"two mappers registered for {key}");
                }
            }
        }
    }

    /// <summary>All mappers shipped with Core. Add new message types here.</summary>
    public static MessageMapperRegistry Default { get; } = new([new Messages.AdtA01Mapper()]);

    public IMessageMapper? Find(MessageKey key) => _mappers.GetValueOrDefault(key);

    public IEnumerable<MessageKey> Supported => _mappers.Keys.OrderBy(k => k.ToString(), StringComparer.Ordinal);
}
