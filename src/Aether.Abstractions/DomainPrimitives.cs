using System.Text.RegularExpressions;

namespace Aether.Abstractions;

public interface IEntity<out TKey> where TKey : notnull
{
    TKey Id { get; }
}

public interface ITenantOwned
{
    string TenantId { get; }
}

public interface IVersionedRecord
{
    long RowVersion { get; }
}

public interface IMnemonicResource
{
    string Mnemonic { get; }
}

public interface IDeepCloneable<out T>
{
    T DeepClone();
}

public static partial class MnemonicNormalizer
{
    [GeneratedRegex("^[a-z0-9][a-z0-9._:-]{1,95}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidMnemonicPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSlugPattern();

    public static string NormalizeMnemonic(string raw, string paramName = "mnemonic")
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ArgumentException("Mnemonic value cannot be empty.", paramName);
        }

        var normalized = raw.Trim().ToLowerInvariant();
        if (!ValidMnemonicPattern().IsMatch(normalized))
        {
            throw DomainException.SchemaValidation($"Invalid mnemonic identifier '{raw}'.");
        }

        return normalized;
    }

    public static string NormalizeTenantId(string? tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainException.Unauthenticated("Tenant identifier is missing from caller context.");
        }

        return tenantId.Trim().ToLowerInvariant();
    }

    public static string NormalizeActorId(string? actorId)
    {
        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw DomainException.Unauthenticated("Actor identifier is missing from caller context.");
        }

        return actorId.Trim();
    }

    public static string NormalizeSlug(string rawSlug)
    {
        if (string.IsNullOrWhiteSpace(rawSlug))
        {
            throw DomainException.InvalidHierarchy("Hierarchy node slug must not be empty.");
        }

        var normalized = rawSlug.Trim().ToLowerInvariant();
        if (!ValidSlugPattern().IsMatch(normalized))
        {
            throw DomainException.InvalidHierarchy($"Hierarchy node slug '{rawSlug}' contains invalid characters.");
        }

        return normalized;
    }

    public static string FormatCacheTag(string category, string identifier)
    {
        var normCategory = category.Trim().ToLowerInvariant();
        var normId = identifier.Trim().ToLowerInvariant();
        return $"{normCategory}:{normId}";
    }
}

public readonly record struct TimeWindow(DateTimeOffset ValidFromUtc, DateTimeOffset ValidUntilUtc)
{
    public bool IsWellFormed => ValidUntilUtc > ValidFromUtc;

    public bool Contains(DateTimeOffset instantUtc) =>
        instantUtc >= ValidFromUtc && instantUtc < ValidUntilUtc;

    public bool Overlaps(TimeWindow other) =>
        ValidFromUtc < other.ValidUntilUtc && other.ValidFromUtc < ValidUntilUtc;

    public TimeSpan RemainingFrom(DateTimeOffset instantUtc) =>
        instantUtc >= ValidUntilUtc ? TimeSpan.Zero : ValidUntilUtc - instantUtc;
}
