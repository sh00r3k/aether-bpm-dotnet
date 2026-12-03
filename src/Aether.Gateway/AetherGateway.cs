using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Access.Engine;
using Aether.Ambient;
using Aether.Audit.Abstractions;
using Aether.Audit.Interceptors;
using Aether.Audit.Ledger;
using Aether.Caching.Abstractions;
using Aether.Caching.TwoTier;
using Aether.Metadata.Abstractions;
using Aether.Metadata.Runtime;
using Aether.Messaging.Abstractions;
using Aether.Messaging.Outbox;
using Aether.Persistence;
using Aether.Workflow.Approval;

namespace Aether.Gateway;

public sealed class AetherGateway
{
    private const string RedactedText = "[REDACTED]";

    public ISystemClock Clock { get; }
    public IScopeTokenCodec TokenCodec { get; }
    public IAmbientScopeManager Ambient { get; }
    public ITwoTierCacheEngine Cache { get; }
    public AetherTransactionalStore Store { get; }

    private readonly IMetadataSchemaRegistry _schemas;
    private readonly IHierarchyNodeService _hierarchy;
    private readonly IRoleDirectoryService _roles;
    private readonly ISubstitutionService _substitutions;
    private readonly IAccessDecisionEngine _access;
    private readonly IAuditLedgerStore _auditLedger;
    private readonly IAuditQueryService _auditQuery;
    private readonly IDocumentAuditInterceptor _docAuditor;
    private readonly GovernanceAuditRecorder _govAuditor;
    private readonly IWorkflowBlueprintRegistry _blueprints;
    private readonly QuorumAndSlaTracker _slaTracker;
    private readonly ApprovalWorkflowCoordinator _workflows;
    private readonly IOutboxConsumerRegistry _consumerRegistry;
    private readonly IOutboxDispatcher _outboxDispatcher;
    private readonly IDeadLetterService _deadLetters;
    private readonly CommandPipelineExecutor _pipeline;

    public AetherGateway(
        ISystemClock? clock = null,
        OutboxRetryOptions? retryOptions = null,
        bool registerBuiltInOutboxConsumers = true)
    {
        Clock = clock ?? new ControllableSystemClock();
        TokenCodec = new HmacScopeTokenCodec(Clock);
        Ambient = new AmbientScopeManager(Clock, TokenCodec);
        Cache = new TwoTierCacheEngine(Clock);
        Store = new AetherTransactionalStore();

        var schemaCompiler = new ExpressionSchemaCompiler();
        var diffEngine = new DynamicDiffEngine();
        var conditionEvaluator = new MetadataConditionEvaluator();
        _schemas = new MetadataSchemaRegistry(Ambient, Store, schemaCompiler, Cache, Clock);

        _hierarchy = new HierarchyNodeService(Ambient, Store, Cache, Clock);
        _roles = new RoleDirectoryService(Ambient, Store, Cache, Clock);
        _substitutions = new SubstitutionService(Ambient, Store, Cache, Clock);
        var inheritanceResolver = new PermissionInheritanceResolver(_roles, _substitutions);
        _access = new AccessDecisionEngine(Ambient, Store, _hierarchy, _roles, inheritanceResolver, Cache, Clock);

        var auditHasher = new Sha256AuditHasher();
        _auditLedger = new TransactionalAuditLedgerStore(Ambient, Store, auditHasher, Clock);
        _auditQuery = new AuditQueryService(Ambient, Store);
        var mutationTracker = new EntityMutationTracker();
        _docAuditor = new AuditMutationInterceptor(_schemas, diffEngine, _auditLedger, mutationTracker);
        _govAuditor = new GovernanceAuditRecorder(_auditLedger);

        _consumerRegistry = new OutboxConsumerRegistry();
        var outboxPublisher = new TransactionalOutboxPublisher(Ambient, Store, _consumerRegistry, Clock);
        var inboxStore = new TransactionalInboxStore(Store, Clock);
        _deadLetters = new DeadLetterService(Ambient, Store, Clock);
        _outboxDispatcher = new OutboxBackgroundDispatcher(
            Ambient,
            Store,
            _consumerRegistry,
            inboxStore,
            retryOptions ?? new OutboxRetryOptions(),
            Clock);

        _blueprints = new WorkflowBlueprintRegistry(Ambient, Store, Clock);
        var authorityResolver = new StageAssigneeAndSubstitutionResolver(_roles, _substitutions);
        _slaTracker = new QuorumAndSlaTracker(Ambient, Store, _blueprints, outboxPublisher, Clock);
        _workflows = new ApprovalWorkflowCoordinator(
            Ambient,
            Store,
            _schemas,
            conditionEvaluator,
            _blueprints,
            authorityResolver,
            _slaTracker,
            outboxPublisher,
            Clock);

        _pipeline = new CommandPipelineExecutor(new IGatewayPipelineMiddleware[]
        {
            new ScopeAuthenticationMiddleware(Ambient),
            new AccessAuthorizationMiddleware(_access),
            new UnitOfWorkMiddleware(Store, mutationTracker),
        });

        if (registerBuiltInOutboxConsumers)
        {
            _consumerRegistry.Register(new ReadModelProjectionOutboxConsumer(Ambient, Store, Cache, Clock));
            _consumerRegistry.Register(new ComplianceLedgerOutboxConsumer(Ambient, _auditLedger));
        }
    }

