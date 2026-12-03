using Aether.Abstractions;

namespace Aether.Access.Abstractions;

public enum HierarchyNodeKind
{
    Workspace = 0,
    Folder = 1,
    CardRef = 2,
}

public sealed record AclGrantEntry(
    PrincipalKind PrincipalKind,
    string PrincipalValue,
    PermissionFlags Permissions,
    AccessRuleEffect Effect,
    bool EnforceDenyOnDescendants = false) : IDeepCloneable<AclGrantEntry>
{
    public AclGrantEntry DeepClone() => this;
}

public sealed record HierarchyNode(
    string NodeId,
    string TenantId,
    string? ParentNodeId,
    HierarchyNodeKind Kind,
    string Slug,
    string DisplayName,
    string OwnerActorId,
    bool IsPublicRead,
    IReadOnlyList<AclGrantEntry> AclEntries,
    string? BoundSchemaMnemonic,
    long RowVersion,
    DateTimeOffset UpdatedAtUtc) : IEntity<string>, ITenantOwned, IVersionedRecord, IDeepCloneable<HierarchyNode>
{
    public string Id => NodeId;

    public HierarchyNode DeepClone() => new(
        NodeId,
        TenantId,
        ParentNodeId,
        Kind,
        Slug,
        DisplayName,
        OwnerActorId,
        IsPublicRead,
        AclEntries.Select(static e => e.DeepClone()).ToArray(),
        BoundSchemaMnemonic,
        RowVersion,
        UpdatedAtUtc);
}
