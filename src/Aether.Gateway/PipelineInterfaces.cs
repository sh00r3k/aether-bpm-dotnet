using Aether.Abstractions;

namespace Aether.Gateway;

public sealed class GatewayExecutionContext
{
    public string OperationName { get; }
    public bool RequiresTransaction { get; }
    public string? TargetNodeId { get; }
    public PermissionFlags RequiredNodePermissions { get; }
    public string? SchemaMnemonicContext { get; }
    public Dictionary<string, object?> Items { get; } = new(StringComparer.Ordinal);

    public GatewayExecutionContext(
        string operationName,
        bool requiresTransaction,
        string? targetNodeId = null,
        PermissionFlags requiredNodePermissions = PermissionFlags.None,
        string? schemaMnemonicContext = null)
    {
        OperationName = operationName;
        RequiresTransaction = requiresTransaction;
        TargetNodeId = targetNodeId;
        RequiredNodePermissions = requiredNodePermissions;
        SchemaMnemonicContext = schemaMnemonicContext;
    }
}

public interface IGatewayPipelineMiddleware
{
    int Order { get; }
    TResponse Invoke<TResponse>(GatewayExecutionContext context, Func<TResponse> next);
}
