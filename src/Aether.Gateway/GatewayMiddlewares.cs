using Aether.Abstractions;
using Aether.Access.Abstractions;
using Aether.Ambient;
using Aether.Audit.Interceptors;
using Aether.Persistence;

namespace Aether.Gateway;

public sealed class ScopeAuthenticationMiddleware : IGatewayPipelineMiddleware
{
    private readonly IAmbientScopeManager _ambient;

    public int Order => 10;

    public ScopeAuthenticationMiddleware(IAmbientScopeManager ambient)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
    }

    public TResponse Invoke<TResponse>(GatewayExecutionContext context, Func<TResponse> next)
    {
        _ = _ambient.RequireCurrent();
        return next();
    }
}

public sealed class AccessAuthorizationMiddleware : IGatewayPipelineMiddleware
{
    private readonly IAccessDecisionEngine _access;

    public int Order => 20;

    public AccessAuthorizationMiddleware(IAccessDecisionEngine access)
    {
        _access = access ?? throw new ArgumentNullException(nameof(access));
    }

    public TResponse Invoke<TResponse>(GatewayExecutionContext context, Func<TResponse> next)
    {
        if (!string.IsNullOrWhiteSpace(context.TargetNodeId) && context.RequiredNodePermissions != PermissionFlags.None)
        {
            var decision = _access.AuthorizeNode(new AccessProbeRequest(
                TargetNodeId: context.TargetNodeId,
                RequiredPermissions: context.RequiredNodePermissions,
                SchemaMnemonicContext: context.SchemaMnemonicContext));
            context.Items["access.decision"] = decision;
        }

        return next();
    }
}

public sealed class UnitOfWorkMiddleware : IGatewayPipelineMiddleware
{
    private readonly AetherTransactionalStore _store;
    private readonly EntityMutationTracker _mutationTracker;

    public int Order => 30;

    public UnitOfWorkMiddleware(AetherTransactionalStore store, EntityMutationTracker mutationTracker)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _mutationTracker = mutationTracker ?? throw new ArgumentNullException(nameof(mutationTracker));
    }

    public TResponse Invoke<TResponse>(GatewayExecutionContext context, Func<TResponse> next)
    {
        if (!context.RequiresTransaction)
        {
            return next();
        }

        using var uow = _store.UnitOfWork.BeginOrJoin();
        _mutationTracker.BeginTrackingScope();
        try
        {
            var response = next();
            uow.Commit();
            return response;
        }
        catch
        {
            uow.Rollback();
            throw;
        }
        finally
        {
            _mutationTracker.Clear();
        }
    }
}
