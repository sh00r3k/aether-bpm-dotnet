using Aether.Abstractions;

namespace Aether.Access.Abstractions;

public interface IAccessBackingStore
{
    bool HasUncommittedAccessWrite(string normalizedTenantId);
    HierarchyNode? GetNode(string normalizedTenantId, string nodeId);
    IReadOnlyList<HierarchyNode> ListNodesByTenant(string normalizedTenantId);
    void SaveNode(HierarchyNode node, Action postCommitInvalidation);

    RoleDefinitionRecord? GetRole(string normalizedTenantId, string normalizedMnemonic);
    IReadOnlyList<RoleDefinitionRecord> ListRolesByTenant(string normalizedTenantId);
    void SaveRole(RoleDefinitionRecord role, Action postCommitInvalidation);

    SubstitutionRuleRecord? GetSubstitution(string normalizedTenantId, string ruleId);
    IReadOnlyList<SubstitutionRuleRecord> ListSubstitutionsByTenant(string normalizedTenantId);
    void SaveSubstitution(SubstitutionRuleRecord rule, Action postCommitInvalidation);
}

public interface IHierarchyNodeService
{
    HierarchyNode CreateWorkspace(string nodeId, string slug, string displayName, bool isPublicRead, IReadOnlyList<AclGrantEntry>? acl = null);
    HierarchyNode CreateFolder(string nodeId, string parentNodeId, string slug, string displayName, bool isPublicRead, IReadOnlyList<AclGrantEntry>? acl = null);
    HierarchyNode CreateCardNode(string nodeId, string folderNodeId, string slug, string displayName, string schemaMnemonic, string ownerActorId);
    HierarchyNode UpdateNodeAcl(string nodeId, bool isPublicRead, IReadOnlyList<AclGrantEntry> aclEntries, long? expectedRowVersion = null);
    HierarchyNode MoveNode(string nodeId, string newParentNodeId);
    HierarchyNode? FindNode(string nodeId);
    IReadOnlyList<HierarchyNode> ResolveAncestorChain(string nodeId);
    IReadOnlyList<HierarchyNode> CollectSubtree(string rootNodeId);
}

public interface IRoleDirectoryService
{
    RoleDefinitionRecord UpsertRole(string mnemonic, string description, IReadOnlyList<string> memberActorIds);
    IReadOnlySet<string> GetEffectiveRolesForActor(string normalizedTenantId, string actorId, IEnumerable<string>? ambientRoles = null);
}

public interface ISubstitutionService
{
    SubstitutionRuleRecord GrantSubstitution(
        string ruleId,
        string principalActorId,
        string deputyActorId,
        DateTimeOffset validFromUtc,
        DateTimeOffset validUntilUtc,
        IReadOnlyList<string>? allowedSchemaMnemonics,
        PermissionFlags delegatedPermissions,
        decimal? maxApprovalAmount,
        string reason);

    SubstitutionRuleRecord RevokeSubstitution(string ruleId, string reason);

    IReadOnlyList<SubstitutionRuleRecord> FindActiveForDeputy(
        string normalizedTenantId,
        string deputyActorId,
        string? requiredPrincipalId = null,
        string? schemaMnemonic = null,
        decimal? amount = null);
}

public interface IAccessDecisionEngine
{
    EffectivePermissionDecision AuthorizeNode(AccessProbeRequest request);
    EffectivePermissionDecision AuthorizeByPath(string slashSeparatedPath, PermissionFlags requiredPermissions);
}
