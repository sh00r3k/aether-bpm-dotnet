using Aether.Abstractions;

namespace Aether.Access.Abstractions;

public sealed record ActiveSubstitutionMatch(
    string RuleId,
    string PrincipalActorId,
    string DeputyActorId,
    DateTimeOffset ValidUntilUtc,
    PermissionFlags GrantedViaDelegation,
    decimal? MaxApprovalAmount);

public sealed record EffectivePermissionDecision(
    string TenantId,
    string TargetNodeId,
    string CallerActorId,
    PermissionFlags EffectivePermissions,
    PermissionFlags LockedDenyPermissions,
    bool GrantedByOwnership,
    ActiveSubstitutionMatch? SubstitutionUsed,
    int AncestorDepth,
    DateTimeOffset? DynamicExpirationUtc)
{
    public bool HasRequired(PermissionFlags required) =>
        (EffectivePermissions & required) == required;
}

public sealed record AccessProbeRequest(
    string TargetNodeId,
    PermissionFlags RequiredPermissions,
    string? ExpectedParentNodeId = null,
    string? OnBehalfOfPrincipalId = null,
    string? SchemaMnemonicContext = null,
    decimal? ApprovalAmountContext = null);
