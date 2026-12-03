using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Persistence;

public sealed class AetherTransactionalStore : ISchemaBackingStore, IAccessBackingStore
{
    public SnapshotTable<string, DocumentSchemaSpec> Schemas { get; } = new("schemas", StringComparer.OrdinalIgnoreCase);
    public SnapshotTable<string, HierarchyNode> HierarchyNodes { get; } = new("hierarchy_nodes", StringComparer.Ordinal);
    public SnapshotTable<string, RoleDefinitionRecord> Roles { get; } = new("roles", StringComparer.OrdinalIgnoreCase);
    public SnapshotTable<string, SubstitutionRuleRecord> Substitutions { get; } = new("substitutions", StringComparer.Ordinal);
    public SnapshotTable<string, DocumentCardRecord> Documents { get; } = new("documents", StringComparer.Ordinal);
    public SnapshotTable<string, WorkflowInstanceRecord> Workflows { get; } = new("workflows", StringComparer.Ordinal);
    public SnapshotTable<string, DocumentProjectionRecord> Projections { get; } = new("projections", StringComparer.Ordinal);
    public SnapshotTable<string, AuditLedgerRecord> AuditEntries { get; } = new("audit_entries", StringComparer.Ordinal);
    public SnapshotTable<string, TenantAuditHeadRecord> AuditHeads { get; } = new("audit_heads", StringComparer.OrdinalIgnoreCase);
    public SnapshotTable<string, OutboxMessageRecord> OutboxMessages { get; } = new("outbox_messages", StringComparer.Ordinal);
    public SnapshotTable<string, InboxDedupRecord> InboxReceipts { get; } = new("inbox_receipts", StringComparer.Ordinal);
    public SnapshotTable<string, DeadLetterEntryRecord> DeadLetters { get; } = new("dead_letters", StringComparer.Ordinal);

    private readonly List<ITransactionResource> _extraResources = new();
    private IMvccUnitOfWorkManager? _uowManager;

    public IMvccUnitOfWorkManager UnitOfWork =>
        _uowManager ??= new MvccUnitOfWorkManager(GetAllResources());

    public void RegisterAdditionalResource(ITransactionResource resource)
    {
        if (_uowManager is not null)
        {
            throw new InvalidOperationException("Cannot register transaction resources after UnitOfWork initialization.");
        }

        _extraResources.Add(resource ?? throw new ArgumentNullException(nameof(resource)));
    }

    public IReadOnlyList<ITransactionResource> GetAllResources()
    {
        var baseList = new List<ITransactionResource>
        {
            Schemas,
            HierarchyNodes,
            Roles,
            Substitutions,
            Documents,
            Workflows,
            Projections,
            AuditEntries,
            AuditHeads,
            OutboxMessages,
            InboxReceipts,
            DeadLetters,
        };
        baseList.AddRange(_extraResources);
        return baseList;
    }

    public static string TenantScopedKey(string normalizedTenantId, string id) =>
        $"{normalizedTenantId.Trim().ToLowerInvariant()}::{id.Trim()}";

    public bool HasUncommittedSchemaWrite(string normalizedTenantId, string normalizedMnemonic) =>
        Schemas.HasKeyStaged(TenantScopedKey(normalizedTenantId, normalizedMnemonic.ToLowerInvariant()));

    public DocumentSchemaSpec? GetSchema(string normalizedTenantId, string normalizedMnemonic) =>
        Schemas.Find(TenantScopedKey(normalizedTenantId, normalizedMnemonic.ToLowerInvariant()));

    public void SaveSchema(DocumentSchemaSpec spec, Action postCommitInvalidation)
    {
        Schemas.Upsert(TenantScopedKey(spec.TenantId, spec.Mnemonic.ToLowerInvariant()), spec);
        EnqueueOrRunPostCommit(postCommitInvalidation);
    }

    public bool HasUncommittedAccessWrite(string normalizedTenantId) =>
        HierarchyNodes.HasActiveChanges || Roles.HasActiveChanges || Substitutions.HasActiveChanges;

    public HierarchyNode? GetNode(string normalizedTenantId, string nodeId) =>
        HierarchyNodes.Find(TenantScopedKey(normalizedTenantId, nodeId));

    public IReadOnlyList<HierarchyNode> ListNodesByTenant(string normalizedTenantId) =>
        HierarchyNodes.SnapshotAll(n => string.Equals(n.TenantId, normalizedTenantId, StringComparison.OrdinalIgnoreCase));

    public void SaveNode(HierarchyNode node, Action postCommitInvalidation)
    {
        HierarchyNodes.Upsert(TenantScopedKey(node.TenantId, node.NodeId), node);
        EnqueueOrRunPostCommit(postCommitInvalidation);
    }

    public RoleDefinitionRecord? GetRole(string normalizedTenantId, string normalizedMnemonic) =>
        Roles.Find(TenantScopedKey(normalizedTenantId, normalizedMnemonic.ToLowerInvariant()));

    public IReadOnlyList<RoleDefinitionRecord> ListRolesByTenant(string normalizedTenantId) =>
        Roles.SnapshotAll(r => string.Equals(r.TenantId, normalizedTenantId, StringComparison.OrdinalIgnoreCase));

    public void SaveRole(RoleDefinitionRecord role, Action postCommitInvalidation)
    {
        Roles.Upsert(TenantScopedKey(role.TenantId, role.Mnemonic.ToLowerInvariant()), role);
        EnqueueOrRunPostCommit(postCommitInvalidation);
    }

    public SubstitutionRuleRecord? GetSubstitution(string normalizedTenantId, string ruleId) =>
        Substitutions.Find(TenantScopedKey(normalizedTenantId, ruleId));

    public IReadOnlyList<SubstitutionRuleRecord> ListSubstitutionsByTenant(string normalizedTenantId) =>
        Substitutions.SnapshotAll(s => string.Equals(s.TenantId, normalizedTenantId, StringComparison.OrdinalIgnoreCase));

    public void SaveSubstitution(SubstitutionRuleRecord rule, Action postCommitInvalidation)
    {
        Substitutions.Upsert(TenantScopedKey(rule.TenantId, rule.RuleId), rule);
        EnqueueOrRunPostCommit(postCommitInvalidation);
    }

    public void EnqueueOrRunPostCommit(Action callback, int order = 10)
    {
        var active = UnitOfWork.Current;
        if (active is not null)
        {
            active.RegisterPostCommit(new DelegatePostCommitHook(callback, order));
        }
        else
        {
            callback();
        }
    }
}
