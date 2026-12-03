using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Ambient;
using Aether.Caching.Abstractions;

namespace Aether.Access.Engine;

public sealed class SubstitutionService : ISubstitutionService
{
    private readonly IAmbientScopeManager _ambient;
    private readonly IAccessBackingStore _store;
    private readonly ITwoTierCacheEngine _cache;
    private readonly ISystemClock _clock;

    public SubstitutionService(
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

    public SubstitutionRuleRecord GrantSubstitution(
        string ruleId,
        string principalActorId,
        string deputyActorId,
        DateTimeOffset validFromUtc,
        DateTimeOffset validUntilUtc,
        IReadOnlyList<string>? allowedSchemaMnemonics,
        PermissionFlags delegatedPermissions,
        decimal? maxApprovalAmount,
        string reason)
    {
        var caller = _ambient.RequireCurrent();
        if (string.IsNullOrWhiteSpace(ruleId))
        {
            throw DomainException.InvalidSubstitution("Substitution rule id cannot be empty.");
        }

        var cleanPrincipal = MnemonicNormalizer.NormalizeActorId(principalActorId);
        var cleanDeputy = MnemonicNormalizer.NormalizeActorId(deputyActorId);
        if (string.Equals(cleanPrincipal, cleanDeputy, StringComparison.Ordinal))
        {
            throw DomainException.InvalidSubstitution("Principal actor cannot delegate substitution to themselves.");
        }

        var window = new TimeWindow(validFromUtc.ToUniversalTime(), validUntilUtc.ToUniversalTime());
        if (!window.IsWellFormed)
        {
            throw DomainException.InvalidSubstitution("Substitution ValidUntilUtc must be strictly after ValidFromUtc.");
        }

        if (delegatedPermissions == PermissionFlags.None)
        {
            throw DomainException.InvalidSubstitution("Substitution must grant at least one permission flag.");
        }

        if (maxApprovalAmount.HasValue && maxApprovalAmount.Value <= 0m)
        {
            throw DomainException.InvalidSubstitution("MaxApprovalAmount must be positive when specified.");
        }

        EnsureNoDelegationCycle(caller.TenantId, cleanPrincipal, cleanDeputy, window);

        var cleanSchemas = (allowedSchemaMnemonics ?? Array.Empty<string>())
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .Select(static s => MnemonicNormalizer.NormalizeMnemonic(s, "allowedSchema"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var existing = _store.GetSubstitution(caller.TenantId, ruleId.Trim());
        var record = new SubstitutionRuleRecord(
            RuleId: ruleId.Trim(),
            TenantId: caller.TenantId,
            PrincipalActorId: cleanPrincipal,
            DeputyActorId: cleanDeputy,
            ValidFromUtc: window.ValidFromUtc,
            ValidUntilUtc: window.ValidUntilUtc,
            AllowedSchemaMnemonics: cleanSchemas,
            DelegatedPermissions: delegatedPermissions,
            MaxApprovalAmount: maxApprovalAmount,
            Reason: string.IsNullOrWhiteSpace(reason) ? "Planned absence" : reason.Trim(),
            IsRevoked: false,
            RevokedAtUtc: null,
            RevokedByActorId: null,
            RowVersion: (existing?.RowVersion ?? 0L) + 1L);

        var tenant = caller.TenantId;
        _store.SaveSubstitution(record, () =>
        {
            _cache.InvalidateTags(tenant, new[]
            {
                MnemonicNormalizer.FormatCacheTag("acl-actor", cleanDeputy),
                MnemonicNormalizer.FormatCacheTag("acl-actor", cleanPrincipal),
                MnemonicNormalizer.FormatCacheTag("substitution-deputy", cleanDeputy),
                MnemonicNormalizer.FormatCacheTag("substitution-principal", cleanPrincipal),
            });
        });

        return record.DeepClone();
    }

    public SubstitutionRuleRecord RevokeSubstitution(string ruleId, string reason)
    {
        var caller = _ambient.RequireCurrent();
        var existing = _store.GetSubstitution(caller.TenantId, ruleId.Trim())
            ?? throw DomainException.NotFound("SubstitutionRule", ruleId);

        if (existing.IsRevoked)
        {
            return existing.DeepClone();
        }

        var revoked = existing with
        {
            IsRevoked = true,
            RevokedAtUtc = _clock.UtcNow,
            RevokedByActorId = caller.ActorId,
            Reason = string.IsNullOrWhiteSpace(reason) ? existing.Reason : reason.Trim(),
            RowVersion = existing.RowVersion + 1L,
        };

        var tenant = caller.TenantId;
        _store.SaveSubstitution(revoked, () =>
        {
            _cache.InvalidateTags(tenant, new[]
            {
                MnemonicNormalizer.FormatCacheTag("acl-actor", existing.DeputyActorId),
                MnemonicNormalizer.FormatCacheTag("acl-actor", existing.PrincipalActorId),
                MnemonicNormalizer.FormatCacheTag("substitution-deputy", existing.DeputyActorId),
                MnemonicNormalizer.FormatCacheTag("substitution-principal", existing.PrincipalActorId),
            });
        });

        return revoked.DeepClone();
    }

    public IReadOnlyList<SubstitutionRuleRecord> FindActiveForDeputy(
        string normalizedTenantId,
        string deputyActorId,
        string? requiredPrincipalId = null,
        string? schemaMnemonic = null,
        decimal? amount = null)
    {
        var now = _clock.UtcNow;
        return _store.ListSubstitutionsByTenant(normalizedTenantId)
            .Where(rule =>
                string.Equals(rule.DeputyActorId, deputyActorId, StringComparison.Ordinal)
                && rule.IsActiveAt(now)
                && (string.IsNullOrWhiteSpace(requiredPrincipalId)
                    || string.Equals(rule.PrincipalActorId, requiredPrincipalId.Trim(), StringComparison.Ordinal))
                && rule.SupportsSchema(schemaMnemonic)
                && rule.SupportsAmount(amount))
            .OrderByDescending(static r => r.ValidFromUtc)
            .Select(static r => r.DeepClone())
            .ToArray();
    }

    private void EnsureNoDelegationCycle(
        string tenantId,
        string principal,
        string deputy,
        TimeWindow candidateWindow)
    {
        var active = _store.ListSubstitutionsByTenant(tenantId)
            .Where(r => !r.IsRevoked && candidateWindow.Overlaps(new TimeWindow(r.ValidFromUtc, r.ValidUntilUtc)))
            .ToArray();

        var queue = new Queue<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { principal };
        queue.Enqueue(deputy);

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (!visited.Add(curr))
            {
                throw DomainException.InvalidSubstitution(
                    $"Circular substitution chain detected between '{principal}' and '{deputy}'.");
            }

            foreach (var edge in active.Where(r => string.Equals(r.PrincipalActorId, curr, StringComparison.Ordinal)))
            {
                queue.Enqueue(edge.DeputyActorId);
            }
        }
    }
}
