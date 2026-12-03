using Aether.Abstractions;

namespace Aether.Access.Abstractions;

public sealed record RoleDefinitionRecord(
    string TenantId,
    string Mnemonic,
    string Description,
    IReadOnlyList<string> MemberActorIds,
    long RowVersion,
    DateTimeOffset UpdatedAtUtc) : ITenantOwned, IMnemonicResource, IVersionedRecord, IDeepCloneable<RoleDefinitionRecord>
{
    public RoleDefinitionRecord DeepClone() => new(
        TenantId,
        Mnemonic,
        Description,
        MemberActorIds.ToArray(),
        RowVersion,
        UpdatedAtUtc);
}

public sealed record SubstitutionRuleRecord(
    string RuleId,
    string TenantId,
    string PrincipalActorId,
    string DeputyActorId,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc,
    IReadOnlyList<string> AllowedSchemaMnemonics,
    PermissionFlags DelegatedPermissions,
    decimal? MaxApprovalAmount,
    string Reason,
    bool IsRevoked,
    DateTimeOffset? RevokedAtUtc,
    string? RevokedByActorId,
    long RowVersion) : IEntity<string>, ITenantOwned, IVersionedRecord, IDeepCloneable<SubstitutionRuleRecord>
{
    public string Id => RuleId;

    public bool IsActiveAt(DateTimeOffset instantUtc) =>
        !IsRevoked && instantUtc >= ValidFromUtc && instantUtc < ValidUntilUtc;

    public bool SupportsSchema(string? schemaMnemonic)
    {
        if (AllowedSchemaMnemonics.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(schemaMnemonic))
        {
            return false;
        }

        var norm = schemaMnemonic.Trim();
        return AllowedSchemaMnemonics.Any(m => string.Equals(m, norm, StringComparison.OrdinalIgnoreCase));
    }

    public bool SupportsAmount(decimal? amount) =>
        !MaxApprovalAmount.HasValue || !amount.HasValue || amount.Value <= MaxApprovalAmount.Value;

    public SubstitutionRuleRecord DeepClone() => new(
        RuleId,
        TenantId,
        PrincipalActorId,
        DeputyActorId,
        ValidFromUtc,
        ValidUntilUtc,
        AllowedSchemaMnemonics.ToArray(),
        DelegatedPermissions,
        MaxApprovalAmount,
        Reason,
        IsRevoked,
        RevokedAtUtc,
        RevokedByActorId,
        RowVersion);
}
