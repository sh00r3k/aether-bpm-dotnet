using Aether.Abstractions;
using Aether.Persistence;

namespace Aether.Audit.Interceptors;

public sealed record TrackedDocumentMutation(
    AuditCategory Category,
    string ActionName,
    DocumentCardRecord? BeforeState,
    DocumentCardRecord AfterState);

public sealed class EntityMutationTracker
{
    private readonly AsyncLocal<List<TrackedDocumentMutation>?> _staged = new();

    public void BeginTrackingScope()
    {
        _staged.Value = new List<TrackedDocumentMutation>();
    }

    public void RecordMutation(
        AuditCategory category,
        string actionName,
        DocumentCardRecord? beforeState,
        DocumentCardRecord afterState)
    {
        var list = _staged.Value;
        if (list is null)
        {
            list = new List<TrackedDocumentMutation>();
            _staged.Value = list;
        }

        list.Add(new TrackedDocumentMutation(
            category,
            actionName,
            beforeState?.DeepClone(),
            afterState.DeepClone()));
    }

    public IReadOnlyList<TrackedDocumentMutation> DrainTrackedMutations()
    {
        var list = _staged.Value;
        if (list is null || list.Count == 0)
        {
            return Array.Empty<TrackedDocumentMutation>();
        }

        var copy = list.ToArray();
        list.Clear();
        return copy;
    }

    public void Clear()
    {
        _staged.Value?.Clear();
        _staged.Value = null;
    }
}
