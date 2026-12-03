using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Ambient;
using Aether.Persistence;

namespace Aether.Workflow.Approval;

public sealed record ResolvedApproverAuthority(
    string ActingPrincipalId,
    string ExecutedByActorId,
    SubstitutionRuleRecord? ActiveSubstitution);

public sealed class StageAssigneeAndSubstitutionResolver
{
    private readonly IRoleDirectoryService _roles;
    private readonly ISubstitutionService _substitutions;

    public StageAssigneeAndSubstitutionResolver(
        IRoleDirectoryService roles,
        ISubstitutionService substitutions)
    {
        _roles = roles ?? throw new ArgumentNullException(nameof(roles));
        _substitutions = substitutions ?? throw new ArgumentNullException(nameof(substitutions));
    }

    public ResolvedApproverAuthority ResolveAuthority(
        AmbientFrame caller,
        StageStateRecord stage,
        string schemaMnemonic,
        decimal? approvalAmount,
        string? requestedPrincipalId)
    {
        var explicitDelegationRequested = !string.IsNullOrWhiteSpace(requestedPrincipalId)
            && !string.Equals(requestedPrincipalId.Trim(), caller.ActorId, StringComparison.Ordinal);

        if (!explicitDelegationRequested && IsActorEligibleOnStage(caller.TenantId, stage, caller.ActorId, caller.Roles))
        {
            return new ResolvedApproverAuthority(
                ActingPrincipalId: caller.ActorId,
                ExecutedByActorId: caller.ActorId,
                ActiveSubstitution: null);
        }

        var candidateRules = _substitutions.FindActiveForDeputy(
            normalizedTenantId: caller.TenantId,
            deputyActorId: caller.ActorId,
            requiredPrincipalId: explicitDelegationRequested ? requestedPrincipalId!.Trim() : null,
            schemaMnemonic: schemaMnemonic,
            amount: approvalAmount);

        foreach (var rule in candidateRules)
        {
            if ((rule.DelegatedPermissions & PermissionFlags.Approve) != PermissionFlags.Approve)
            {
                continue;
            }

            if (IsActorEligibleOnStage(caller.TenantId, stage, rule.PrincipalActorId, ambientRoles: null))
            {
                return new ResolvedApproverAuthority(
                    ActingPrincipalId: rule.PrincipalActorId,
                    ExecutedByActorId: caller.ActorId,
                    ActiveSubstitution: rule);
            }
        }

        throw DomainException.UnauthorizedApprover(stage.StageCode, caller.ActorId);
    }

    public bool IsActorEligibleOnStage(
        string normalizedTenantId,
        StageStateRecord stage,
        string actorId,
        IEnumerable<string>? ambientRoles)
    {
        if (stage.CandidateActorIds.Any(id => string.Equals(id, actorId, StringComparison.Ordinal)))
        {
            return true;
        }

        if (stage.CandidateRoleMnemonics.Count == 0)
        {
            return false;
        }

        var effectiveRoles = _roles.GetEffectiveRolesForActor(normalizedTenantId, actorId, ambientRoles);
        return stage.CandidateRoleMnemonics.Any(effectiveRoles.Contains);
    }
}
