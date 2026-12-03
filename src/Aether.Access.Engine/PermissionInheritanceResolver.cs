using Aether.Abstractions;
using Aether.Access.Abstractions;

namespace Aether.Access.Engine;

public sealed class PermissionInheritanceResolver
{
    private readonly IRoleDirectoryService _roleDirectory;
    private readonly ISubstitutionService _substitutions;

    public PermissionInheritanceResolver(
        IRoleDirectoryService roleDirectory,
        ISubstitutionService substitutions)
    {
        _roleDirectory = roleDirectory ?? throw new ArgumentNullException(nameof(roleDirectory));
        _substitutions = substitutions ?? throw new ArgumentNullException(nameof(substitutions));
    }

    public EffectivePermissionDecision EvaluateChain(
        string normalizedTenantId,
        IReadOnlyList<HierarchyNode> rootToTargetChain,
        string callerActorId,
        IEnumerable<string>? callerAmbientRoles,
        PermissionFlags requiredPermissions,
        string? onBehalfOfPrincipalId,
        string? schemaMnemonicContext,
        decimal? approvalAmountContext)
    {
        if (rootToTargetChain.Count == 0)
        {
            throw new ArgumentException("Ancestor chain cannot be empty.", nameof(rootToTargetChain));
        }

        var leaf = rootToTargetChain[^1];
        var effectiveSchema = schemaMnemonicContext ?? leaf.BoundSchemaMnemonic;

        if (string.IsNullOrWhiteSpace(onBehalfOfPrincipalId))
        {
            var direct = ComputeForActor(normalizedTenantId, rootToTargetChain, callerActorId, callerAmbientRoles);
            if (direct.HasRequired(requiredPermissions))
            {
                return direct;
            }

            var candidateRules = _substitutions.FindActiveForDeputy(
                normalizedTenantId,
                callerActorId,
                requiredPrincipalId: null,
                schemaMnemonic: effectiveSchema,
                amount: approvalAmountContext);

            foreach (var rule in candidateRules)
            {
                var principalDecision = ComputeForActor(normalizedTenantId, rootToTargetChain, rule.PrincipalActorId, null);
                var delegatedMask = principalDecision.EffectivePermissions & rule.DelegatedPermissions & ~direct.LockedDenyPermissions;
                var merged = direct.EffectivePermissions | delegatedMask;
                if ((merged & requiredPermissions) == requiredPermissions)
                {
                    var match = new ActiveSubstitutionMatch(
                        RuleId: rule.RuleId,
                        PrincipalActorId: rule.PrincipalActorId,
                        DeputyActorId: callerActorId,
                        ValidUntilUtc: rule.ValidUntilUtc,
                        GrantedViaDelegation: delegatedMask,
                        MaxApprovalAmount: rule.MaxApprovalAmount);

                    return new EffectivePermissionDecision(
                        TenantId: normalizedTenantId,
                        TargetNodeId: leaf.NodeId,
                        CallerActorId: callerActorId,
                        EffectivePermissions: merged,
                        LockedDenyPermissions: direct.LockedDenyPermissions,
                        GrantedByOwnership: false,
                        SubstitutionUsed: match,
                        AncestorDepth: rootToTargetChain.Count,
                        DynamicExpirationUtc: rule.ValidUntilUtc);
                }
            }

            return direct;
        }

        var explicitRules = _substitutions.FindActiveForDeputy(
            normalizedTenantId,
            callerActorId,
            requiredPrincipalId: onBehalfOfPrincipalId,
            schemaMnemonic: effectiveSchema,
            amount: approvalAmountContext);

        if (explicitRules.Count == 0)
        {
            return new EffectivePermissionDecision(
                TenantId: normalizedTenantId,
                TargetNodeId: leaf.NodeId,
                CallerActorId: callerActorId,
                EffectivePermissions: PermissionFlags.None,
                LockedDenyPermissions: PermissionFlags.None,
                GrantedByOwnership: false,
                SubstitutionUsed: null,
                AncestorDepth: rootToTargetChain.Count,
                DynamicExpirationUtc: null);
        }

        var chosenRule = explicitRules[0];
        var deputyDirect = ComputeForActor(normalizedTenantId, rootToTargetChain, callerActorId, callerAmbientRoles);
        var targetPrincipalDecision = ComputeForActor(normalizedTenantId, rootToTargetChain, chosenRule.PrincipalActorId, null);
        var delegated = targetPrincipalDecision.EffectivePermissions & chosenRule.DelegatedPermissions & ~deputyDirect.LockedDenyPermissions;

        return new EffectivePermissionDecision(
            TenantId: normalizedTenantId,
            TargetNodeId: leaf.NodeId,
            CallerActorId: callerActorId,
            EffectivePermissions: delegated,
            LockedDenyPermissions: deputyDirect.LockedDenyPermissions,
            GrantedByOwnership: false,
            SubstitutionUsed: new ActiveSubstitutionMatch(
                chosenRule.RuleId,
                chosenRule.PrincipalActorId,
                callerActorId,
                chosenRule.ValidUntilUtc,
                delegated,
                chosenRule.MaxApprovalAmount),
            AncestorDepth: rootToTargetChain.Count,
            DynamicExpirationUtc: chosenRule.ValidUntilUtc);
    }

