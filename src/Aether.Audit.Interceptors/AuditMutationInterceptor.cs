using Aether.Abstractions;
using Aether.Audit.Abstractions;
using Aether.Metadata.Abstractions;
using Aether.Persistence;

namespace Aether.Audit.Interceptors;

public interface IDocumentAuditInterceptor
{
    AuditLedgerEntry CaptureDocumentChange(
        AuditCategory category,
        string actionName,
        DocumentCardRecord? beforeState,
        DocumentCardRecord afterState);
}

public sealed class AuditMutationInterceptor : IDocumentAuditInterceptor
{
    private readonly IMetadataSchemaRegistry _schemas;
    private readonly IDynamicDiffEngine _diffEngine;
    private readonly IAuditLedgerStore _ledger;
    private readonly EntityMutationTracker _tracker;

    public AuditMutationInterceptor(
        IMetadataSchemaRegistry schemas,
        IDynamicDiffEngine diffEngine,
        IAuditLedgerStore ledger,
        EntityMutationTracker tracker)
    {
        _schemas = schemas ?? throw new ArgumentNullException(nameof(schemas));
        _diffEngine = diffEngine ?? throw new ArgumentNullException(nameof(diffEngine));
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
    }

    public AuditLedgerEntry CaptureDocumentChange(
        AuditCategory category,
        string actionName,
        DocumentCardRecord? beforeState,
        DocumentCardRecord afterState)
    {
        ArgumentNullException.ThrowIfNull(afterState);
        _tracker.RecordMutation(category, actionName, beforeState, afterState);

        var schema = _schemas.FindSchema(afterState.SchemaMnemonic);
        var diff = _diffEngine.ComputeDiff(
            aggregateId: afterState.DocumentId,
            schema: schema,
            beforeHeader: beforeState is null ? null : ToHeaderProjection(beforeState),
            beforeAttributes: beforeState?.Attributes,
            afterHeader: ToHeaderProjection(afterState),
            afterAttributes: afterState.Attributes);

        return _ledger.AppendTransactional(new AuditWriteRequest(
            Category: category,
            ActionName: actionName,
            AggregateId: afterState.DocumentId,
            ResourceMnemonic: afterState.SchemaMnemonic,
            OldRowVersion: beforeState?.RowVersion ?? 0L,
            NewRowVersion: afterState.RowVersion,
            Changes: diff.Changes));
    }

    private static DocumentHeaderSnapshot ToHeaderProjection(DocumentCardRecord doc) => new(
        doc.Title,
        doc.State,
        doc.FolderNodeId,
        doc.SchemaVersion,
        doc.ActiveWorkflowInstanceId);

    private sealed record DocumentHeaderSnapshot(
        string Title,
        DocumentLifecycleState State,
        string FolderNodeId,
        int SchemaVersion,
        string? ActiveWorkflowInstanceId);
}
