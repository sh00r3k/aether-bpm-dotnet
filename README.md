# AetherBPM

[![CI](https://github.com/sh00r3k/aether-bpm-dotnet/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/sh00r3k/aether-bpm-dotnet/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A 16-project, zero-external-dependency `.NET 10` modular monolith implementing an enterprise Document Management & Multi-Stage Approval Workflow engine.

Every subsystem—from copy-on-write MVCC transactions with nested savepoints and a SHA-256 hash-chained audit ledger to expression-compiled dynamic schemas, hierarchical ACLs with temporary deputy substitutions, two-tier tag-epoch caching, and a transactional Outbox/Inbox + Dead-Letter Queue—is implemented directly against the `.NET 10` Base Class Library (`NuGet.Config` clears all external feeds for deterministic, hermetic builds).

## Architectural Overview

```text
                             ┌───────────────────────────────────────────┐
                             │               AetherGateway               │
                             │  ScopeAuth ──► AccessAuthz ──► UnitOfWork │
                             └─────────────────────┬─────────────────────┘
                                                   │
         ┌─────────────────────┬───────────────────┼───────────────────┬─────────────────────┐
         ▼                     ▼                   ▼                   ▼                     ▼
┌─────────────────┐  ┌──────────────────┐ ┌─────────────────┐ ┌─────────────────┐  ┌──────────────────┐
│  Aether.Access  │  │ Aether.Metadata  │ │ Aether.Workflow │ │  Aether.Audit   │  │ Aether.Messaging │
│  Hierarchy ACL  │  │ Expression Trees │ │ Quorum/Unanimous│ │ SHA-256 Chain & │  │ Outbox / Inbox & │
│ & Substitutions │  │ & Redacted Diffs │ │  & SLA Tracker  │ │ Pre/Post Diffs  │  │   DLQ Replay     │
└────────┬────────┘  └────────┬─────────┘ └────────┬────────┘ └────────┬────────┘  └────────┬─────────┘
         │                    │                    │                   │                    │
         └────────────────────┴──────────┬─────────┴─────────┬─────────┴────────────────────┘
                                         ▼                   ▼
                             ┌─────────────────────┐ ┌─────────────────────┐
                             │ Aether.Persistence  │ │   Aether.Caching    │
                             │  MVCC SnapshotTable │ │ L1 Object + L2 UTF8 │
                             │ & Nested Savepoints │ │  Tag-Epoch Engine   │
                             └─────────────────────┘ └─────────────────────┘
```

### Key Subsystems

1. **MVCC Unit of Work & Nested Savepoints (`Aether.Persistence`)**
   - Copy-on-write `SnapshotTable<TKey, TValue>` partitions isolate uncommitted writes per transaction without global read locks.
   - `MvccUnitOfWorkManager` propagates sessions via `AsyncLocal<T>`, supporting both `BeginOrJoin()` nested savepoints (partial rollback of inner scopes without poisoning the outer transaction) and `BeginRequiresNew()` isolated overlays.
   - Supports pre-commit optimistic concurrency checks (`ExpectedRowVersion`), post-commit cache invalidation callbacks (fired strictly after outer commit succeeds), and rollback compensation hooks.

2. **Tamper-Evident SHA-256 Audit Ledger (`Aether.Audit.*`)**
   - `TransactionalAuditLedgerStore` maintains a per-tenant cryptographic hash chain (`PrevHash -> EntryHash` anchored to a deterministic tenant genesis hash).
   - `AuditMutationInterceptor` and `DynamicDiffEngine` capture pre/post-image attribute diffs inside the active transaction while automatically masking schema-designated sensitive fields as `[REDACTED]`.
   - `AuditChainVerifier` recomputes every link and payload digest to detect out-of-band tampering, row deletion, or sequence gaps.

3. **Two-Tier Tag-Epoch Cache (`Aether.Caching.*`)**
   - Combines a fast L1 in-memory object partition with an L2 UTF-8 JSON byte partition protected by SHA-256 payload checksums.
   - `TagEpochCoordinator` provides O(1) logical invalidation across composite tags (document ID, schema mnemonic, role, and hierarchy ACL node) via monotonically advancing per-tenant tag epochs—avoiding expensive key-prefix scans.
   - Includes single-flight stampede coordination and automatic cache TTL clamping when access decisions depend on expiring substitution rules.

4. **Hierarchical ACL & Temporary Deputy Substitutions (`Aether.Access.*`)**
   - Models `Workspace -> Folder -> Card` trees with inherited `AclGrantEntry` permissions where explicit `Deny` overrides `Allow` (including `EnforceDenyOnDescendants`).
   - Enforces anti-IDOR parent/path consistency (`CheckNodeAccess`, `CheckPathAccess`) so unauthorized callers cannot probe node existence across folders or tenants.
   - `SubstitutionService` resolves time-bounded principal-to-deputy delegations (`SubstitutionRuleRecord`) constrained by UTC validity windows, allowed document schemas, delegated `PermissionFlags`, and `MaxApprovalAmount` ceilings.

5. **Expression-Compiled Dynamic Metadata Runtime (`Aether.Metadata.*`)**
   - `ExpressionSchemaCompiler` compiles declarative `DocumentSchemaSpec` blueprints via `System.Linq.Expressions` into fast delegates for required-field checks, type/range/regex constraints, post-submit field immutability, cross-field rules, and approval-amount extraction.
   - `MetadataConditionEvaluator` evaluates nested `ConditionGroupSpec` predicates used by workflow submission guards, stage routing conditions, and final approval gates.

6. **Multi-Stage Approval Workflows & SLA Escalation (`Aether.Workflow.Approval`)**
   - `ApprovalWorkflowCoordinator` orchestrates sequential, parallel quorum, and unanimous approval stages over versioned `WorkflowBlueprint` definitions.
   - `StageAssigneeAndSubstitutionResolver` validates direct role/actor authority as well as deputy votes (`OnBehalfOfPrincipalId`), preventing a principal and their deputy from double-voting on the same stage.
   - `QuorumAndSlaTracker` tracks stage deadlines via `ISystemClock` and escalates overdue stages atomically (`RunSlaEscalations()`).

7. **Transactional Outbox, Idempotent Inbox & DLQ (`Aether.Messaging.*`)**
   - `TransactionalOutboxPublisher` writes integration events into the MVCC store within the same Unit of Work as domain state mutations, stamping an HMAC-signed ambient scope token (`HmacScopeTokenCodec`) onto each envelope.
   - `OutboxBackgroundDispatcher` restores the originating tenant/actor ambient frame (`AmbientScopeManager`), enforces per-consumer idempotency via `TransactionalInboxStore` (`(TenantId, ConsumerName, MessageId)`), schedules exponential backoff retries on transient failures, and isolates exhausted deliveries into `DeadLetterService` for inspection and replay (`ListDeadLetters`, `RequeueDeadLetter`).

## Solution Layout (16 Projects)

| Project | Layer & Responsibility |
| --- | --- |
| `src/Aether.Abstractions` | Core primitives, `DomainException` & `AetherErrorCodes`, `PermissionFlags`, `ISystemClock` / `ControllableSystemClock`, transaction & pipeline contracts |
| `src/Aether.Ambient` | Immutable `AmbientFrame` (`AsyncLocal` tenant/actor/impersonation/delegation context) and HMAC-SHA256 `HmacScopeTokenCodec` |
| `src/Aether.Metadata.Abstractions` | `DynamicValue`, `DynamicAttributeMap`, `DocumentSchemaSpec`, cross-field constraint models, and diff contracts |
| `src/Aether.Metadata.Runtime` | `ExpressionSchemaCompiler`, `MetadataConditionEvaluator`, `DynamicDiffEngine`, and `MetadataSchemaRegistry` |
| `src/Aether.Caching.Abstractions` | `ITwoTierCacheEngine`, `CacheWritePolicy`, `SerializedCacheEnvelope`, and telemetry contracts |
| `src/Aether.Caching.TwoTier` | `TwoTierCacheEngine` (L1 object + L2 checksummed UTF-8 bytes) and `TagEpochCoordinator` |
| `src/Aether.Access.Abstractions` | `HierarchyNode`, `AclGrantEntry`, `RoleDefinitionRecord`, `SubstitutionRuleRecord`, and access probe models |
| `src/Aether.Access.Engine` | `AccessDecisionEngine`, `PermissionInheritanceResolver`, `HierarchyNodeService`, `RoleDirectoryService`, and `SubstitutionService` |
| `src/Aether.Persistence` | Copy-on-write `SnapshotTable<TKey, TValue>`, `MvccUnitOfWorkManager` with nested savepoints, and `AetherTransactionalStore` |
| `src/Aether.Audit.Abstractions` | `AuditLedgerEntry`, `AuditChainVerificationResult`, and query/interceptor interfaces |
| `src/Aether.Audit.Ledger` | `Sha256AuditHasher`, `TransactionalAuditLedgerStore`, `AuditChainVerifier`, and `AuditQueryService` |
| `src/Aether.Audit.Interceptors` | `AuditMutationInterceptor` (with `[REDACTED]` sensitive field masking), `EntityMutationTracker`, and `GovernanceAuditRecorder` |
| `src/Aether.Messaging.Abstractions` | `OutboxMessageEnvelope`, integration event contracts, `OutboxRetryOptions`, and `DeadLetterItem` |
| `src/Aether.Messaging.Outbox` | `TransactionalOutboxPublisher`, `TransactionalInboxStore`, `OutboxBackgroundDispatcher`, `OutboxConsumerRegistry`, and `DeadLetterService` |
| `src/Aether.Workflow.Approval` | `ApprovalWorkflowCoordinator`, `WorkflowBlueprintRegistry`, `StageAssigneeAndSubstitutionResolver`, and `QuorumAndSlaTracker` |
| `src/Aether.Gateway` | Unified `AetherGateway` facade, `CommandPipelineExecutor` middlewares, and built-in read-model projection & compliance outbox consumers |

## Quickstart

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0+`). No internet access or NuGet package restore from external feeds is needed:

```bash
dotnet build AetherBpm.sln -c Release
```

## Programmatic Usage Example

```csharp
using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Gateway;
using Aether.Metadata.Abstractions;
using Aether.Workflow.Approval;

var gateway = AetherGateway.CreateDefault();

using (gateway.OpenActorScope(tenantId: "acme", actorId: "alice", roles: ["tenant.admin", "finance.approver"]))
{
    gateway.CreateWorkspace(new CreateWorkspaceRequest(
        NodeId: "ws:finance",
        Slug: "finance",
        DisplayName: "Finance Workspace"));

    gateway.CreateFolder(new CreateFolderRequest(
        NodeId: "folder:invoices",
        ParentNodeId: "ws:finance",
        Slug: "invoices",
        DisplayName: "Vendor Invoices",
        InitialAcl:
        [
            new AclGrantEntry(AclSubjectKind.Role, "finance.approver", PermissionFlags.All, AclEffect.Allow)
        ]));

    gateway.UpsertSchema(new UpsertSchemaRequest(
        Mnemonic: "vendor.invoice",
        DisplayName: "Vendor Invoice",
        ApprovalAmountField: "amount",
        Fields:
        [
            new AttributeFieldSpec("vendor_name", AttributeDataType.String, IsRequired: true),
            new AttributeFieldSpec("amount", AttributeDataType.Decimal, IsRequired: true, MinDecimal: 0.01m),
            new AttributeFieldSpec("iban", AttributeDataType.String, IsRequired: true, IsRedactedInAudit: true)
        ]));

    gateway.RegisterWorkflowBlueprint(new RegisterWorkflowBlueprintRequest(
        BlueprintCode: "wf.vendor.invoice",
        SchemaMnemonic: "vendor.invoice",
        Stages:
        [
            new ApprovalStageBlueprint(
                StageCode: "finance-review",
                DisplayName: "Finance Approval",
                CompletionMode: StageCompletionMode.Unanimous,
                AllowedRoleMnemonics: ["finance.approver"])
        ]));

    var draft = gateway.CreateDocument(new CreateDocumentRequest(
        DocumentId: "inv-2026-001",
        FolderNodeId: "folder:invoices",
        Slug: "inv-2026-001",
        SchemaMnemonic: "vendor.invoice",
        Title: "Cloud Infrastructure Q4",
        Attributes: DynamicAttributeMap.FromPairs(
            ("vendor_name", DynamicValue.FromString("Contoso Cloud")),
            ("amount", DynamicValue.FromDecimal(12_500.00m)),
            ("iban", DynamicValue.FromString("DE89370400440532013000")))));

    var submitted = gateway.SubmitDocument(new SubmitDocumentRequest("inv-2026-001", draft.RowVersion));
    var approved = gateway.RecordApprovalDecision(new RecordApprovalDecisionRequest(
        DocumentId: "inv-2026-001",
        Outcome: VoteOutcome.Approve,
        Comment: "Verified against PO",
        ExpectedRowVersion: submitted.RowVersion));

    gateway.DispatchOutbox();
    var chainCheck = gateway.VerifyTenantAuditChain();
    // approved.State == DocumentLifecycleState.Approved, chainCheck.IsValid == true
}
```

## License

[MIT](LICENSE)