    private EffectivePermissionDecision ComputeForActor(
        string normalizedTenantId,
        IReadOnlyList<HierarchyNode> rootToTargetChain,
        string actorId,
        IEnumerable<string>? ambientRoles)
    {
        var leaf = rootToTargetChain[^1];
        if (string.Equals(leaf.OwnerActorId, actorId, StringComparison.Ordinal))
        {
            return new EffectivePermissionDecision(
                TenantId: normalizedTenantId,
                TargetNodeId: leaf.NodeId,
                CallerActorId: actorId,
                EffectivePermissions: PermissionFlags.Full,
                LockedDenyPermissions: PermissionFlags.None,
                GrantedByOwnership: true,
                SubstitutionUsed: null,
                AncestorDepth: rootToTargetChain.Count,
                DynamicExpirationUtc: null);
        }

        var roles = _roleDirectory.GetEffectiveRolesForActor(normalizedTenantId, actorId, ambientRoles);
        var effective = PermissionFlags.None;
        var lockedDeny = PermissionFlags.None;

        foreach (var node in rootToTargetChain)
        {
            var levelAllow = node.IsPublicRead ? PermissionFlags.Read : PermissionFlags.None;
            var levelDeny = PermissionFlags.None;
            var levelLockDeny = PermissionFlags.None;

            foreach (var entry in node.AclEntries)
            {
                var matches = entry.PrincipalKind switch
                {
                    PrincipalKind.Actor => string.Equals(entry.PrincipalValue, actorId, StringComparison.Ordinal),
                    PrincipalKind.RoleMnemonic => roles.Contains(entry.PrincipalValue),
                    _ => false,
                };

                if (!matches)
                {
                    continue;
                }

                if (entry.Effect == AccessRuleEffect.Allow)
                {
                    levelAllow |= entry.Permissions;
                }
                else
                {
                    levelDeny |= entry.Permissions;
                    if (entry.EnforceDenyOnDescendants)
                    {
                        levelLockDeny |= entry.Permissions;
                    }
                }
            }

            levelAllow &= ~levelDeny;
            levelAllow &= ~lockedDeny;

            effective = (effective | levelAllow) & ~levelDeny & ~lockedDeny;
            lockedDeny |= levelLockDeny;
        }

        return new EffectivePermissionDecision(
            TenantId: normalizedTenantId,
            TargetNodeId: leaf.NodeId,
            CallerActorId: actorId,
            EffectivePermissions: effective,
            LockedDenyPermissions: lockedDeny,
            GrantedByOwnership: false,
            SubstitutionUsed: null,
            AncestorDepth: rootToTargetChain.Count,
            DynamicExpirationUtc: null);
    }
}
