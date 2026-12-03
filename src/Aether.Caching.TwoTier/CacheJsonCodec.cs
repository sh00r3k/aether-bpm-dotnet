using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aether.Caching.TwoTier;

public static class CacheJsonCodec
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public static (byte[] Utf8Bytes, string Sha256Hex) SerializeWithChecksum<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        return (bytes, hash);
    }

    public static T DeserializeVerified<T>(byte[] utf8Bytes, string expectedSha256Hex)
    {
        var actualHash = Convert.ToHexString(SHA256.HashData(utf8Bytes));
        if (!string.Equals(actualHash, expectedSha256Hex, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Corrupted L2 cache payload checksum detected.");
        }

        var restored = JsonSerializer.Deserialize<T>(utf8Bytes, SerializerOptions);
        if (restored is null)
        {
            throw new InvalidOperationException("Deserialized L2 cache payload resolved to null.");
        }

        return restored;
    }

    public static T CloneViaJson<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
        return JsonSerializer.Deserialize<T>(bytes, SerializerOptions)!;
    }
}
