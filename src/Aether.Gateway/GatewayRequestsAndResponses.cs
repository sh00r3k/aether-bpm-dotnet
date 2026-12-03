using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Audit.Abstractions;
using Aether.Caching.Abstractions;
using Aether.Metadata.Abstractions;
using Aether.Messaging.Abstractions;
using Aether.Workflow.Approval;

namespace Aether.Gateway;

public sealed record CreateWorkspaceRequest(
    string NodeId,
    string Slug,
    string DisplayName,
    bool IsPublicRead = false,
    IReadOnlyList<AclGrantEntry>? InitialAcl = null) : ICommandRequest<HierarchyNode>
{
    public string OperationName => "hierarchy.create_workspace";
}

public sealed record CreateFolderRequest(
    string NodeId,
    string ParentNodeId,
    string Slug,
    string DisplayName,
    bool IsPublicRead = false,
    IReadOnlyList<AclGrantEntry>? InitialAcl = null) : ICommandRequest<HierarchyNode>
{
    public string OperationName => "hierarchy.create_folder";
}

public sealed record UpdateNodeAclRequest(
    string NodeId,
    bool IsPublicRead,
    IReadOnlyList<AclGrantEntry> AclEntries,
    long? ExpectedRowVersion = null) : ICommandRequest<HierarchyNode>
{
    public string OperationName => "hierarchy.update_acl";
}

public sealed record UpsertRoleRequest(
    string Mnemonic,
    string Description,
    IReadOnlyList<string> MemberActorIds) : ICommandRequest<RoleDefinitionRecord>
{
    public string OperationName => "access.upsert_role";
}

public sealed record GrantSubstitutionRequest(
    string RuleId,
    string PrincipalActorId,
    string DeputyActorId,
    DateTimeOffset ValidFromUtc,
    DateTimeOffset ValidUntilUtc,
    IReadOnlyList<string>? AllowedSchemaMnemonics,
    PermissionFlags DelegatedPermissions,
    decimal? MaxApprovalAmount = null,
    string Reason = "Planned absence") : ICommandRequest<SubstitutionRuleRecord>
{
    public string OperationName => "access.grant_substitution";
}

public sealed record RevokeSubstitutionRequest(
    string RuleId,
    string Reason = "Early return") : ICommandRequest<SubstitutionRuleRecord>
{
    public string OperationName => "access.revoke_substitution";
}

public sealed record UpsertSchemaRequest(
    string Mnemonic,
    string DisplayName,
    string? ApprovalAmountField,
    IReadOnlyList<AttributeFieldSpec> Fields,
    IReadOnlyList<CrossFieldConstraintSpec>? CrossFieldRules = null) : ICommandRequest<DocumentSchemaSpec>
{
    public string OperationName => "metadata.upsert_schema";
}

public sealed record RegisterWorkflowBlueprintRequest(
    string BlueprintCode,
    string SchemaMnemonic,
    IReadOnlyList<ApprovalStageBlueprint> Stages,
    ConditionGroupSpec? SubmissionGuard = null,
    ConditionGroupSpec? FinalApprovalGuard = null) : ICommandRequest<WorkflowBlueprint>
{
    public string OperationName => "workflow.register_blueprint";
}

public sealed record CreateDocumentRequest(
    string DocumentId,
    string FolderNodeId,
    string Slug,
    string SchemaMnemonic,
    string Title,
    DynamicAttributeMap Attributes) : ICommandRequest<DocumentProjectionDto>
{
    public string OperationName => "document.create";
}

public sealed record UpdateDocumentRequest(
    string DocumentId,
    string? NewTitle,
    DynamicAttributeMap UpdatedAttributes,
    long ExpectedRowVersion) : ICommandRequest<DocumentProjectionDto>
{
    public string OperationName => "document.update";
}

public sealed record SubmitDocumentRequest(
    string DocumentId,
    long? ExpectedRowVersion = null) : ICommandRequest<DocumentProjectionDto>
{
    public string OperationName => "document.submit";
}

public sealed record RecordApprovalDecisionRequest(
    string DocumentId,
    VoteOutcome Outcome,
    string Comment = "",
    string? OnBehalfOfPrincipalId = null,
    long? ExpectedRowVersion = null) : ICommandRequest<DocumentProjectionDto>
{
    public string OperationName => "workflow.record_decision";
}

public sealed record ApprovalVoteSummaryDto(
    string StageCode,
    string PrincipalActorId,
    string ExecutedByActorId,
    string? SubstitutionRuleId,
    VoteOutcome Outcome,
    string Comment,
    DateTimeOffset RecordedAtUtc);

public sealed record DocumentProjectionDto(
    string DocumentId,
    string TenantId,
    string FolderNodeId,
    string CardNodeId,
    string SchemaMnemonic,
    string SchemaDisplayName,
    int DocumentSchemaVersion,
    int ActiveRegistrySchemaVersion,
    string Title,
    DocumentLifecycleState State,
    decimal? ApprovalAmount,
    string CreatedByActorId,
    string LastModifiedByActorId,
    string? LastDelegatedFromActorId,
    string? ActiveStageCode,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<ApprovalVoteSummaryDto> Votes,
    long RowVersion,
    DateTimeOffset UpdatedAtUtc);

public sealed record PlatformDiagnosticsDto(
    CacheTelemetrySnapshot CacheTelemetry,
    int TotalDocuments,
    int PendingOutboxMessages,
    int DeadLetterCount,
    AuditChainVerificationResult? TenantAuditIntegrity);
