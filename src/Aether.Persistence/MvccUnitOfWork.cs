using Aether.Abstractions;

namespace Aether.Persistence;

public interface IMvccUnitOfWorkManager
{
    IUnitOfWorkSession? Current { get; }
    IUnitOfWorkSession BeginOrJoin();
    IUnitOfWorkSession BeginRequiresNew();
}

public sealed class MvccUnitOfWorkManager : IMvccUnitOfWorkManager
{
    private readonly AsyncLocal<MvccSessionImpl?> _current = new();
    private readonly IReadOnlyList<ITransactionResource> _resources;

    public MvccUnitOfWorkManager(IEnumerable<ITransactionResource> resources)
    {
        _resources = resources?.ToArray() ?? throw new ArgumentNullException(nameof(resources));
    }

    public IUnitOfWorkSession? Current => _current.Value;

    public IUnitOfWorkSession BeginOrJoin()
    {
        var active = _current.Value;
        if (active is null)
        {
            var root = new MvccSessionImpl(this, parent: null, depth: 1, isolateFromParent: false);
            _current.Value = root;
            return root;
        }

        var nested = new MvccSessionImpl(this, parent: active, depth: active.NestingDepth + 1, isolateFromParent: false);
        _current.Value = nested;
        return nested;
    }

    public IUnitOfWorkSession BeginRequiresNew()
    {
        var suspended = _current.Value;
        var isolated = new MvccSessionImpl(this, parent: suspended, depth: 1, isolateFromParent: true);
        _current.Value = isolated;
        return isolated;
    }

    private sealed class MvccSessionImpl : IUnitOfWorkSession
    {
        private readonly MvccUnitOfWorkManager _manager;
        private readonly MvccSessionImpl? _parent;
        private readonly bool _isolateFromParent;
        private readonly Dictionary<string, object> _entrySavepoints = new(StringComparer.Ordinal);
        private readonly Dictionary<string, object>? _suspendedParentOverlay;
        private readonly List<Action> _preCommitSteps = new();
        private readonly List<IPostCommitHook> _postCommitHooks = new();
        private readonly List<IRollbackHook> _rollbackHooks = new();
        private bool _disposed;

        public Guid SessionId { get; } = Guid.NewGuid();
        public bool IsCompleted { get; private set; }
        public bool IsRolledBack { get; private set; }
        public int NestingDepth { get; }

        public MvccSessionImpl(
            MvccUnitOfWorkManager manager,
            MvccSessionImpl? parent,
            int depth,
            bool isolateFromParent)
        {
            _manager = manager;
            _parent = parent;
            NestingDepth = depth;
            _isolateFromParent = isolateFromParent;

            if (isolateFromParent && parent is not null)
            {
                _suspendedParentOverlay = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var res in _manager._resources)
                {
                    _suspendedParentOverlay[res.ResourceName] = res.CaptureSavepoint();
                    res.RestoreSavepoint(new object());
                }
            }

            foreach (var res in _manager._resources)
            {
                _entrySavepoints[res.ResourceName] = res.CaptureSavepoint();
            }
        }

        public void RegisterPreCommitStep(Action preCommitAction)
        {
            EnsureActive();
            _preCommitSteps.Add(preCommitAction ?? throw new ArgumentNullException(nameof(preCommitAction)));
        }

        public void RegisterPostCommit(IPostCommitHook hook)
        {
            EnsureActive();
            _postCommitHooks.Add(hook ?? throw new ArgumentNullException(nameof(hook)));
        }

        public void RegisterRollback(IRollbackHook hook)
        {
            EnsureActive();
            _rollbackHooks.Add(hook ?? throw new ArgumentNullException(nameof(hook)));
        }

        public void Commit()
        {
            EnsureActive();

            try
            {
                var steps = _preCommitSteps.ToArray();
                _preCommitSteps.Clear();
                foreach (var step in steps)
                {
                    step();
                }

                if (_parent is not null && !_isolateFromParent)
                {
                    foreach (var hook in _postCommitHooks)
                    {
                        _parent._postCommitHooks.Add(hook);
                    }

                    foreach (var rb in _rollbackHooks)
                    {
                        _parent._rollbackHooks.Add(rb);
                    }

                    IsCompleted = true;
                    return;
                }

                foreach (var res in _manager._resources)
                {
                    res.CommitChanges();
                }

                IsCompleted = true;
            }
            catch
            {
                RollbackInternal();
                throw;
            }

            foreach (var hook in _postCommitHooks.OrderBy(static h => h.Order))
            {
                hook.AfterCommit();
            }
        }

        public void Rollback()
        {
            if (IsRolledBack || IsCompleted)
            {
                return;
            }

            RollbackInternal();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (!IsCompleted && !IsRolledBack)
                {
                    RollbackInternal();
                }
            }
            finally
            {
                if (_suspendedParentOverlay is not null)
                {
                    foreach (var res in _manager._resources)
                    {
                        if (_suspendedParentOverlay.TryGetValue(res.ResourceName, out var sp))
                        {
                            res.RestoreSavepoint(sp);
                        }
                    }
                }

                _manager._current.Value = _parent;
            }
        }

        private void RollbackInternal()
        {
            foreach (var res in _manager._resources)
            {
                if (_entrySavepoints.TryGetValue(res.ResourceName, out var sp))
                {
                    res.RestoreSavepoint(sp);
                }
            }

            IsRolledBack = true;
            _postCommitHooks.Clear();

            foreach (var rb in _rollbackHooks)
            {
                rb.AfterRollback();
            }
        }

        private void EnsureActive()
        {
            if (_disposed || IsCompleted || IsRolledBack)
            {
                throw new InvalidOperationException("UnitOfWork session is no longer active.");
            }
        }
    }
}
