using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Ambient;
using Aether.Caching.Abstractions;

namespace Aether.Access.Engine;

public sealed class RoleDirectoryService : IRoleDirectoryService
{
    private readonly IAmbientScopeManager _ambient;
    private readonly IAccessBackingStore _store;
    private readonly ITwoTierCacheEngine _cache;
    private readonly ISystemClock _clock;

    public RoleDirectoryService(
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

    public RoleDefinitionRecord UpsertRole(string mnemonic, string description, IReadOnlyList<string> memberActorIds)
    {
        var caller = _ambient.RequireCurrent();
        var normMnemonic = MnemonicNormalizer.NormalizeMnemonic(mnemonic, nameof(mnemonic));
        var existing = _store.GetRole(caller.TenantId, normMnemonic);

        var cleanedMembers = (memberActorIds ?? Array.Empty<string>())
            .Where(static m => !string.IsNullOrWhiteSpace(m))
            .Select(static m => m.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static m => m, StringComparer.Ordinal)
            .ToArray();

        var affectedActors = new HashSet<string>(cleanedMembers, StringComparer.Ordinal);
        if (existing is not null)
        {
            foreach (var oldMember in existing.MemberActorIds)
            {
                affectedActors.Add(oldMember);
            }
        }

        var updated = new RoleDefinitionRecord(
            TenantId: caller.TenantId,
            Mnemonic: normMnemonic,
            Description: string.IsNullOrWhiteSpace(description) ? normMnemonic : description.Trim(),
            MemberActorIds: cleanedMembers,
            RowVersion: (existing?.RowVersion ?? 0L) + 1L,
            UpdatedAtUtc: _clock.UtcNow);

        var tenant = caller.TenantId;
        _store.SaveRole(updated, () =>
        {
            var tags = new List<string>
            {
                MnemonicNormalizer.FormatCacheTag("acl-role", normMnemonic),
            };
            foreach (var actor in affectedActors)
            {
                tags.Add(MnemonicNormalizer.FormatCacheTag("acl-actor", actor));
            }

            _cache.InvalidateTags(tenant, tags);
        });

        return updated.DeepClone();
    }

    public IReadOnlySet<string> GetEffectiveRolesForActor(
        string normalizedTenantId,
        string actorId,
        IEnumerable<string>? ambientRoles = null)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ambientRoles is not null)
        {
            foreach (var r in ambientRoles)
            {
                if (!string.IsNullOrWhiteSpace(r))
                {
                    result.Add(MnemonicNormalizer.NormalizeMnemonic(r, "role"));
                }
            }
        }

        foreach (var role in _store.ListRolesByTenant(normalizedTenantId))
        {
            if (role.MemberActorIds.Any(m => string.Equals(m, actorId, StringComparison.Ordinal)))
            {
                result.Add(role.Mnemonic);
            }
        }

        return result;
    }
}
