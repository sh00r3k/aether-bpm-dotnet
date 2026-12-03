namespace Aether.Abstractions;

public interface ICommandRequest<out TResponse>
{
    string OperationName { get; }
}

public interface IQueryRequest<out TResponse>
{
    string OperationName { get; }
}

public interface IRequestHandler<in TRequest, TResponse>
{
    TResponse Handle(TRequest request);
}

public interface ITransactionResource
{
    string ResourceName { get; }
    object CaptureSavepoint();
    void RestoreSavepoint(object savepoint);
    void CommitChanges();
}

public interface IPostCommitHook
{
    int Order { get; }
    void AfterCommit();
}

public interface IRollbackHook
{
    void AfterRollback();
}

public sealed class DelegatePostCommitHook : IPostCommitHook
{
    private readonly Action _callback;

    public int Order { get; }

    public DelegatePostCommitHook(Action callback, int order = 0)
    {
        _callback = callback ?? throw new ArgumentNullException(nameof(callback));
        Order = order;
    }

    public void AfterCommit() => _callback();
}

public sealed class DelegateRollbackHook : IRollbackHook
{
    private readonly Action _callback;

    public DelegateRollbackHook(Action callback)
    {
        _callback = callback ?? throw new ArgumentNullException(nameof(callback));
    }

    public void AfterRollback() => _callback();
}

public interface IUnitOfWorkSession : IDisposable
{
    Guid SessionId { get; }
    bool IsCompleted { get; }
    bool IsRolledBack { get; }
    int NestingDepth { get; }
    void RegisterPostCommit(IPostCommitHook hook);
    void RegisterRollback(IRollbackHook hook);
    void RegisterPreCommitStep(Action preCommitAction);
    void Commit();
    void Rollback();
}

public sealed record ExecutionEnvelope<T>(
    T Result,
    string CorrelationId,
    string TenantId,
    string ExecutedByActorId,
    string? DelegatedFromActorId,
    DateTimeOffset CompletedAtUtc);
