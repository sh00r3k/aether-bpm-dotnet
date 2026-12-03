using System.Text;
using Aether.Abstractions;

namespace Aether.Ambient;

public sealed record ScopeTokenClaims(
    string Version,
    string KeyId,
    string TenantId,
    string ActorId,
    string? ImpersonatorId,
    string? DelegatedFromActorId,
    string? SubstitutionRuleId,
    string CorrelationId,
    string? CausationId,
    IReadOnlyList<string> Roles,
    long IssuedAtUnixMs,
    long ExpiresAtUnixMs);

public static class ScopeTokenCanonicalEncoder
{
    public const string CurrentVersion = "v2";

    public static string EncodeClaims(ScopeTokenClaims claims)
    {
        var parts = new[]
        {
            claims.Version,
            claims.KeyId,
            claims.TenantId,
            claims.ActorId,
            claims.ImpersonatorId ?? string.Empty,
            claims.DelegatedFromActorId ?? string.Empty,
            claims.SubstitutionRuleId ?? string.Empty,
            claims.CorrelationId,
            claims.CausationId ?? string.Empty,
            string.Join(",", claims.Roles.OrderBy(static r => r, StringComparer.Ordinal)),
            claims.IssuedAtUnixMs.ToString(),
            claims.ExpiresAtUnixMs.ToString(),
        };

        var sb = new StringBuilder(256);
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('.');
            }

            sb.Append(ToBase64Url(Encoding.UTF8.GetBytes(parts[i])));
        }

        return sb.ToString();
    }

    public static ScopeTokenClaims DecodeClaims(string encodedSegment)
    {
        if (string.IsNullOrWhiteSpace(encodedSegment))
        {
            throw DomainException.InvalidScopeToken("Scope token payload segment is empty.");
        }

        var rawSegments = encodedSegment.Split('.');
        if (rawSegments.Length != 12)
        {
            throw DomainException.InvalidScopeToken("Scope token segment count is malformed.");
        }

        string[] decoded = new string[12];
        for (var i = 0; i < rawSegments.Length; i++)
        {
            decoded[i] = Encoding.UTF8.GetString(FromBase64Url(rawSegments[i]));
        }

        if (!string.Equals(decoded[0], CurrentVersion, StringComparison.Ordinal))
        {
            throw DomainException.InvalidScopeToken($"Unsupported scope token version '{decoded[0]}'.");
        }

        if (!long.TryParse(decoded[10], out var issuedMs) || !long.TryParse(decoded[11], out var expiresMs))
        {
            throw DomainException.InvalidScopeToken("Scope token timestamps are invalid.");
        }

        var roles = string.IsNullOrEmpty(decoded[9])
            ? Array.Empty<string>()
            : decoded[9].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new ScopeTokenClaims(
            Version: decoded[0],
            KeyId: decoded[1],
            TenantId: decoded[2],
            ActorId: decoded[3],
            ImpersonatorId: NullIfEmpty(decoded[4]),
            DelegatedFromActorId: NullIfEmpty(decoded[5]),
            SubstitutionRuleId: NullIfEmpty(decoded[6]),
            CorrelationId: decoded[7],
            CausationId: NullIfEmpty(decoded[8]),
            Roles: roles,
            IssuedAtUnixMs: issuedMs,
            ExpiresAtUnixMs: expiresMs);
    }

    public static string ToBase64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string segment)
    {
        try
        {
            var padded = segment.Replace('-', '+').Replace('_', '/');
            var mod = padded.Length % 4;
            if (mod == 2) padded += "==";
            else if (mod == 3) padded += "=";
            else if (mod == 1) throw DomainException.InvalidScopeToken("Invalid base64url token length.");
            return Convert.FromBase64String(padded);
        }
        catch (FormatException ex)
        {
            throw DomainException.InvalidScopeToken($"Malformed base64url segment in scope token: {ex.Message}");
        }
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