    public static AetherGateway CreateDefault(
        ISystemClock? clock = null,
        OutboxRetryOptions? retryOptions = null) =>
        new(clock, retryOptions, registerBuiltInOutboxConsumers: true);

    public IDisposable OpenActorScope(
        string tenantId,
        string actorId,
        IEnumerable<string>? roles = null,
        string? correlationId = null,
        TimeSpan? ttl = null) =>
        Ambient.BeginScope(tenantId, actorId, roles, correlationId, ttl);

    public IDisposable OpenImpersonatedScope(string targetActorId, IEnumerable<string>? targetRoles = null) =>
        Ambient.BeginImpersonatedScope(targetActorId, targetRoles);

    public string MintCurrentScopeToken() => Ambient.MintCurrentScopeToken();

    public IDisposable RestoreScopeFromToken(string signedToken, bool enforceExpiration = true) =>
        Ambient.RestoreTokenScope(signedToken, enforceExpiration);

    public void RegisterOutboxConsumer(IOutboxConsumer consumer) =>
        _consumerRegistry.Register(consumer);

    public CallbackOutboxConsumer RegisterCallbackConsumer(
        string consumerName,
        IEnumerable<string> eventTypes,
        Action<OutboxMessageEnvelope, AmbientFrame, IUnitOfWorkSession> handler)
    {
        var consumer = new CallbackOutboxConsumer(consumerName, eventTypes, Ambient, handler);
        _consumerRegistry.Register(consumer);
        return consumer;
    }

