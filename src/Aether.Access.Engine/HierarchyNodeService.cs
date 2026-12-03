using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Ambient;
using Aether.Caching.Abstractions;

namespace Aether.Access.Engine;

public sealed class HierarchyNodeService : IHierarchyNodeService
{
    private readonly IAmbientScopeManager _ambient;
    private readonly IAccessBackingStore _store;
    private readonly ITwoTierCacheEngine _cache;
    private readonly ISystemClock _clock;

    public HierarchyNodeService(
        IAmbientScopeManager ambient,
        IAccessBackingStore store,
        ITwoTierCacheEngine cache,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public HierarchyNode CreateWorkspace(
        string nodeId,
        string slug,
        string displayName,
        bool isPublicRead,
        IReadOnlyList<AclGrantEntry>? acl = null)
    {
        var caller = _ambient.RequireCurrent();
        var cleanId = RequireNodeId(nodeId);
        var cleanSlug = MnemonicNormalizer.NormalizeSlug(slug);

        if (_store.GetNode(caller.TenantId, cleanId) is not null)
        {
            throw DomainException.InvalidHierarchy($"Node '{cleanId}' already exists.");
        }

        EnsureUniqueSiblingSlug(caller.TenantId, null, cleanSlug, null);

        var workspace = new HierarchyNode(
            NodeId: cleanId,
            TenantId: caller.TenantId,
            ParentNodeId: null,
            Kind: HierarchyNodeKind.Workspace,
            Slug: cleanSlug,
            DisplayName: RequireTitle(displayName),
            OwnerActorId: caller.ActorId,
            IsPublicRead: isPublicRead,
            AclEntries: NormalizeAcl(acl),
            BoundSchemaMnemonic: null,
            RowVersion: 1L,
            UpdatedAtUtc: _clock.UtcNow);

        var tenant = caller.TenantId;
        _store.SaveNode(workspace, () =>
            _cache.InvalidateTag(tenant, MnemonicNormalizer.FormatCacheTag("acl-node", cleanId)));
        return workspace.DeepClone();
    }

    public HierarchyNode CreateFolder(
        string nodeId,
        string parentNodeId,
        string slug,
        string displayName,
        bool isPublicRead,
        IReadOnlyList<AclGrantEntry>? acl = null)
    {
        var caller = _ambient.RequireCurrent();
        var cleanId = RequireNodeId(nodeId);
        var cleanSlug = MnemonicNormalizer.NormalizeSlug(slug);
        var parent = _store.GetNode(caller.TenantId, parentNodeId)
            ?? throw DomainException.NotFound("HierarchyNode", parentNodeId);

        if (parent.Kind == HierarchyNodeKind.CardRef)
        {
            throw DomainException.InvalidHierarchy("Cannot create a folder beneath a document card node.");
        }

        if (_store.GetNode(caller.TenantId, cleanId) is not null)
        {
            throw DomainException.InvalidHierarchy($"Node '{cleanId}' already exists.");
        }

        EnsureUniqueSiblingSlug(caller.TenantId, parent.NodeId, cleanSlug, null);

        var folder = new HierarchyNode(
            NodeId: cleanId,
            TenantId: caller.TenantId,
            ParentNodeId: parent.NodeId,
            Kind: HierarchyNodeKind.Folder,
            Slug: cleanSlug,
            DisplayName: RequireTitle(displayName),
            OwnerActorId: caller.ActorId,
            IsPublicRead: isPublicRead,
            AclEntries: NormalizeAcl(acl),
            BoundSchemaMnemonic: null,
            RowVersion: 1L,
            UpdatedAtUtc: _clock.UtcNow);

        var tenant = caller.TenantId;
        _store.SaveNode(folder, () =>
        {
            _cache.InvalidateTags(tenant, new[]
            {
                MnemonicNormalizer.FormatCacheTag("acl-node", cleanId),
                MnemonicNormalizer.FormatCacheTag("acl-node", parent.NodeId),
            });
        });

        return folder.DeepClone();
    }

    public HierarchyNode CreateCardNode(
        string nodeId,
        string folderNodeId,
        string slug,
        string displayName,
        string schemaMnemonic,
        string ownerActorId)
    {
        var caller = _ambient.RequireCurrent();
        var cleanId = RequireNodeId(nodeId);
        var cleanSlug = MnemonicNormalizer.NormalizeSlug(slug);
        var parent = _store.GetNode(caller.TenantId, folderNodeId)
            ?? throw DomainException.NotFound("HierarchyNode", folderNodeId);

        if (parent.Kind == HierarchyNodeKind.CardRef)
        {
            throw DomainException.InvalidHierarchy("Document card cannot be nested under another card.");
        }

        EnsureUniqueSiblingSlug(caller.TenantId, parent.NodeId, cleanSlug, cleanId);

        var card = new HierarchyNode(
            NodeId: cleanId,
            TenantId: caller.TenantId,
            ParentNodeId: parent.NodeId,
            Kind: HierarchyNodeKind.CardRef,
            Slug: cleanSlug,
            DisplayName: RequireTitle(displayName),
            OwnerActorId: MnemonicNormalizer.NormalizeActorId(ownerActorId),
            IsPublicRead: false,
            AclEntries: Array.Empty<AclGrantEntry>(),
            BoundSchemaMnemonic: MnemonicNormalizer.NormalizeMnemonic(schemaMnemonic),
            RowVersion: 1L,
            UpdatedAtUtc: _clock.UtcNow);

        var tenant = caller.TenantId;
        _store.SaveNode(card, () =>
            _cache.InvalidateTag(tenant, MnemonicNormalizer.FormatCacheTag("acl-node", cleanId)));
        return card.DeepClone();
    }

    public HierarchyNode UpdateNodeAcl(
        string nodeId,
        bool isPublicRead,
        IReadOnlyList<AclGrantEntry> aclEntries,
        long? expectedRowVersion = null)
    {
        var caller = _ambient.RequireCurrent();
        var existing = _store.GetNode(caller.TenantId, nodeId)
            ?? throw DomainException.NotFound("HierarchyNode", nodeId);

        if (expectedRowVersion.HasValue && existing.RowVersion != expectedRowVersion.Value)
        {
            throw DomainException.ConcurrencyConflict(nodeId, expectedRowVersion.Value, existing.RowVersion);
        }

        var subtreeIds = CollectSubtreeInternal(caller.TenantId, existing.NodeId)
            .Select(static n => n.NodeId)
            .ToArray();

        var updated = existing with
        {
            IsPublicRead = isPublicRead,
            AclEntries = NormalizeAcl(aclEntries),
            RowVersion = existing.RowVersion + 1L,
            UpdatedAtUtc = _clock.UtcNow,
        };

        var tenant = caller.TenantId;
        _store.SaveNode(updated, () =>
        {
            var tags = subtreeIds
                .Select(id => MnemonicNormalizer.FormatCacheTag("acl-node", id))
                .ToArray();
            _cache.InvalidateTags(tenant, tags);
        });

        return updated.DeepClone();
    }

    public HierarchyNode MoveNode(string nodeId, string newParentNodeId)
    {
        var caller = _ambient.RequireCurrent();
        var target = _store.GetNode(caller.TenantId, nodeId)
            ?? throw DomainException.NotFound("HierarchyNode", nodeId);
        if (target.Kind == HierarchyNodeKind.Workspace)
        {
            throw DomainException.InvalidHierarchy("Root workspace nodes cannot be reparented.");
        }

        var destParent = _store.GetNode(caller.TenantId, newParentNodeId)
            ?? throw DomainException.NotFound("HierarchyNode", newParentNodeId);
        if (destParent.Kind == HierarchyNodeKind.CardRef)
        {
            throw DomainException.InvalidHierarchy("Cannot move a node beneath a document card.");
        }

        var destChain = ResolveAncestorChainInternal(caller.TenantId, destParent.NodeId);
        if (destChain.Any(n => string.Equals(n.NodeId, target.NodeId, StringComparison.Ordinal)))
        {
            throw DomainException.InvalidHierarchy($"Moving '{nodeId}' under '{newParentNodeId}' creates a hierarchy cycle.");
        }

        EnsureUniqueSiblingSlug(caller.TenantId, destParent.NodeId, target.Slug, target.NodeId);
        var subtreeIds = CollectSubtreeInternal(caller.TenantId, target.NodeId).Select(static n => n.NodeId).ToArray();

        var moved = target with
        {
            ParentNodeId = destParent.NodeId,
            RowVersion = target.RowVersion + 1L,
            UpdatedAtUtc = _clock.UtcNow,
        };

        var tenant = caller.TenantId;
        _store.SaveNode(moved, () =>
        {
            var tags = subtreeIds.Select(id => MnemonicNormalizer.FormatCacheTag("acl-node", id)).ToList();
            tags.Add(MnemonicNormalizer.FormatCacheTag("acl-node", destParent.NodeId));
            _cache.InvalidateTags(tenant, tags);
        });

        return moved.DeepClone();
    }

    public HierarchyNode? FindNode(string nodeId)
    {
        var caller = _ambient.RequireCurrent();
        return _store.GetNode(caller.TenantId, nodeId)?.DeepClone();
    }

    public IReadOnlyList<HierarchyNode> ResolveAncestorChain(string nodeId)
    {
        var caller = _ambient.RequireCurrent();
        return ResolveAncestorChainInternal(caller.TenantId, nodeId);
    }

    public IReadOnlyList<HierarchyNode> CollectSubtree(string rootNodeId)
    {
        var caller = _ambient.RequireCurrent();
        return CollectSubtreeInternal(caller.TenantId, rootNodeId);
    }

    private IReadOnlyList<HierarchyNode> ResolveAncestorChainInternal(string tenantId, string nodeId)
    {
        var chain = new List<HierarchyNode>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? cursorId = nodeId;

        while (!string.IsNullOrEmpty(cursorId))
        {
            if (!visited.Add(cursorId))
            {
                throw DomainException.InvalidHierarchy($"Cycle detected while traversing hierarchy at '{cursorId}'.");
            }

            var node = _store.GetNode(tenantId, cursorId);
            if (node is null)
            {
                if (chain.Count == 0)
                {
                    throw DomainException.NotFound("HierarchyNode", nodeId);
                }

                throw DomainException.InvalidHierarchy($"Broken parent reference '{cursorId}' in hierarchy.");
            }

            chain.Add(node.DeepClone());
            cursorId = node.ParentNodeId;
        }

        chain.Reverse();
        return chain;
    }

    private IReadOnlyList<HierarchyNode> CollectSubtreeInternal(string tenantId, string rootNodeId)
    {
        var all = _store.ListNodesByTenant(tenantId);
        var byParent = all
            .Where(static n => n.ParentNodeId is not null)
            .GroupBy(static n => n.ParentNodeId!, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.ToArray(), StringComparer.Ordinal);

        var root = all.FirstOrDefault(n => string.Equals(n.NodeId, rootNodeId, StringComparison.Ordinal))
            ?? throw DomainException.NotFound("HierarchyNode", rootNodeId);

        var result = new List<HierarchyNode>();
        var queue = new Queue<HierarchyNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { root.NodeId };
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            result.Add(current.DeepClone());
            if (byParent.TryGetValue(current.NodeId, out var children))
            {
                foreach (var child in children)
                {
                    if (seen.Add(child.NodeId))
                    {
                        queue.Enqueue(child);
                    }
                }
            }
        }

        return result;
    }

