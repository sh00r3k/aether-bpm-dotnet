using System.Text.Json;
using System.Text.Json.Serialization;
using Aether.Abstractions;

namespace Aether.Messaging.Abstractions;

public static class IntegrationEventTypes
{
    public const string DocumentSubmitted = "aether.document.submitted.v1";
    public const string WorkflowVoteRecorded = "aether.workflow.vote_recorded.v1";
    public const string DocumentApproved = "aether.document.approved.v1";
    public const string DocumentRejected = "aether.document.rejected.v1";
    public const string WorkflowEscalated = "aether.workflow.escalated.v1";
}

public sealed record DocumentSubmittedIntegrationEvent(
    string DocumentId,
    string TenantId,
    string SchemaMnemonic,
    int SchemaVersion,
    string WorkflowInstanceId,
    string SubmittedByActorId,
    DateTimeOffset SubmittedAtUtc);

public sealed record WorkflowVoteRecordedIntegrationEvent(
    string DocumentId,
    string TenantId,
    string SchemaMnemonic,
    string WorkflowInstanceId,
    string StageCode,
    VoteOutcome Outcome,
    string PrincipalActorId,
    string ExecutedByActorId,
    string? SubstitutionRuleId,
    DateTimeOffset RecordedAtUtc);

public sealed record DocumentFinalizedIntegrationEvent(
    string DocumentId,
    string TenantId,
    string SchemaMnemonic,
    string WorkflowInstanceId,
    DocumentLifecycleState FinalState,
    string TriggeredByActorId,
    string? DelegatedFromActorId,
    long DocumentRowVersion,
    DateTimeOffset FinalizedAtUtc);

public sealed record WorkflowEscalatedIntegrationEvent(
    string DocumentId,
    string TenantId,
    string SchemaMnemonic,
    string WorkflowInstanceId,
    string StageCode,
    string EscalatedToActorId,
    DateTimeOffset NewDeadlineAtUtc);

public static class IntegrationEventJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T payload) =>
        JsonSerializer.Serialize(payload, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new InvalidOperationException($"Failed to deserialize integration event payload to {typeof(T).Name}.");
}