    public HierarchyNode CreateWorkspace(CreateWorkspaceRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var created = _hierarchy.CreateWorkspace(
                    request.NodeId,
                    request.Slug,
                    request.DisplayName,
                    request.IsPublicRead,
                    request.InitialAcl);
                _govAuditor.RecordAccessGovernance("workspace.created", created.NodeId, "hierarchy.workspace", 0L, created.RowVersion, created.Slug);
                return created;
            });

    public HierarchyNode CreateFolder(CreateFolderRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(
                request.OperationName,
                requiresTransaction: true,
                targetNodeId: request.ParentNodeId,
                requiredNodePermissions: PermissionFlags.Create),
            () =>
            {
                var created = _hierarchy.CreateFolder(
                    request.NodeId,
                    request.ParentNodeId,
                    request.Slug,
                    request.DisplayName,
                    request.IsPublicRead,
                    request.InitialAcl);
                _govAuditor.RecordAccessGovernance("folder.created", created.NodeId, "hierarchy.folder", 0L, created.RowVersion, created.Slug);
                return created;
            });

    public HierarchyNode UpdateNodeAcl(UpdateNodeAclRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(
                request.OperationName,
                requiresTransaction: true,
                targetNodeId: request.NodeId,
                requiredNodePermissions: PermissionFlags.ManageAcl),
            () =>
            {
                var existing = _hierarchy.FindNode(request.NodeId)
                    ?? throw DomainException.NotFound("HierarchyNode", request.NodeId);
                var updated = _hierarchy.UpdateNodeAcl(
                    request.NodeId,
                    request.IsPublicRead,
                    request.AclEntries,
                    request.ExpectedRowVersion);
                _govAuditor.RecordAccessGovernance(
                    "node.acl_updated",
                    updated.NodeId,
                    "hierarchy.acl",
                    existing.RowVersion,
                    updated.RowVersion,
                    $"entries={updated.AclEntries.Count};public={updated.IsPublicRead}");
                return updated;
            });

    public RoleDefinitionRecord UpsertRole(UpsertRoleRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var updated = _roles.UpsertRole(request.Mnemonic, request.Description, request.MemberActorIds);
                _govAuditor.RecordAccessGovernance(
                    "role.upserted",
                    $"role:{updated.Mnemonic}",
                    updated.Mnemonic,
                    Math.Max(0, updated.RowVersion - 1),
                    updated.RowVersion,
                    $"members={updated.MemberActorIds.Count}");
                return updated;
            });

    public SubstitutionRuleRecord GrantSubstitution(GrantSubstitutionRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var rule = _substitutions.GrantSubstitution(
                    request.RuleId,
                    request.PrincipalActorId,
                    request.DeputyActorId,
                    request.ValidFromUtc,
                    request.ValidUntilUtc,
                    request.AllowedSchemaMnemonics,
                    request.DelegatedPermissions,
                    request.MaxApprovalAmount,
                    request.Reason);
                _govAuditor.RecordSubstitutionChange(
                    "substitution.granted",
                    rule.RuleId,
                    rule.PrincipalActorId,
                    rule.DeputyActorId,
                    Math.Max(0, rule.RowVersion - 1),
                    rule.RowVersion);
                return rule;
            });

    public SubstitutionRuleRecord RevokeSubstitution(RevokeSubstitutionRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var rule = _substitutions.RevokeSubstitution(request.RuleId, request.Reason);
                _govAuditor.RecordSubstitutionChange(
                    "substitution.revoked",
                    rule.RuleId,
                    rule.PrincipalActorId,
                    rule.DeputyActorId,
                    Math.Max(0, rule.RowVersion - 1),
                    rule.RowVersion);
                return rule;
            });

    public DocumentSchemaSpec UpsertSchema(UpsertSchemaRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var existing = _schemas.FindSchema(request.Mnemonic);
                var saved = _schemas.UpsertSchema(
                    request.Mnemonic,
                    request.DisplayName,
                    request.ApprovalAmountField,
                    request.Fields,
                    request.CrossFieldRules);
                _govAuditor.RecordSchemaUpsert(saved.Mnemonic, existing?.Version ?? 0, saved.Version, saved.RowVersion);
                return saved;
            });

    public WorkflowBlueprint RegisterWorkflowBlueprint(RegisterWorkflowBlueprintRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () => _blueprints.RegisterBlueprint(
                request.BlueprintCode,
                request.SchemaMnemonic,
                request.Stages,
                request.SubmissionGuard,
                request.FinalApprovalGuard));

    public DocumentProjectionDto CreateDocument(CreateDocumentRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(
                request.OperationName,
                requiresTransaction: true,
                targetNodeId: request.FolderNodeId,
                requiredNodePermissions: PermissionFlags.Create,
                schemaMnemonicContext: request.SchemaMnemonic),
            () =>
            {
                var caller = Ambient.RequireCurrent();
                if (string.IsNullOrWhiteSpace(request.DocumentId))
                {
                    throw DomainException.SchemaValidation("DocumentId cannot be blank.");
                }

                if (string.IsNullOrWhiteSpace(request.Title))
                {
                    throw DomainException.SchemaValidation("Document Title cannot be blank.");
                }

                var docKey = AetherTransactionalStore.TenantScopedKey(caller.TenantId, request.DocumentId.Trim());
                if (Store.Documents.Find(docKey) is not null)
                {
                    throw DomainException.SchemaValidation($"Document '{request.DocumentId}' already exists.");
                }

                var compiled = _schemas.GetRequiredCompiledSchema(request.SchemaMnemonic);
                var hydratedAttrs = compiled.ApplyDefaults(request.Attributes ?? DynamicAttributeMap.Empty);
                var report = compiled.Validate(hydratedAttrs);
                if (!report.IsValid)
                {
                    throw DomainException.SchemaValidation(report.Violations[0].Message);
                }

                var cardNodeId = BuildCardNodeId(request.DocumentId.Trim());
                _hierarchy.CreateCardNode(
                    cardNodeId,
                    request.FolderNodeId,
                    request.Slug,
                    request.Title.Trim(),
                    compiled.Mnemonic,
                    caller.ActorId);

                var now = Clock.UtcNow;
                var record = new DocumentCardRecord(
                    DocumentId: request.DocumentId.Trim(),
                    TenantId: caller.TenantId,
                    FolderNodeId: request.FolderNodeId.Trim(),
                    CardNodeId: cardNodeId,
                    SchemaMnemonic: compiled.Mnemonic,
                    SchemaVersion: compiled.Version,
                    Title: request.Title.Trim(),
                    State: DocumentLifecycleState.Draft,
                    CreatedByActorId: caller.ActorId,
                    LastModifiedByActorId: caller.ActorId,
                    LastDelegatedFromActorId: caller.DelegatedFromActorId,
                    Attributes: hydratedAttrs,
                    ActiveWorkflowInstanceId: null,
                    RowVersion: 1L,
                    CreatedAtUtc: now,
                    UpdatedAtUtc: now);

                Store.Documents.Upsert(docKey, record);
                _docAuditor.CaptureDocumentChange(AuditCategory.DocumentLifecycle, "document.created", null, record);

                var dto = BuildProjectionDto(record, null, compiled);
                var tenantCopy = caller.TenantId;
                Store.EnqueueOrRunPostCommit(() => CacheProjectionDto(tenantCopy, dto));
                return dto;
            });

    public DocumentProjectionDto UpdateDocument(UpdateDocumentRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var caller = Ambient.RequireCurrent();
                var docKey = AetherTransactionalStore.TenantScopedKey(caller.TenantId, request.DocumentId.Trim());
                var existing = Store.Documents.Find(docKey)
                    ?? throw DomainException.NotFound("Document", request.DocumentId);

                _access.AuthorizeNode(new AccessProbeRequest(
                    TargetNodeId: existing.CardNodeId,
                    RequiredPermissions: PermissionFlags.Write,
                    SchemaMnemonicContext: existing.SchemaMnemonic));

                if (existing.State is DocumentLifecycleState.Approved or DocumentLifecycleState.Rejected or DocumentLifecycleState.Archived)
                {
                    throw DomainException.WorkflowGuardRejected(
                        $"Document '{existing.DocumentId}' is finalized in state '{existing.State}' and cannot be modified.");
                }

                var compiled = _schemas.GetRequiredCompiledSchema(existing.SchemaMnemonic);
                var isPostSubmit = existing.State != DocumentLifecycleState.Draft;
                var candidateAttrs = compiled.ApplyDefaults(request.UpdatedAttributes ?? existing.Attributes);
                var report = compiled.Validate(candidateAttrs, isPostSubmitUpdate: isPostSubmit, previousAttributes: existing.Attributes);
                if (!report.IsValid)
                {
                    throw DomainException.SchemaValidation(report.Violations[0].Message);
                }

                var updated = existing with
                {
                    Title = string.IsNullOrWhiteSpace(request.NewTitle) ? existing.Title : request.NewTitle.Trim(),
                    SchemaVersion = compiled.Version,
                    Attributes = candidateAttrs,
                    LastModifiedByActorId = caller.ActorId,
                    LastDelegatedFromActorId = caller.DelegatedFromActorId,
                    RowVersion = existing.RowVersion + 1L,
                    UpdatedAtUtc = Clock.UtcNow,
                };

                Store.Documents.Upsert(docKey, updated);
                _docAuditor.CaptureDocumentChange(AuditCategory.DocumentLifecycle, "document.updated", existing, updated);

                var activeUow = Store.UnitOfWork.Current;
                void VerifyUpdateRowVersion()
                {
                    if (existing.RowVersion != request.ExpectedRowVersion)
                    {
                        throw DomainException.ConcurrencyConflict(existing.DocumentId, request.ExpectedRowVersion, existing.RowVersion);
                    }
                }

                if (activeUow is not null)
                {
                    activeUow.RegisterPreCommitStep(VerifyUpdateRowVersion);
                }
                else
                {
                    VerifyUpdateRowVersion();
                }

                var wf = string.IsNullOrWhiteSpace(updated.ActiveWorkflowInstanceId)
                    ? null
                    : Store.Workflows.Find(AetherTransactionalStore.TenantScopedKey(caller.TenantId, updated.ActiveWorkflowInstanceId));
                var dto = BuildProjectionDto(updated, wf, compiled);
                var tenantCopy = caller.TenantId;
                Store.EnqueueOrRunPostCommit(() =>
                {
                    Cache.InvalidateTag(tenantCopy, MnemonicNormalizer.FormatCacheTag("projection-doc", updated.DocumentId));
                    CacheProjectionDto(tenantCopy, dto);
                });
                return dto;
            });

    public DocumentProjectionDto SubmitDocument(SubmitDocumentRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var caller = Ambient.RequireCurrent();
                var docKey = AetherTransactionalStore.TenantScopedKey(caller.TenantId, request.DocumentId.Trim());
                var existing = Store.Documents.Find(docKey)
                    ?? throw DomainException.NotFound("Document", request.DocumentId);

                _access.AuthorizeNode(new AccessProbeRequest(
                    TargetNodeId: existing.CardNodeId,
                    RequiredPermissions: PermissionFlags.Submit,
                    SchemaMnemonicContext: existing.SchemaMnemonic));

                var (updatedDoc, wf) = _workflows.SubmitDocument(
                    existing,
                    request.ExpectedRowVersion,
                    (before, after) => _docAuditor.CaptureDocumentChange(
                        AuditCategory.DocumentLifecycle,
                        "document.submitted",
                        before,
                        after));

                var compiled = _schemas.GetRequiredCompiledSchema(updatedDoc.SchemaMnemonic);
                var dto = BuildProjectionDto(updatedDoc, wf, compiled);
                var tenantCopy = caller.TenantId;
                Store.EnqueueOrRunPostCommit(() =>
                {
                    Cache.InvalidateTag(tenantCopy, MnemonicNormalizer.FormatCacheTag("projection-doc", updatedDoc.DocumentId));
                    CacheProjectionDto(tenantCopy, dto);
                });
                return dto;
            });

    public DocumentProjectionDto RecordApprovalDecision(RecordApprovalDecisionRequest request) =>
        _pipeline.Execute(
            new GatewayExecutionContext(request.OperationName, requiresTransaction: true),
            () =>
            {
                var caller = Ambient.RequireCurrent();
                var docKey = AetherTransactionalStore.TenantScopedKey(caller.TenantId, request.DocumentId.Trim());
                var existing = Store.Documents.Find(docKey)
                    ?? throw DomainException.NotFound("Document", request.DocumentId);

                var compiled = _schemas.GetRequiredCompiledSchema(existing.SchemaMnemonic);
                var amount = compiled.ExtractApprovalAmount(existing.Attributes);

                _access.AuthorizeNode(new AccessProbeRequest(
                    TargetNodeId: existing.CardNodeId,
                    RequiredPermissions: PermissionFlags.Read,
                    OnBehalfOfPrincipalId: request.OnBehalfOfPrincipalId,
                    SchemaMnemonicContext: existing.SchemaMnemonic,
                    ApprovalAmountContext: amount));

                var transition = _workflows.RecordDecision(
                    existing,
                    request.Outcome,
                    request.Comment,
                    request.OnBehalfOfPrincipalId,
                    request.ExpectedRowVersion,
                    (before, after, auth, stageCode) =>
                    {
                        _govAuditor.RecordWorkflowVote(
                            after.DocumentId,
                            after.SchemaMnemonic,
                            stageCode,
                            request.Outcome,
                            auth.ActingPrincipalId,
                            after.RowVersion);
                        _docAuditor.CaptureDocumentChange(
                            AuditCategory.WorkflowDecision,
                            $"document.stage_{request.Outcome.ToString().ToLowerInvariant()}",
                            before,
                            after);
                    });

                var dto = BuildProjectionDto(transition.UpdatedDocument, transition.UpdatedWorkflow, compiled);
                var tenantCopy = caller.TenantId;
                Store.EnqueueOrRunPostCommit(() =>
                {
                    Cache.InvalidateTag(tenantCopy, MnemonicNormalizer.FormatCacheTag("projection-doc", dto.DocumentId));
                    CacheProjectionDto(tenantCopy, dto);
                });
                return dto;
            });

    public int RunSlaEscalations() =>
        _pipeline.Execute(
            new GatewayExecutionContext("workflow.sla_escalate", requiresTransaction: true),
            () => _slaTracker.EscalateOverdueStages());

    public DocumentProjectionDto GetDocumentProjection(string documentId, string? expectedFolderNodeId = null) =>
        _pipeline.Execute(
            new GatewayExecutionContext("document.get_projection", requiresTransaction: false),
            () =>
            {
                var caller = Ambient.RequireCurrent();
                var cleanDocId = string.IsNullOrWhiteSpace(documentId) ? string.Empty : documentId.Trim();
                var cardNodeId = BuildCardNodeId(cleanDocId);

                var docKey = AetherTransactionalStore.TenantScopedKey(caller.TenantId, cleanDocId);
                var doc = Store.Documents.Find(docKey);

                _access.AuthorizeNode(new AccessProbeRequest(
                    TargetNodeId: cardNodeId,
                    RequiredPermissions: PermissionFlags.Read,
                    ExpectedParentNodeId: expectedFolderNodeId,
                    SchemaMnemonicContext: doc?.SchemaMnemonic));

                if (doc is null)
                {
                    throw DomainException.NotFound("Document", cleanDocId);
                }

                var cacheKey = $"doc-projection:{doc.DocumentId}";
                var cached = Cache.TryGet<DocumentProjectionDto>(caller.TenantId, cacheKey);
                if (cached.Found && cached.Value is not null)
                {
                    return cached.Value;
                }

                var compiled = _schemas.GetRequiredCompiledSchema(doc.SchemaMnemonic);
                var wf = string.IsNullOrWhiteSpace(doc.ActiveWorkflowInstanceId)
                    ? null
                    : Store.Workflows.Find(AetherTransactionalStore.TenantScopedKey(caller.TenantId, doc.ActiveWorkflowInstanceId));

                var built = BuildProjectionDto(doc, wf, compiled);
                CacheProjectionDto(caller.TenantId, built);
                return built;
            });

    public EffectivePermissionDecision CheckNodeAccess(
        string nodeId,
        PermissionFlags requiredPermissions,
        string? expectedParentNodeId = null,
        string? onBehalfOfPrincipalId = null) =>
        _pipeline.Execute(
            new GatewayExecutionContext("access.check_node", requiresTransaction: false),
            () => _access.AuthorizeNode(new AccessProbeRequest(
                TargetNodeId: nodeId,
                RequiredPermissions: requiredPermissions,
                ExpectedParentNodeId: expectedParentNodeId,
                OnBehalfOfPrincipalId: onBehalfOfPrincipalId)));

    public EffectivePermissionDecision CheckPathAccess(string slashPath, PermissionFlags requiredPermissions) =>
        _pipeline.Execute(
            new GatewayExecutionContext("access.check_path", requiresTransaction: false),
            () => _access.AuthorizeByPath(slashPath, requiredPermissions));

    public DispatchBatchSummary DispatchOutbox(int maxMessages = 100) =>
        _outboxDispatcher.DispatchDueMessages(maxMessages);

    public IReadOnlyList<DeadLetterItem> ListDeadLetters(string? consumerName = null) =>
        _pipeline.Execute(
            new GatewayExecutionContext("outbox.list_dlq", requiresTransaction: false),
            () => _deadLetters.ListDeadLetters(consumerName));

    public DeadLetterItem RequeueDeadLetter(string deadLetterId) =>
        _pipeline.Execute(
            new GatewayExecutionContext("outbox.requeue_dlq", requiresTransaction: true),
            () => _deadLetters.RequeueDeadLetter(deadLetterId));

    public PageSlice<AuditLedgerEntry> QueryAuditLedger(AuditQueryFilter filter, PageRequest? page = null) =>
        _pipeline.Execute(
            new GatewayExecutionContext("audit.query", requiresTransaction: false),
            () => _auditQuery.QueryEntries(filter, page));

    public AuditChainVerificationResult VerifyTenantAuditChain(bool throwOnCorruption = true) =>
        _pipeline.Execute(
            new GatewayExecutionContext("audit.verify_chain", requiresTransaction: false),
            () =>
            {
                var caller = Ambient.RequireCurrent();
                return _auditLedger.VerifyChain(caller.TenantId, throwOnCorruption);
            });

    public PlatformDiagnosticsDto GetDiagnostics()
    {
        var current = Ambient.Current;
        var auditResult = current is not null
            ? _auditLedger.VerifyChain(current.TenantId, throwOnCorruption: false)
            : null;

        return new PlatformDiagnosticsDto(
            CacheTelemetry: Cache.GetTelemetry(),
            TotalDocuments: Store.Documents.SnapshotAll().Count,
            PendingOutboxMessages: Store.OutboxMessages.SnapshotAll(static m =>
                m.OverallStatus is OutboxDeliveryStatus.Pending or OutboxDeliveryStatus.RetryScheduled).Count,
            DeadLetterCount: Store.DeadLetters.SnapshotAll().Count,
            TenantAuditIntegrity: auditResult);
    }

    public static string BuildCardNodeId(string documentId) => $"card:{documentId}";

    private void CacheProjectionDto(string tenantId, DocumentProjectionDto dto)
    {
        var tags = new[]
        {
            MnemonicNormalizer.FormatCacheTag("projection-doc", dto.DocumentId),
            MnemonicNormalizer.FormatCacheTag("projection-mnemonic", dto.SchemaMnemonic),
            MnemonicNormalizer.FormatCacheTag("acl-node", dto.CardNodeId),
        };
        Cache.Set(tenantId, $"doc-projection:{dto.DocumentId}", dto, CacheWritePolicy.Default(tags));
    }

    private static DocumentProjectionDto BuildProjectionDto(
        DocumentCardRecord doc,
        WorkflowInstanceRecord? wf,
        ICompiledSchema compiledSchema)
    {
        var redactedFields = compiledSchema.Specification.Fields
            .Where(static f => f.IsRedactedInAudit)
            .Select(static f => f.FieldName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var formattedAttrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in doc.Attributes.Entries)
        {
            formattedAttrs[kvp.Key] = redactedFields.Contains(kvp.Key)
                ? RedactedText
                : kvp.Value.ToCanonicalString();
        }

        var votes = wf?.Stages
            .SelectMany(static s => s.Votes)
            .Select(static v => new ApprovalVoteSummaryDto(
                v.StageCode,
                v.PrincipalActorId,
                v.ExecutedByActorId,
                v.SubstitutionRuleId,
                v.Outcome,
                v.Comment,
                v.RecordedAtUtc))
            .ToArray()
            ?? Array.Empty<ApprovalVoteSummaryDto>();

        var activeStage = wf is not null && !wf.IsFinished && wf.CurrentStageIndex >= 0 && wf.CurrentStageIndex < wf.Stages.Count
            ? wf.Stages[wf.CurrentStageIndex].StageCode
            : null;

        return new DocumentProjectionDto(
            DocumentId: doc.DocumentId,
            TenantId: doc.TenantId,
            FolderNodeId: doc.FolderNodeId,
            CardNodeId: doc.CardNodeId,
            SchemaMnemonic: doc.SchemaMnemonic,
            SchemaDisplayName: compiledSchema.Specification.DisplayName,
            DocumentSchemaVersion: doc.SchemaVersion,
            ActiveRegistrySchemaVersion: compiledSchema.Version,
            Title: doc.Title,
            State: doc.State,
            ApprovalAmount: compiledSchema.ExtractApprovalAmount(doc.Attributes),
            CreatedByActorId: doc.CreatedByActorId,
            LastModifiedByActorId: doc.LastModifiedByActorId,
            LastDelegatedFromActorId: doc.LastDelegatedFromActorId,
            ActiveStageCode: activeStage,
            Attributes: formattedAttrs,
            Votes: votes,
            RowVersion: doc.RowVersion,
            UpdatedAtUtc: doc.UpdatedAtUtc);
    }
}