    private void EnsureUniqueSiblingSlug(string tenantId, string? parentId, string slug, string? excludeNodeId)
    {
        var siblings = _store.ListNodesByTenant(tenantId)
            .Where(n => string.Equals(n.ParentNodeId, parentId, StringComparison.Ordinal)
                && !string.Equals(n.NodeId, excludeNodeId, StringComparison.Ordinal));

        if (siblings.Any(s => string.Equals(s.Slug, slug, StringComparison.OrdinalIgnoreCase)))
        {
            throw DomainException.InvalidHierarchy($"Sibling node with slug '{slug}' already exists under parent '{parentId ?? "root"}'.");
        }
    }

    private static IReadOnlyList<AclGrantEntry> NormalizeAcl(IReadOnlyList<AclGrantEntry>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return Array.Empty<AclGrantEntry>();
        }

        var normalized = new List<AclGrantEntry>(raw.Count);
        foreach (var entry in raw)
        {
            var val = entry.PrincipalKind == PrincipalKind.RoleMnemonic
                ? MnemonicNormalizer.NormalizeMnemonic(entry.PrincipalValue, "roleMnemonic")
                : MnemonicNormalizer.NormalizeActorId(entry.PrincipalValue);
            normalized.Add(new AclGrantEntry(
                entry.PrincipalKind,
                val,
                entry.Permissions,
                entry.Effect,
                entry.EnforceDenyOnDescendants));
        }

        return normalized;
    }

    private static string RequireNodeId(string raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? throw DomainException.InvalidHierarchy("Node identifier cannot be blank.")
            : raw.Trim();

    private static string RequireTitle(string raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? throw DomainException.InvalidHierarchy("Node display name cannot be blank.")
            : raw.Trim();
}
