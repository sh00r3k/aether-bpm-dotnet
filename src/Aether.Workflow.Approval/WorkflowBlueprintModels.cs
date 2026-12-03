using Aether.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Workflow.Approval;

public sealed record ApprovalStageBlueprint(
    int StageIndex,
    string StageCode,
    ApprovalStageKind Kind,
    IReadOnlyList<string> CandidateActorIds,
    IReadOnlyList<string> CandidateRoleMnemonics,
    int QuorumCount = 1,
    TimeSpan? SlaTimeout = null,
    string? EscalationActorId = null,
    ConditionGroupSpec? ActivationCondition = null,
    ConditionGroupSpec? CompletionGuardCondition = null,
    bool RejectImmediatelyOnAnyDeny = false) : IDeepCloneable<ApprovalStageBlueprint>
{
    public ApprovalStageBlueprint DeepClone() => new(
        StageIndex,
        StageCode,
        Kind,
        CandidateActorIds.ToArray(),
        CandidateRoleMnemonics.ToArray(),
        QuorumCount,
        SlaTimeout,
        EscalationActorId,
        ActivationCondition?.DeepClone(),
        CompletionGuardCondition?.DeepClone(),
        RejectImmediatelyOnAnyDeny);
}

public sealed record WorkflowBlueprint(
    string TenantId,
    string BlueprintCode,
    string SchemaMnemonic,
    IReadOnlyList<ApprovalStageBlueprint> Stages,
    ConditionGroupSpec? SubmissionGuardCondition,
    ConditionGroupSpec? FinalApprovalGuardCondition,
    int Version,
    DateTimeOffset UpdatedAtUtc) : ITenantOwned, IMnemonicResource, IDeepCloneable<WorkflowBlueprint>
{
    public string Mnemonic => BlueprintCode;

    public WorkflowBlueprint DeepClone() => new(
        TenantId,
        BlueprintCode,
        SchemaMnemonic,
        Stages.Select(static s => s.DeepClone()).ToArray(),
        SubmissionGuardCondition?.DeepClone(),
        FinalApprovalGuardCondition?.DeepClone(),
        Version,
        UpdatedAtUtc);
}
