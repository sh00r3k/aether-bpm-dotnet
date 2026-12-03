using Aether.Abstractions;
using Aether.Ambient;
using Aether.Messaging.Abstractions;
using Aether.Persistence;

namespace Aether.Workflow.Approval;

public sealed record StageEvaluationOutcome(
    StageStateRecord UpdatedStage,
    bool StageCompleted,
    bool StageRejected);

public sealed class QuorumAndSlaTracker
{
    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;
    private readonly IWorkflowBlueprintRegistry _blueprints;
    private readonly IOutboxPublisher _outbox;
    private readonly ISystemClock _clock;

    public QuorumAndSlaTracker(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        IWorkflowBlueprintRegistry blueprints,
        IOutboxPublisher outbox,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _blueprints = blueprints ?? throw new ArgumentNullException(nameof(blueprints));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public StageEvaluationOutcome ApplyVote(
        StageStateRecord stage,
        ApprovalStageBlueprint stageBlueprint,
        ResolvedApproverAuthority authority,
        VoteOutcome outcome,
        string comment)
    {
        if (stage.Votes.Any(v => string.Equals(v.PrincipalActorId, authority.ActingPrincipalId, StringComparison.Ordinal)))
        {
            throw DomainException.DuplicateVote(stage.StageCode, authority.ActingPrincipalId);
        }

        var newVote = new StageVoteRecord(
            StageCode: stage.StageCode,
            PrincipalActorId: authority.ActingPrincipalId,
            ExecutedByActorId: authority.ExecutedByActorId,
            SubstitutionRuleId: authority.ActiveSubstitution?.RuleId,
            Outcome: outcome,
            Comment: string.IsNullOrWhiteSpace(comment) ? string.Empty : comment.Trim(),
            RecordedAtUtc: _clock.UtcNow);

        var updatedVotes = stage.Votes.Append(newVote).ToArray();
        var approveCount = updatedVotes.Count(static v => v.Outcome == VoteOutcome.Approve);
        var rejectCount = updatedVotes.Count(static v => v.Outcome == VoteOutcome.Reject);

        bool completed = false;
        bool rejected = false;

        switch (stage.Kind)
        {
            case ApprovalStageKind.SequentialSingle:
                if (outcome == VoteOutcome.Approve) completed = true;
                else rejected = true;
                break;

            case ApprovalStageKind.UnanimousPanel:
                if (rejectCount > 0)
                {
                    rejected = true;
                }
                else
                {
                    var required = Math.Max(stage.QuorumCount, stage.CandidateActorIds.Count);
                    if (approveCount >= Math.Max(1, required))
                    {
                        completed = true;
                    }
                }
                break;

            case ApprovalStageKind.ParallelQuorum:
                if (outcome == VoteOutcome.Reject && stageBlueprint.RejectImmediatelyOnAnyDeny)
                {
                    rejected = true;
                }
                else if (approveCount >= stage.QuorumCount)
                {
                    completed = true;
                }
                else if (stage.CandidateRoleMnemonics.Count == 0 && stage.CandidateActorIds.Count > 0)
                {
                    var remainingPossible = stage.CandidateActorIds.Count - updatedVotes.Length;
                    if (approveCount + remainingPossible < stage.QuorumCount)
                    {
                        rejected = true;
                    }
                }
                break;
        }

        var updatedStage = stage with
        {
            IsCompleted = completed,
            IsRejected = rejected,
            Votes = updatedVotes,
        };

        return new StageEvaluationOutcome(updatedStage, completed, rejected);
    }

    public int EscalateOverdueStages()
    {
        var caller = _ambient.RequireCurrent();
        var now = _clock.UtcNow;
        var activeWorkflows = _store.Workflows.SnapshotAll(wf =>
            string.Equals(wf.TenantId, caller.TenantId, StringComparison.OrdinalIgnoreCase)
            && !wf.IsFinished);

        var escalatedCount = 0;
        foreach (var wf in activeWorkflows)
        {
            if (wf.CurrentStageIndex < 0 || wf.CurrentStageIndex >= wf.Stages.Count)
            {
                continue;
            }

            var activeStage = wf.Stages[wf.CurrentStageIndex];
            if (activeStage.IsCompleted
                || activeStage.IsRejected
                || activeStage.IsEscalated
                || !activeStage.DeadlineAtUtc.HasValue
                || now < activeStage.DeadlineAtUtc.Value
                || string.IsNullOrWhiteSpace(activeStage.EscalationActorId))
            {
                continue;
            }

            var bp = _blueprints.FindForSchema(caller.TenantId, wf.SchemaMnemonic);
            var stageBp = bp?.Stages.FirstOrDefault(s =>
                string.Equals(s.StageCode, activeStage.StageCode, StringComparison.Ordinal));
            var extension = stageBp?.SlaTimeout ?? TimeSpan.FromHours(4);
            var newDeadline = now.Add(extension);

            var updatedActors = activeStage.CandidateActorIds
                .Append(activeStage.EscalationActorId!)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var escalatedStage = activeStage with
            {
                CandidateActorIds = updatedActors,
                IsEscalated = true,
                DeadlineAtUtc = newDeadline,
            };

            var stagesCopy = wf.Stages.ToArray();
            stagesCopy[wf.CurrentStageIndex] = escalatedStage;

            var updatedWf = wf with
            {
                Stages = stagesCopy,
                RowVersion = wf.RowVersion + 1L,
                UpdatedAtUtc = now,
            };

            _store.Workflows.Upsert(AetherTransactionalStore.TenantScopedKey(caller.TenantId, updatedWf.WorkflowInstanceId), updatedWf);
            _outbox.Enqueue(
                IntegrationEventTypes.WorkflowEscalated,
                wf.DocumentId,
                wf.SchemaMnemonic,
                new WorkflowEscalatedIntegrationEvent(
                    DocumentId: wf.DocumentId,
                    TenantId: caller.TenantId,
                    SchemaMnemonic: wf.SchemaMnemonic,
                    WorkflowInstanceId: wf.WorkflowInstanceId,
                    StageCode: activeStage.StageCode,
                    EscalatedToActorId: activeStage.EscalationActorId!,
                    NewDeadlineAtUtc: newDeadline));

            escalatedCount++;
        }

        return escalatedCount;
    }
}
