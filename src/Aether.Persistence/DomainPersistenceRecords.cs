using Aether.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Persistence;

public sealed record DocumentCardRecord(
    string DocumentId,
    string TenantId,
    string FolderNodeId,
    string CardNodeId,
    string SchemaMnemonic,
    int SchemaVersion,
    string Title,
    DocumentLifecycleState State,
    string CreatedByActorId,
    string LastModifiedByActorId,
    string? LastDelegatedFromActorId,
    DynamicAttributeMap Attributes,
    string? ActiveWorkflowInstanceId,
    long RowVersion,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc) : IEntity<string>, ITenantOwned, IVersionedRecord, IDeepCloneable<DocumentCardRecord>
{
    public string Id => DocumentId;

    public DocumentCardRecord DeepClone() => new(
        DocumentId,
        TenantId,
        FolderNodeId,
        CardNodeId,
        SchemaMnemonic,
        SchemaVersion,
        Title,
        State,
        CreatedByActorId,
        LastModifiedByActorId,
        LastDelegatedFromActorId,
        Attributes.DeepClone(),
        ActiveWorkflowInstanceId,
        RowVersion,
        CreatedAtUtc,
        UpdatedAtUtc);
}

public sealed record StageVoteRecord(
    string StageCode,
    string PrincipalActorId,
    string ExecutedByActorId,
    string? SubstitutionRuleId,
    VoteOutcome Outcome,
    string Comment,
    DateTimeOffset RecordedAtUtc) : IDeepCloneable<StageVoteRecord>
{
    public StageVoteRecord DeepClone() => this;
}

public sealed record StageStateRecord(
    int StageIndex,
    string StageCode,
    ApprovalStageKind Kind,
    IReadOnlyList<string> CandidateActorIds,
    IReadOnlyList<string> CandidateRoleMnemonics,
    int QuorumCount,
    bool IsSkipped,
    bool IsCompleted,
    bool IsRejected,
    bool IsEscalated,
    DateTimeOffset? ActivatedAtUtc,
    DateTimeOffset? DeadlineAtUtc,
    string? EscalationActorId,
    IReadOnlyList<StageVoteRecord> Votes) : IDeepCloneable<StageStateRecord>
{
    public StageStateRecord DeepClone() => new(
        StageIndex,
        StageCode,
        Kind,
        CandidateActorIds.ToArray(),
        CandidateRoleMnemonics.ToArray(),
        QuorumCount,
        IsSkipped,
        IsCompleted,
        IsRejected,
        IsEscalated,
        ActivatedAtUtc,
        DeadlineAtUtc,
        EscalationActorId,
        Votes.Select(static v => v.DeepClone()).ToArray());
}

public sealed record WorkflowInstanceRecord(
    string WorkflowInstanceId,
    string TenantId,
    string DocumentId,
    string BlueprintCode,
    string SchemaMnemonic,
    int CurrentStageIndex,
    bool IsFinished,
    bool IsApproved,
    IReadOnlyList<StageStateRecord> Stages,
    long RowVersion,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset UpdatedAtUtc) : IEntity<string>, ITenantOwned, IVersionedRecord, IDeepCloneable<WorkflowInstanceRecord>
{
    public string Id => WorkflowInstanceId;

    public WorkflowInstanceRecord DeepClone() => new(
        WorkflowInstanceId,
        TenantId,
        DocumentId,
        BlueprintCode,
        SchemaMnemonic,
        CurrentStageIndex,
        IsFinished,
        IsApproved,
        Stages.Select(static s => s.DeepClone()).ToArray(),
        RowVersion,
        StartedAtUtc,
        UpdatedAtUtc);
}

public sealed record DocumentProjectionRecord(
    string DocumentId,
    string TenantId,
    string FolderNodeId,
    string CardNodeId,
    string SchemaMnemonic,
    int SchemaVersion,
    string Title,
    DocumentLifecycleState State,
    string LastModifiedByActorId,
    string? LastDelegatedFromActorId,
    string? ActiveStageCode,
    int TotalVotesRecorded,
    IReadOnlyDictionary<string, string> CanonicalAttributes,
    long DocumentRowVersion,
    DateTimeOffset ProjectedAtUtc) : IEntity<string>, ITenantOwned, IDeepCloneable<DocumentProjectionRecord>
{
    public string Id => DocumentId;

    public DocumentProjectionRecord DeepClone() => new(
        DocumentId,
        TenantId,
        FolderNodeId,
        CardNodeId,
        SchemaMnemonic,
        SchemaVersion,
        Title,
        State,
        LastModifiedByActorId,
        LastDelegatedFromActorId,
        ActiveStageCode,
        TotalVotesRecorded,
        new Dictionary<string, string>(CanonicalAttributes, StringComparer.OrdinalIgnoreCase),
        DocumentRowVersion,
        ProjectedAtUtc);
}
