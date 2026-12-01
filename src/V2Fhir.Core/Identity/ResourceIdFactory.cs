using System.Security.Cryptography;
using System.Text;

namespace V2Fhir.Core.Identity;

/// <summary>
/// Deterministic resource ids: RFC 9562 UUIDv5 (SHA-1, name-based) over the site namespace and a natural key.
/// The same natural key always yields the same id, so the Patient in an A01 and a later A08 share a fullUrl.
/// </summary>
public sealed class ResourceIdFactory(Guid siteNamespace)
{
    public Guid Create(string resourceType, string naturalKey) => UuidV5(siteNamespace, resourceType + "|" + naturalKey);

    public static Guid UuidV5(Guid ns, string name)
    {
        Span<byte> nsBytes = stackalloc byte[16];
        if (!ns.TryWriteBytes(nsBytes, bigEndian: true, out _))
        {
            throw new InvalidOperationException("cannot serialise namespace");
        }

        var nameBytes = Encoding.UTF8.GetBytes(name);
        var input = new byte[16 + nameBytes.Length];
        nsBytes.CopyTo(input);
        nameBytes.CopyTo(input, 16);

#pragma warning disable CA5350 // SHA-1 is what RFC 9562 specifies for v5; not used for security.
        var hash = SHA1.HashData(input);
#pragma warning restore CA5350

        hash[6] = (byte)((hash[6] & 0x0F) | 0x50); // version 5
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // RFC variant
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}

/// <summary>Source of ids that are allowed to vary between runs (Bundle.id). Injected so tests are byte-stable.</summary>
public interface IIdGenerator
{
    Guid NewId();
}

public sealed class RandomIdGenerator : IIdGenerator
{
    public Guid NewId() => Guid.NewGuid();
}

/// <summary>Source of the transformation timestamp. Injected so tests are byte-stable.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; } = now;
}

public sealed class FixedIdGenerator(Guid id) : IIdGenerator
{
    public Guid NewId() => id;
}
