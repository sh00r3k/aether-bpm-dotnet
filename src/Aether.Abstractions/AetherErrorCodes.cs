using System.Collections.Frozen;

namespace Aether.Abstractions;

public static class AetherErrorCodes
{
    public const string UnauthenticatedCaller = "unauthenticated_caller_error";
    public const string InvalidScopeToken = "invalid_scope_token_error";
    public const string TenantIsolation = "tenant_isolation_error";
    public const string PermissionDenied = "permission_denied_error";
    public const string ResourceNotFound = "resource_not_found_error";
    public const string InvalidHierarchy = "invalid_hierarchy_error";
    public const string SchemaValidation = "schema_validation_error";
    public const string ConcurrencyConflict = "concurrency_conflict_error";
    public const string WorkflowGuardRejected = "workflow_guard_rejected_error";
    public const string UnauthorizedApprover = "unauthorized_approver_error";
    public const string DuplicateApprovalVote = "duplicate_approval_vote_error";
    public const string InvalidSubstitution = "invalid_substitution_error";
    public const string AuditChainCorrupted = "audit_chain_corrupted_error";
    public const string TransientDownstream = "transient_downstream_error";
    public const string PermanentDownstream = "permanent_downstream_error";

    private static readonly FrozenSet<string> KnownCodes = new[]
    {
        UnauthenticatedCaller,
        InvalidScopeToken,
        TenantIsolation,
        PermissionDenied,
        ResourceNotFound,
        InvalidHierarchy,
        SchemaValidation,
        ConcurrencyConflict,
        WorkflowGuardRejected,
        UnauthorizedApprover,
        DuplicateApprovalVote,
        InvalidSubstitution,
        AuditChainCorrupted,
        TransientDownstream,
        PermanentDownstream,
    }.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlySet<string> All => KnownCodes;

    public static bool IsRetryableOutboxFailure(string? errorCode) =>
        string.Equals(errorCode, TransientDownstream, StringComparison.Ordinal);

    public static bool IsPermanentOutboxFailure(string? errorCode) =>
        !IsRetryableOutboxFailure(errorCode);

    public static bool IsSecurityViolation(string? errorCode) =>
        errorCode is UnauthenticatedCaller
            or InvalidScopeToken
            or TenantIsolation
            or PermissionDenied
            or UnauthorizedApprover;
}

public sealed class DomainException : Exception
{
    public string ErrorCode { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }

    public DomainException(
        string errorCode,
        string message,
        IReadOnlyDictionary<string, string>? metadata = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
        {
            throw new ArgumentException("Error code must not be empty.", nameof(errorCode));
        }

        ErrorCode = errorCode.Trim();
        Metadata = metadata is null
            ? FrozenDictionary<string, string>.Empty
            : new Dictionary<string, string>(metadata, StringComparer.Ordinal);
    }

    public static DomainException Unauthenticated(string message = "Active caller identity is required.") =>
        new(AetherErrorCodes.UnauthenticatedCaller, message);

    public static DomainException InvalidScopeToken(string message = "Scope token verification failed.") =>
        new(AetherErrorCodes.InvalidScopeToken, message);

    public static DomainException TenantIsolation(string expectedTenant, string actualTenant) =>
        new(
            AetherErrorCodes.TenantIsolation,
            $"Cross-tenant operation blocked between '{expectedTenant}' and '{actualTenant}'.",
            new Dictionary<string, string>
            {
                ["expectedTenant"] = expectedTenant,
                ["actualTenant"] = actualTenant,
            });

    public static DomainException PermissionDenied(string resourceId, string detail = "Caller lacks required permissions.") =>
        new(
            AetherErrorCodes.PermissionDenied,
            detail,
            new Dictionary<string, string> { ["resourceId"] = resourceId });

    public static DomainException NotFound(string resourceKind, string resourceId) =>
        new(
            AetherErrorCodes.ResourceNotFound,
            $"{resourceKind} '{resourceId}' was not found.",
            new Dictionary<string, string>
            {
                ["resourceKind"] = resourceKind,
                ["resourceId"] = resourceId,
            });

    public static DomainException InvalidHierarchy(string message) =>
        new(AetherErrorCodes.InvalidHierarchy, message);

    public static DomainException SchemaValidation(string message, IReadOnlyDictionary<string, string>? details = null) =>
        new(AetherErrorCodes.SchemaValidation, message, details);

    public static DomainException ConcurrencyConflict(string aggregateId, long expectedVersion, long actualVersion) =>
        new(
            AetherErrorCodes.ConcurrencyConflict,
            $"Optimistic concurrency conflict on '{aggregateId}': expected version {expectedVersion}, actual {actualVersion}.",
            new Dictionary<string, string>
            {
                ["aggregateId"] = aggregateId,
                ["expectedVersion"] = expectedVersion.ToString(),
                ["actualVersion"] = actualVersion.ToString(),
            });

    public static DomainException WorkflowGuardRejected(string message) =>
        new(AetherErrorCodes.WorkflowGuardRejected, message);

    public static DomainException UnauthorizedApprover(string stageCode, string actorId) =>
        new(
            AetherErrorCodes.UnauthorizedApprover,
            $"Actor '{actorId}' is not an eligible approver or active substitute for stage '{stageCode}'.",
            new Dictionary<string, string>
            {
                ["stageCode"] = stageCode,
                ["actorId"] = actorId,
            });

    public static DomainException DuplicateVote(string stageCode, string principalId) =>
        new(
            AetherErrorCodes.DuplicateApprovalVote,
            $"Principal '{principalId}' has already recorded a decision on stage '{stageCode}'.",
            new Dictionary<string, string>
            {
                ["stageCode"] = stageCode,
                ["principalId"] = principalId,
            });

    public static DomainException InvalidSubstitution(string message) =>
        new(AetherErrorCodes.InvalidSubstitution, message);

    public static DomainException AuditChainCorrupted(string tenantId, long sequenceNumber, string detail) =>
        new(
            AetherErrorCodes.AuditChainCorrupted,
            $"Audit ledger integrity check failed for tenant '{tenantId}' at sequence {sequenceNumber}: {detail}",
            new Dictionary<string, string>
            {
                ["tenantId"] = tenantId,
                ["sequenceNumber"] = sequenceNumber.ToString(),
            });

    public static DomainException TransientDownstream(string consumerName, string detail) =>
        new(
            AetherErrorCodes.TransientDownstream,
            $"Transient downstream failure in '{consumerName}': {detail}",
            new Dictionary<string, string> { ["consumerName"] = consumerName });

    public static DomainException PermanentDownstream(string consumerName, string detail) =>
        new(
            AetherErrorCodes.PermanentDownstream,
            $"Permanent downstream failure in '{consumerName}': {detail}",
            new Dictionary<string, string> { ["consumerName"] = consumerName });
}
