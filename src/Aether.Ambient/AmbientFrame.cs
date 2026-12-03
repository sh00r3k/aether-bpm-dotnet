using System.Collections.Frozen;
using Aether.Abstractions;

namespace Aether.Ambient;

public sealed class AmbientFrame
{
    public string TenantId { get; }
    public string ActorId { get; }
    public string? ImpersonatorId { get; }
    public string? DelegatedFromActorId { get; }
    public string? SubstitutionRuleId { get; }
    public string CorrelationId { get; }
    public string? CausationId { get; }
    public IReadOnlySet<string> Roles { get; }
    public DateTimeOffset IssuedAtUtc { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public int Depth { get; }
    public bool IsSystemMaintenance { get; }

    public AmbientFrame(
        string tenantId,
        string actorId,
        string? impersonatorId,
        string? delegatedFromActorId,
        string? substitutionRuleId,
        string correlationId,
        string? causationId,
        IEnumerable<string>? roles,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc,
        int depth = 1,
        bool isSystemMaintenance = false)
    {
        TenantId = MnemonicNormalizer.NormalizeTenantId(tenantId);
        ActorId = MnemonicNormalizer.NormalizeActorId(actorId);
        ImpersonatorId = string.IsNullOrWhiteSpace(impersonatorId) ? null : impersonatorId.Trim();
        DelegatedFromActorId = string.IsNullOrWhiteSpace(delegatedFromActorId) ? null : delegatedFromActorId.Trim();
        SubstitutionRuleId = string.IsNullOrWhiteSpace(substitutionRuleId) ? null : substitutionRuleId.Trim();
        CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("N") : correlationId.Trim();
        CausationId = string.IsNullOrWhiteSpace(causationId) ? null : causationId.Trim();
        Roles = (roles ?? Array.Empty<string>())
            .Where(static r => !string.IsNullOrWhiteSpace(r))
            .Select(static r => MnemonicNormalizer.NormalizeMnemonic(r, "role"))
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        IssuedAtUtc = issuedAtUtc.ToUniversalTime();
        ExpiresAtUtc = expiresAtUtc.ToUniversalTime();
        Depth = depth;
        IsSystemMaintenance = isSystemMaintenance;
    }

    public bool IsDelegated => !string.IsNullOrEmpty(DelegatedFromActorId);
    public bool IsImpersonated => !string.IsNullOrEmpty(ImpersonatorId);
    public string EffectiveApprovalPrincipalId => DelegatedFromActorId ?? ActorId;

    public bool HasRole(string roleMnemonic) =>
        !string.IsNullOrWhiteSpace(roleMnemonic) && Roles.Contains(roleMnemonic.Trim());

    public AmbientFrame CreateDelegatedChild(string principalActorId, string substitutionRuleId, string? causationId = null)
    {
        var normalizedPrincipal = MnemonicNormalizer.NormalizeActorId(principalActorId);
        var normalizedRule = string.IsNullOrWhiteSpace(substitutionRuleId)
            ? throw DomainException.InvalidSubstitution("Substitution rule identifier is required for delegated scope.")
            : substitutionRuleId.Trim();

        return new AmbientFrame(
            tenantId: TenantId,
            actorId: ActorId,
            impersonatorId: ImpersonatorId,
            delegatedFromActorId: normalizedPrincipal,
            substitutionRuleId: normalizedRule,
            correlationId: CorrelationId,
            causationId: causationId ?? CausationId,
            roles: Roles,
            issuedAtUtc: IssuedAtUtc,
            expiresAtUtc: ExpiresAtUtc,
            depth: Depth + 1,
            isSystemMaintenance: IsSystemMaintenance);
    }

    public AmbientFrame CreateImpersonatedChild(
        string targetActorId,
        IEnumerable<string>? targetRoles,
        string? newCorrelationId = null)
    {
        var normalizedTarget = MnemonicNormalizer.NormalizeActorId(targetActorId);
        return new AmbientFrame(
            tenantId: TenantId,
            actorId: normalizedTarget,
            impersonatorId: ImpersonatorId ?? ActorId,
            delegatedFromActorId: null,
            substitutionRuleId: null,
            correlationId: newCorrelationId ?? CorrelationId,
            causationId: CorrelationId,
            roles: targetRoles ?? Array.Empty<string>(),
            issuedAtUtc: IssuedAtUtc,
            expiresAtUtc: ExpiresAtUtc,
            depth: Depth + 1,
            isSystemMaintenance: false);
    }
}
