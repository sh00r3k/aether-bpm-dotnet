using Aether.Abstractions;
using Aether.Audit.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Audit.Interceptors;

public sealed class GovernanceAuditRecorder
{
    private readonly IAuditLedgerStore _ledger;

    public GovernanceAuditRecorder(IAuditLedgerStore ledger)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
    }

    public AuditLedgerEntry RecordSchemaUpsert(string mnemonic, int oldVersion, int newVersion, long newRowVersion)
    {
        var changes = new[]
        {
            new FieldChangeRecord(
                "schema.version",
                oldVersion == 0 ? null : oldVersion.ToString(),
                newVersion.ToString(),
                false),
        };

        return _ledger.AppendTransactional(new AuditWriteRequest(
            Category: AuditCategory.SchemaGovernance,
            ActionName: "schema.upserted",
            AggregateId: $"schema:{mnemonic}",
            ResourceMnemonic: mnemonic,
            OldRowVersion: Math.Max(0, newRowVersion - 1),
            NewRowVersion: newRowVersion,
            Changes: changes));
    }

    public AuditLedgerEntry RecordAccessGovernance(
        string actionName,
        string nodeId,
        string resourceMnemonic,
        long oldRowVersion,
        long newRowVersion,
        string summaryDetail)
    {
        var changes = new[]
        {
            new FieldChangeRecord("acl.summary", null, summaryDetail, false),
        };

        return _ledger.AppendTransactional(new AuditWriteRequest(
            Category: AuditCategory.AccessControl,
            ActionName: actionName,
            AggregateId: nodeId,
            ResourceMnemonic: resourceMnemonic,
            OldRowVersion: oldRowVersion,
            NewRowVersion: newRowVersion,
            Changes: changes));
    }

    public AuditLedgerEntry RecordSubstitutionChange(
        string actionName,
        string ruleId,
        string principalActorId,
        string deputyActorId,
        long oldRowVersion,
        long newRowVersion)
    {
        var changes = new[]
        {
            new FieldChangeRecord("delegation.principal", null, principalActorId, false),
            new FieldChangeRecord("delegation.deputy", null, deputyActorId, false),
        };

        return _ledger.AppendTransactional(new AuditWriteRequest(
            Category: AuditCategory.Delegation,
            ActionName: actionName,
            AggregateId: ruleId,
            ResourceMnemonic: "system.substitution",
            OldRowVersion: oldRowVersion,
            NewRowVersion: newRowVersion,
            Changes: changes));
    }

    public AuditLedgerEntry RecordWorkflowVote(
        string documentId,
        string schemaMnemonic,
        string stageCode,
        VoteOutcome outcome,
        string actingPrincipalId,
        long docRowVersion)
    {
        var changes = new[]
        {
            new FieldChangeRecord($"workflow.{stageCode}.outcome", null, outcome.ToString(), false),
            new FieldChangeRecord($"workflow.{stageCode}.principal", null, actingPrincipalId, false),
        };

        return _ledger.AppendTransactional(new AuditWriteRequest(
            Category: AuditCategory.WorkflowDecision,
            ActionName: "workflow.vote_recorded",
            AggregateId: documentId,
            ResourceMnemonic: schemaMnemonic,
            OldRowVersion: Math.Max(0, docRowVersion - 1),
            NewRowVersion: docRowVersion,
            Changes: changes));
    }
}
