using Aether.Abstractions;

namespace Aether.Persistence;

public sealed class SnapshotTable<TKey, TValue> : ITransactionResource
    where TKey : notnull
    where TValue : class, IDeepCloneable<TValue>
{
    private readonly object _commitGate = new();
    private readonly IEqualityComparer<TKey> _comparer;
    private readonly Dictionary<TKey, TValue> _committed;
    private readonly AsyncLocal<OverlayState?> _activeOverlay = new();

    public string ResourceName { get; }

    public SnapshotTable(string resourceName, IEqualityComparer<TKey>? comparer = null)
    {
        ResourceName = resourceName ?? throw new ArgumentNullException(nameof(resourceName));
        _comparer = comparer ?? EqualityComparer<TKey>.Default;
        _committed = new Dictionary<TKey, TValue>(_comparer);
    }

    public bool HasActiveChanges
    {
        get
        {
            var ov = _activeOverlay.Value;
            return ov is not null && (ov.StagedUpserts.Count > 0 || ov.StagedDeletes.Count > 0);
        }
    }

    public bool HasKeyStaged(TKey key)
    {
        var ov = _activeOverlay.Value;
        return ov is not null && (ov.StagedUpserts.ContainsKey(key) || ov.StagedDeletes.Contains(key));
    }

    public void BeginTransactionOverlay()
    {
        if (_activeOverlay.Value is null)
        {
            _activeOverlay.Value = new OverlayState(_comparer);
        }
    }

    public void ClearTransactionOverlay()
    {
        _activeOverlay.Value = null;
    }

    public TValue? Find(TKey key)
    {
        var ov = _activeOverlay.Value;
        if (ov is not null)
        {
            if (ov.StagedDeletes.Contains(key))
            {
                return null;
            }

            if (ov.StagedUpserts.TryGetValue(key, out var staged))
            {
                return staged.DeepClone();
            }
        }

        lock (_commitGate)
        {
            return _committed.TryGetValue(key, out var committedVal)
                ? committedVal.DeepClone()
                : null;
        }
    }

    public IReadOnlyList<TValue> SnapshotAll(Func<TValue, bool>? predicate = null)
    {
        var ov = _activeOverlay.Value;
        Dictionary<TKey, TValue> merged;

        lock (_commitGate)
        {
            merged = new Dictionary<TKey, TValue>(_committed.Count, _comparer);
            foreach (var kvp in _committed)
            {
                merged[kvp.Key] = kvp.Value;
            }
        }

        if (ov is not null)
        {
            foreach (var deleted in ov.StagedDeletes)
            {
                merged.Remove(deleted);
            }

            foreach (var kvp in ov.StagedUpserts)
            {
                merged[kvp.Key] = kvp.Value;
            }
        }

        var output = new List<TValue>(merged.Count);
        foreach (var item in merged.Values)
        {
            if (predicate is null || predicate(item))
            {
                output.Add(item.DeepClone());
            }
        }

        return output;
    }

    public void Upsert(TKey key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var cloned = value.DeepClone();
        var ov = _activeOverlay.Value;
        if (ov is not null)
        {
            ov.StagedDeletes.Remove(key);
            ov.StagedUpserts[key] = cloned;
            return;
        }

        lock (_commitGate)
        {
            _committed[key] = cloned;
        }
    }

    public bool Remove(TKey key)
    {
        var ov = _activeOverlay.Value;
        if (ov is not null)
        {
            var existed = Find(key) is not null;
            ov.StagedUpserts.Remove(key);
            ov.StagedDeletes.Add(key);
            return existed;
        }

        lock (_commitGate)
        {
            return _committed.Remove(key);
        }
    }

    public object CaptureSavepoint()
    {
        BeginTransactionOverlay();
        return _activeOverlay.Value!.CloneSavepoint(_comparer);
    }

    public void RestoreSavepoint(object savepoint)
    {
        if (savepoint is OverlayState restored)
        {
            _activeOverlay.Value = restored.CloneSavepoint(_comparer);
        }
        else
        {
            _activeOverlay.Value = null;
        }
    }

    public void CommitChanges()
    {
        var ov = _activeOverlay.Value;
        if (ov is null)
        {
            return;
        }

        lock (_commitGate)
        {
            foreach (var del in ov.StagedDeletes)
            {
                _committed.Remove(del);
            }

            foreach (var kvp in ov.StagedUpserts)
            {
                _committed[kvp.Key] = kvp.Value.DeepClone();
            }
        }

        _activeOverlay.Value = null;
    }

    private sealed class OverlayState
    {
        public Dictionary<TKey, TValue> StagedUpserts { get; }
        public HashSet<TKey> StagedDeletes { get; }

        public OverlayState(IEqualityComparer<TKey> comparer)
        {
            StagedUpserts = new Dictionary<TKey, TValue>(comparer);
            StagedDeletes = new HashSet<TKey>(comparer);
        }

        public OverlayState CloneSavepoint(IEqualityComparer<TKey> comparer)
        {
            var copy = new OverlayState(comparer);
            foreach (var kvp in StagedUpserts)
            {
                copy.StagedUpserts[kvp.Key] = kvp.Value.DeepClone();
            }

            foreach (var d in StagedDeletes)
            {
                copy.StagedDeletes.Add(d);
            }

            return copy;
        }
    }
}
