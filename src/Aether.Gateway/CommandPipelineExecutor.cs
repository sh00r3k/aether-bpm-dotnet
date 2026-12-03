namespace Aether.Gateway;

public sealed class CommandPipelineExecutor
{
    private readonly IGatewayPipelineMiddleware[] _middlewares;

    public CommandPipelineExecutor(IEnumerable<IGatewayPipelineMiddleware> middlewares)
    {
        _middlewares = (middlewares ?? throw new ArgumentNullException(nameof(middlewares)))
            .OrderBy(static m => m.Order)
            .ToArray();
    }

    public TResponse Execute<TResponse>(GatewayExecutionContext context, Func<TResponse> terminalHandler)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(terminalHandler);

        Func<TResponse> current = terminalHandler;
        for (var i = _middlewares.Length - 1; i >= 0; i--)
        {
            var mw = _middlewares[i];
            var next = current;
            current = () => mw.Invoke(context, next);
        }

        return current();
    }
}
