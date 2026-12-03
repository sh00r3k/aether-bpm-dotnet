using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Aether.Abstractions;

namespace Aether.Ambient;

public interface IScopeTokenCodec
{
    string SerializeAndSign(AmbientFrame frame);
    AmbientFrame VerifyAndDeserialize(string signedToken, bool enforceExpiration = true);
    void RotateSigningKey(string newKeyId, byte[] secretBytes);
}

public sealed class HmacScopeTokenCodec : IScopeTokenCodec
{
    private readonly ISystemClock _clock;
    private readonly ConcurrentDictionary<string, byte[]> _keyRing = new(StringComparer.Ordinal);
    private volatile string _activeKeyId;

    public HmacScopeTokenCodec(ISystemClock clock, string initialKeyId = "k1", byte[]? initialSecret = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        var keyBytes = initialSecret is { Length: >= 32 }
            ? initialSecret.ToArray()
            : SHA256.HashData(Encoding.UTF8.GetBytes("aether-internal-scope-hmac-seed-material-2026"));
        _keyRing[initialKeyId] = keyBytes;
        _activeKeyId = initialKeyId;
    }

    public void RotateSigningKey(string newKeyId, byte[] secretBytes)
    {
        if (string.IsNullOrWhiteSpace(newKeyId))
        {
            throw new ArgumentException("Signing key id cannot be empty.", nameof(newKeyId));
        }

        if (secretBytes is null || secretBytes.Length < 32)
        {
            throw new ArgumentException("Signing key must be at least 32 bytes.", nameof(secretBytes));
        }

        _keyRing[newKeyId.Trim()] = secretBytes.ToArray();
        _activeKeyId = newKeyId.Trim();
    }

    public string SerializeAndSign(AmbientFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var keyId = _activeKeyId;
        if (!_keyRing.TryGetValue(keyId, out var keyBytes))
        {
            throw DomainException.InvalidScopeToken("Active signing key is missing from key ring.");
        }

        var claims = new ScopeTokenClaims(
            Version: ScopeTokenCanonicalEncoder.CurrentVersion,
            KeyId: keyId,
            TenantId: frame.TenantId,
            ActorId: frame.ActorId,
            ImpersonatorId: frame.ImpersonatorId,
            DelegatedFromActorId: frame.DelegatedFromActorId,
            SubstitutionRuleId: frame.SubstitutionRuleId,
            CorrelationId: frame.CorrelationId,
            CausationId: frame.CausationId,
            Roles: frame.Roles.OrderBy(static r => r, StringComparer.Ordinal).ToArray(),
            IssuedAtUnixMs: frame.IssuedAtUtc.ToUnixTimeMilliseconds(),
            ExpiresAtUnixMs: frame.ExpiresAtUtc.ToUnixTimeMilliseconds());

        var payloadSegment = ScopeTokenCanonicalEncoder.EncodeClaims(claims);
        var signatureBytes = HMACSHA256.HashData(keyBytes, Encoding.ASCII.GetBytes(payloadSegment));
        var signatureSegment = ScopeTokenCanonicalEncoder.ToBase64Url(signatureBytes);
        return $"{payloadSegment}~{signatureSegment}";
    }

    public AmbientFrame VerifyAndDeserialize(string signedToken, bool enforceExpiration = true)
    {
        if (string.IsNullOrWhiteSpace(signedToken))
        {
            throw DomainException.InvalidScopeToken("Signed scope token cannot be blank.");
        }

        var tildeIndex = signedToken.LastIndexOf('~');
        if (tildeIndex <= 0 || tildeIndex >= signedToken.Length - 1)
        {
            throw DomainException.InvalidScopeToken("Signed scope token is missing signature delimiter.");
        }

        var payloadSegment = signedToken[..tildeIndex];
        var signatureSegment = signedToken[(tildeIndex + 1)..];
        var providedSignature = ScopeTokenCanonicalEncoder.FromBase64Url(signatureSegment);

        var claims = ScopeTokenCanonicalEncoder.DecodeClaims(payloadSegment);
        if (!_keyRing.TryGetValue(claims.KeyId, out var keyBytes))
        {
            throw DomainException.InvalidScopeToken($"Unknown scope token signing key '{claims.KeyId}'.");
        }

        var expectedSignature = HMACSHA256.HashData(keyBytes, Encoding.ASCII.GetBytes(payloadSegment));
        if (!CryptographicOperations.FixedTimeEquals(expectedSignature, providedSignature))
        {
            throw DomainException.InvalidScopeToken("Scope token HMAC signature mismatch.");
        }

        var issuedAt = DateTimeOffset.FromUnixTimeMilliseconds(claims.IssuedAtUnixMs);
        var expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(claims.ExpiresAtUnixMs);
        if (expiresAt <= issuedAt)
        {
            throw DomainException.InvalidScopeToken("Scope token expiration must exceed issue timestamp.");
        }

        if (enforceExpiration && _clock.UtcNow >= expiresAt)
        {
            throw DomainException.InvalidScopeToken("Scope token has expired.");
        }

        return new AmbientFrame(
            tenantId: claims.TenantId,
            actorId: claims.ActorId,
            impersonatorId: claims.ImpersonatorId,
            delegatedFromActorId: claims.DelegatedFromActorId,
            substitutionRuleId: claims.SubstitutionRuleId,
            correlationId: claims.CorrelationId,
            causationId: claims.CausationId,
            roles: claims.Roles,
            issuedAtUtc: issuedAt,
            expiresAtUtc: expiresAt,
            depth: 1,
            isSystemMaintenance: false);
    }
}
