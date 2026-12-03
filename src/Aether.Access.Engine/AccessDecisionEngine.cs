using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Ambient;
using Aether.Caching.Abstractions;

namespace Aether.Access.Engine;

public sealed class AccessDecisionEngine : IAccessDecisionEngine
{
    private readonly IAmbientScopeManager _ambient;
    private readonly IAccessBackingStore _store;
    private readonly IHierarchyNodeService _hierarchy;
    private readonly IRoleDirectoryService _roles;
    private readonly PermissionInheritanceResolver _resolver;
    private readonly ITwoTierCacheEngine _cache;
    private readonly ISystemClock _clock;

    public AccessDecisionEngine(
        IAmbientScopeManager ambient,
        IAccessBackingStore store,
        IHierarchyNodeService hierarchy,
        IRoleDirectoryService roles,
        PermissionInheritanceResolver resolver,
        ITwoTierCacheEngine cache,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _hierarchy = hierarchy ?? throw new ArgumentNullException(nameof(hierarchy));
        _roles = roles ?? throw new ArgumentNullException(nameof(roles));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public EffectivePermissionDecision AuthorizeNode(AccessProbeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var caller = _ambient.RequireCurrent();
        var requiredMask = request.RequiredPermissions | PermissionFlags.Read;

        if (!string.IsNullOrWhiteSpace(request.ExpectedParentNodeId))
        {
            var parentNode = _store.GetNode(caller.TenantId, request.ExpectedParentNodeId.Trim());
            if (parentNode is null)
            {
                throw DomainException.NotFound("HierarchyNode", request.ExpectedParentNodeId);
            }

            var candidateNode = _store.GetNode(caller.TenantId, request.TargetNodeId);
            if (candidateNode is null || !string.Equals(candidateNode.ParentNodeId, parentNode.NodeId, StringComparison.Ordinal))
            {
                var parentDecision = EvaluateCachedOrCompute(
                    caller,
                    parentNode.NodeId,
                    PermissionFlags.Read,
                    request.OnBehalfOfPrincipalId,
                    request.SchemaMnemonicContext,
                    request.ApprovalAmountContext);

                if (!parentDecision.HasRequired(PermissionFlags.Read))
                {
                    throw DomainException.PermissionDenied(
                        request.TargetNodeId,
                        "Caller cannot enumerate children beneath an unreadable parent container.");
                }

                throw DomainException.NotFound("HierarchyNode", request.TargetNodeId);
            }
        }

        var target = _store.GetNode(caller.TenantId, request.TargetNodeId);
        if (target is null)
        {
            throw DomainException.NotFound("HierarchyNode", request.TargetNodeId);
        }

        var decision = EvaluateCachedOrCompute(
            caller,
            target.NodeId,
            requiredMask,
            request.OnBehalfOfPrincipalId,
            request.SchemaMnemonicContext,
            request.ApprovalAmountContext);

        if (!decision.HasRequired(requiredMask))
        {
            throw DomainException.PermissionDenied(request.TargetNodeId);
        }

        return decision;
    }

    public EffectivePermissionDecision AuthorizeByPath(string slashSeparatedPath, PermissionFlags requiredPermissions)
    {
        var caller = _ambient.RequireCurrent();
        if (string.IsNullOrWhiteSpace(slashSeparatedPath))
        {
            throw DomainException.InvalidHierarchy("Hierarchy path cannot be empty.");
        }

        var segments = slashSeparatedPath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(MnemonicNormalizer.NormalizeSlug)
            .ToArray();

        if (segments.Length == 0)
        {
            throw DomainException.InvalidHierarchy("Hierarchy path contains no valid segments.");
        }

        var allNodes = _store.ListNodesByTenant(caller.TenantId);
        HierarchyNode? current = null;
        HierarchyNode? deepestExisting = null;

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            var parentId = current?.NodeId;
            var match = allNodes.FirstOrDefault(n =>
                string.Equals(n.ParentNodeId, parentId, StringComparison.Ordinal)
                && string.Equals(n.Slug, seg, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                if (deepestExisting is null)
                {
                    throw DomainException.NotFound("HierarchyPath", slashSeparatedPath);
                }

                var ancestorDecision = EvaluateCachedOrCompute(
                    caller,
                    deepestExisting.NodeId,
                    PermissionFlags.Read,
                    null,
                    null,
                    null);

                if (!ancestorDecision.HasRequired(PermissionFlags.Read))
                {
                    throw DomainException.PermissionDenied(slashSeparatedPath);
                }

                throw DomainException.NotFound("HierarchyPath", slashSeparatedPath);
            }

            current = match;
            deepestExisting = match;
        }

        var requiredMask = requiredPermissions | PermissionFlags.Read;
        var finalDecision = EvaluateCachedOrCompute(caller, current!.NodeId, requiredMask, null, null, null);
        if (!finalDecision.HasRequired(requiredMask))
        {
            throw DomainException.PermissionDenied(slashSeparatedPath);
        }

        return finalDecision;
    }

    private EffectivePermissionDecision EvaluateCachedOrCompute(
        AmbientFrame caller,
        string nodeId,
        PermissionFlags requiredMask,
        string? onBehalfOf,
        string? schemaContext,
        decimal? amountContext)
    {
        var effectivePrincipal = onBehalfOf ?? caller.DelegatedFromActorId;
        if (_store.HasUncommittedAccessWrite(caller.TenantId))
        {
            var chainDirect = _hierarchy.ResolveAncestorChain(nodeId);
            return _resolver.EvaluateChain(
                caller.TenantId,
                chainDirect,
                caller.ActorId,
                caller.Roles,
                requiredMask,
                effectivePrincipal,
                schemaContext,
                amountContext);
        }

        var roleSignature = string.Join(",", caller.Roles.OrderBy(static r => r, StringComparer.Ordinal));
        var cacheKey =
            $"acl-eval:{nodeId}:actor={caller.ActorId}:roles={roleSignature}:principal={effectivePrincipal ?? "-"}:req={(int)requiredMask}:sch={schemaContext ?? "-"}:amt={amountContext?.ToString() ?? "-"}";

        var probe = _cache.TryGet<EffectivePermissionDecision>(caller.TenantId, cacheKey);
        if (probe.Found && probe.Value is not null)
        {
            if (!probe.Value.DynamicExpirationUtc.HasValue || _clock.UtcNow < probe.Value.DynamicExpirationUtc.Value)
            {
                return probe.Value;
            }

            _cache.EvictKey(caller.TenantId, cacheKey);
        }

        var chain = _hierarchy.ResolveAncestorChain(nodeId);
        var computed = _resolver.EvaluateChain(
            caller.TenantId,
            chain,
            caller.ActorId,
            caller.Roles,
            requiredMask,
            effectivePrincipal,
            schemaContext,
            amountContext);

        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            MnemonicNormalizer.FormatCacheTag("acl-actor", caller.ActorId),
            MnemonicNormalizer.FormatCacheTag("substitution-deputy", caller.ActorId),
        };

        foreach (var anc in chain)
        {
            tags.Add(MnemonicNormalizer.FormatCacheTag("acl-node", anc.NodeId));
        }

        foreach (var role in _roles.GetEffectiveRolesForActor(caller.TenantId, caller.ActorId, caller.Roles))
        {
            tags.Add(MnemonicNormalizer.FormatCacheTag("acl-role", role));
        }

        if (!string.IsNullOrWhiteSpace(effectivePrincipal))
        {
            tags.Add(MnemonicNormalizer.FormatCacheTag("acl-actor", effectivePrincipal));
            tags.Add(MnemonicNormalizer.FormatCacheTag("substitution-principal", effectivePrincipal));
        }

        if (computed.SubstitutionUsed is not null)
        {
            tags.Add(MnemonicNormalizer.FormatCacheTag("acl-actor", computed.SubstitutionUsed.PrincipalActorId));
            tags.Add(MnemonicNormalizer.FormatCacheTag("substitution-principal", computed.SubstitutionUsed.PrincipalActorId));
        }

        var l1Ttl = TimeSpan.FromMinutes(5);
        var l2Ttl = TimeSpan.FromMinutes(20);
        if (computed.DynamicExpirationUtc.HasValue)
        {
            var rem = computed.DynamicExpirationUtc.Value - _clock.UtcNow;
            if (rem <= TimeSpan.Zero)
            {
                return computed;
            }

            if (rem < l1Ttl) l1Ttl = rem;
            if (rem < l2Ttl) l2Ttl = rem;
        }

        _cache.Set(caller.TenantId, cacheKey, computed, new CacheWritePolicy(l1Ttl, l2Ttl, tags));
        return computed;
    }
}
