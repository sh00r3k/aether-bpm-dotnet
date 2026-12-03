using Aether.Abstractions;
using Aether.Ambient;
using Aether.Metadata.Abstractions;
using Aether.Messaging.Abstractions;
using Aether.Persistence;

namespace Aether.Workflow.Approval;

public sealed record WorkflowTransitionResult(
    DocumentCardRecord UpdatedDocument,
    WorkflowInstanceRecord UpdatedWorkflow,
    ResolvedApproverAuthority Authority);

public sealed class ApprovalWorkflowCoordinator
{
    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;
    private readonly IMetadataSchemaRegistry _schemas;
    private readonly IMetadataConditionEvaluator _conditions;
    private readonly IWorkflowBlueprintRegistry _blueprints;
    private readonly StageAssigneeAndSubstitutionResolver _authorityResolver;
    private readonly QuorumAndSlaTracker _quorumTracker;
    private readonly IOutboxPublisher _outbox;
    private readonly ISystemClock _clock;

    public ApprovalWorkflowCoordinator(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        IMetadataSchemaRegistry schemas,
        IMetadataConditionEvaluator conditions,
        IWorkflowBlueprintRegistry blueprints,
        StageAssigneeAndSubstitutionResolver authorityResolver,
        QuorumAndSlaTracker quorumTracker,
        IOutboxPublisher outbox,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _schemas = schemas ?? throw new ArgumentNullException(nameof(schemas));
        _conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
        _blueprints = blueprints ?? throw new ArgumentNullException(nameof(blueprints));
        _authorityResolver = authorityResolver ?? throw new ArgumentNullException(nameof(authorityResolver));
        _quorumTracker = quorumTracker ?? throw new ArgumentNullException(nameof(quorumTracker));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public (DocumentCardRecord Document, WorkflowInstanceRecord Workflow) SubmitDocument(
        DocumentCardRecord document,
        long? expectedRowVersion,
        Action<DocumentCardRecord, DocumentCardRecord> onDocumentMutated)
    {
        var caller = _ambient.RequireCurrent();
        if (expectedRowVersion.HasValue && document.RowVersion != expectedRowVersion.Value)
        {
            throw DomainException.ConcurrencyConflict(document.DocumentId, expectedRowVersion.Value, document.RowVersion);
        }

        if (document.State != DocumentLifecycleState.Draft)
        {
            throw DomainException.WorkflowGuardRejected(
                $"Document '{document.DocumentId}' in state '{document.State}' cannot be submitted.");
        }

        var compiledSchema = _schemas.GetRequiredCompiledSchema(document.SchemaMnemonic);
        var validation = compiledSchema.Validate(document.Attributes);
        if (!validation.IsValid)
        {
            throw DomainException.SchemaValidation(validation.Violations[0].Message);
        }

        var blueprint = _blueprints.GetRequiredForSchema(caller.TenantId, document.SchemaMnemonic);
        if (!_conditions.Evaluate(blueprint.SubmissionGuardCondition, document.Attributes))
        {
            throw DomainException.WorkflowGuardRejected(
                $"Submission guard condition rejected document '{document.DocumentId}'.");
        }

        var now = _clock.UtcNow;
        var builtStages = new List<StageStateRecord>(blueprint.Stages.Count);
        int firstActiveIdx = -1;

        for (var i = 0; i < blueprint.Stages.Count; i++)
        {
            var stBp = blueprint.Stages[i];
            var active = _conditions.Evaluate(stBp.ActivationCondition, document.Attributes);
            var isFirstActive = active && firstActiveIdx < 0;
            if (isFirstActive)
            {
                firstActiveIdx = i;
            }

            builtStages.Add(new StageStateRecord(
                StageIndex: i,
                StageCode: stBp.StageCode,
                Kind: stBp.Kind,
                CandidateActorIds: stBp.CandidateActorIds,
                CandidateRoleMnemonics: stBp.CandidateRoleMnemonics,
                QuorumCount: stBp.QuorumCount,
                IsSkipped: !active,
                IsCompleted: false,
                IsRejected: false,
                IsEscalated: false,
                ActivatedAtUtc: isFirstActive ? now : null,
                DeadlineAtUtc: isFirstActive && stBp.SlaTimeout.HasValue ? now.Add(stBp.SlaTimeout.Value) : null,
                EscalationActorId: stBp.EscalationActorId,
                Votes: Array.Empty<StageVoteRecord>()));
        }

        var wfId = $"wf-{Guid.NewGuid():N}";
        bool autoApproved = firstActiveIdx < 0;
        if (autoApproved && !_conditions.Evaluate(blueprint.FinalApprovalGuardCondition, document.Attributes))
        {
            throw DomainException.WorkflowGuardRejected(
                $"Final approval guard rejected auto-completing document '{document.DocumentId}'.");
        }

        var wfRecord = new WorkflowInstanceRecord(
            WorkflowInstanceId: wfId,
            TenantId: caller.TenantId,
            DocumentId: document.DocumentId,
            BlueprintCode: blueprint.BlueprintCode,
            SchemaMnemonic: document.SchemaMnemonic,
            CurrentStageIndex: autoApproved ? builtStages.Count : firstActiveIdx,
            IsFinished: autoApproved,
            IsApproved: autoApproved,
            Stages: builtStages,
            RowVersion: 1L,
            StartedAtUtc: now,
            UpdatedAtUtc: now);

        var updatedDoc = document with
        {
            State = autoApproved ? DocumentLifecycleState.Approved : DocumentLifecycleState.InReview,
            SchemaVersion = compiledSchema.Version,
            LastModifiedByActorId = caller.ActorId,
            LastDelegatedFromActorId = caller.DelegatedFromActorId,
            ActiveWorkflowInstanceId = wfId,
            RowVersion = document.RowVersion + 1L,
            UpdatedAtUtc = now,
        };

        _store.Workflows.Upsert(AetherTransactionalStore.TenantScopedKey(caller.TenantId, wfId), wfRecord);
        _store.Documents.Upsert(AetherTransactionalStore.TenantScopedKey(caller.TenantId, updatedDoc.DocumentId), updatedDoc);
        onDocumentMutated(document, updatedDoc);

        _outbox.Enqueue(
            IntegrationEventTypes.DocumentSubmitted,
            updatedDoc.DocumentId,
            updatedDoc.SchemaMnemonic,
            new DocumentSubmittedIntegrationEvent(
                updatedDoc.DocumentId,
                caller.TenantId,
                updatedDoc.SchemaMnemonic,
                updatedDoc.SchemaVersion,
                wfId,
                caller.ActorId,
                now));

        if (autoApproved)
        {
            _outbox.Enqueue(
                IntegrationEventTypes.DocumentApproved,
                updatedDoc.DocumentId,
                updatedDoc.SchemaMnemonic,
                new DocumentFinalizedIntegrationEvent(
                    updatedDoc.DocumentId,
                    caller.TenantId,
                    updatedDoc.SchemaMnemonic,
                    wfId,
                    DocumentLifecycleState.Approved,
                    caller.ActorId,
                    caller.DelegatedFromActorId,
                    updatedDoc.RowVersion,
                    now));
        }

        return (updatedDoc, wfRecord);
    }

    public WorkflowTransitionResult RecordDecision(
        DocumentCardRecord document,
        VoteOutcome outcome,
        string comment,
        string? onBehalfOfPrincipalId,
        long? expectedDocumentRowVersion,
        Action<DocumentCardRecord, DocumentCardRecord, ResolvedApproverAuthority, string> onVotedAudit)
    {
        var outerCaller = _ambient.RequireCurrent();
        if (document.State != DocumentLifecycleState.InReview || string.IsNullOrWhiteSpace(document.ActiveWorkflowInstanceId))
        {
            throw DomainException.WorkflowGuardRejected(
                $"Document '{document.DocumentId}' is in state '{document.State}' and has no active review stage.");
        }

        var wfKey = AetherTransactionalStore.TenantScopedKey(outerCaller.TenantId, document.ActiveWorkflowInstanceId);
        var wf = _store.Workflows.Find(wfKey)
            ?? throw DomainException.NotFound("WorkflowInstance", document.ActiveWorkflowInstanceId);

        if (wf.IsFinished || wf.CurrentStageIndex < 0 || wf.CurrentStageIndex >= wf.Stages.Count)
        {
            throw DomainException.WorkflowGuardRejected($"Workflow '{wf.WorkflowInstanceId}' has already finished.");
        }

        var compiledSchema = _schemas.GetRequiredCompiledSchema(document.SchemaMnemonic);
        var amount = compiledSchema.ExtractApprovalAmount(document.Attributes);
        var blueprint = _blueprints.GetRequiredForSchema(outerCaller.TenantId, document.SchemaMnemonic);
        var currentStage = wf.Stages[wf.CurrentStageIndex];
        var currentStageBp = blueprint.Stages[wf.CurrentStageIndex];

        var authority = _authorityResolver.ResolveAuthority(
            outerCaller,
            currentStage,
            document.SchemaMnemonic,
            amount,
            onBehalfOfPrincipalId);

        IDisposable? delegatedScope = authority.ActiveSubstitution is not null
            ? _ambient.BeginDelegatedScope(authority.ActingPrincipalId, authority.ActiveSubstitution.RuleId)
            : null;

        using (delegatedScope)
        {
            var effectiveCaller = _ambient.RequireCurrent();
            var now = _clock.UtcNow;

            var stageEval = _quorumTracker.ApplyVote(currentStage, currentStageBp, authority, outcome, comment);
            var mutableStages = wf.Stages.ToArray();
            mutableStages[wf.CurrentStageIndex] = stageEval.UpdatedStage;

            int nextStageIdx = wf.CurrentStageIndex;
            bool wfFinished = false;
            bool wfApproved = false;
            var nextDocState = document.State;

            if (stageEval.StageRejected)
            {
                wfFinished = true;
                wfApproved = false;
                nextDocState = DocumentLifecycleState.Rejected;
            }
            else if (stageEval.StageCompleted)
            {
                int probeIdx = wf.CurrentStageIndex + 1;
                while (probeIdx < mutableStages.Length && mutableStages[probeIdx].IsSkipped)
                {
                    probeIdx++;
                }

                if (probeIdx >= mutableStages.Length)
                {
                    wfFinished = true;
                    wfApproved = true;
                    nextStageIdx = mutableStages.Length;
                    nextDocState = DocumentLifecycleState.Approved;
                }
                else
                {
                    nextStageIdx = probeIdx;
                    var nextBp = blueprint.Stages[probeIdx];
                    mutableStages[probeIdx] = mutableStages[probeIdx] with
                    {
                        ActivatedAtUtc = now,
                        DeadlineAtUtc = nextBp.SlaTimeout.HasValue ? now.Add(nextBp.SlaTimeout.Value) : null,
                    };
                }
            }

            var updatedWf = wf with
            {
                CurrentStageIndex = nextStageIdx,
                IsFinished = wfFinished,
                IsApproved = wfApproved,
                Stages = mutableStages,
                RowVersion = wf.RowVersion + 1L,
                UpdatedAtUtc = now,
            };

            var updatedDoc = document with
            {
                State = nextDocState,
                LastModifiedByActorId = effectiveCaller.ActorId,
                LastDelegatedFromActorId = effectiveCaller.DelegatedFromActorId,
                RowVersion = document.RowVersion + 1L,
                UpdatedAtUtc = now,
            };

            _store.Workflows.Upsert(wfKey, updatedWf);
            _store.Documents.Upsert(AetherTransactionalStore.TenantScopedKey(effectiveCaller.TenantId, updatedDoc.DocumentId), updatedDoc);

            onVotedAudit(document, updatedDoc, authority, currentStage.StageCode);

            _outbox.Enqueue(
                IntegrationEventTypes.WorkflowVoteRecorded,
                updatedDoc.DocumentId,
                updatedDoc.SchemaMnemonic,
                new WorkflowVoteRecordedIntegrationEvent(
                    updatedDoc.DocumentId,
                    effectiveCaller.TenantId,
                    updatedDoc.SchemaMnemonic,
                    updatedWf.WorkflowInstanceId,
                    currentStage.StageCode,
                    outcome,
                    authority.ActingPrincipalId,
                    authority.ExecutedByActorId,
                    authority.ActiveSubstitution?.RuleId,
                    now));

            if (wfFinished)
            {
                var finalEventType = wfApproved
                    ? IntegrationEventTypes.DocumentApproved
                    : IntegrationEventTypes.DocumentRejected;

                _outbox.Enqueue(
                    finalEventType,
                    updatedDoc.DocumentId,
                    updatedDoc.SchemaMnemonic,
                    new DocumentFinalizedIntegrationEvent(
                        updatedDoc.DocumentId,
                        effectiveCaller.TenantId,
                        updatedDoc.SchemaMnemonic,
                        updatedWf.WorkflowInstanceId,
                        nextDocState,
                        effectiveCaller.ActorId,
                        effectiveCaller.DelegatedFromActorId,
                        updatedDoc.RowVersion,
                        now));
            }

            var activeUow = _store.UnitOfWork.Current;
            void VerifyCommitGuards()
            {
                if (expectedDocumentRowVersion.HasValue && document.RowVersion != expectedDocumentRowVersion.Value)
                {
                    throw DomainException.ConcurrencyConflict(
                        document.DocumentId,
                        expectedDocumentRowVersion.Value,
                        document.RowVersion);
                }

                if (stageEval.StageCompleted
                    && outcome == VoteOutcome.Approve
                    && !_conditions.Evaluate(currentStageBp.CompletionGuardCondition, updatedDoc.Attributes))
                {
                    throw DomainException.WorkflowGuardRejected(
                        $"Stage completion guard rejected stage '{currentStage.StageCode}' on '{document.DocumentId}'.");
                }

                if (wfFinished
                    && wfApproved
                    && !_conditions.Evaluate(blueprint.FinalApprovalGuardCondition, updatedDoc.Attributes))
                {
                    throw DomainException.WorkflowGuardRejected(
                        $"Final approval guard rejected document '{document.DocumentId}'.");
                }
            }

            if (activeUow is not null)
            {
                activeUow.RegisterPreCommitStep(VerifyCommitGuards);
            }
            else
            {
                VerifyCommitGuards();
            }

            return new WorkflowTransitionResult(updatedDoc, updatedWf, authority);
        }
    }
}
