using Aether.Abstractions;

namespace Aether.Ambient;

public interface IAmbientScopeManager
{
    AmbientFrame? Current { get; }
    AmbientFrame RequireCurrent();
    void EnsureTenantMatch(string targetTenantId);
    IDisposable BeginScope(
        string tenantId,
        string actorId,
        IEnumerable<string>? roles = null,
        string? correlationId = null,
        TimeSpan? ttl = null);
    IDisposable BeginDelegatedScope(string principalActorId, string substitutionRuleId);
    IDisposable BeginImpersonatedScope(string targetActorId, IEnumerable<string>? targetRoles = null);
    IDisposable RestoreTokenScope(string signedScopeToken, bool enforceExpiration = true);
    IDisposable SuppressScope();
    string MintCurrentScopeToken();
}

public sealed class AmbientScopeManager : IAmbientScopeManager
{
    private static readonly TimeSpan DefaultScopeTtl = TimeSpan.FromHours(2);

    private readonly AsyncLocal<AmbientFrame?> _currentFrame = new();
    private readonly ISystemClock _clock;
    private readonly IScopeTokenCodec _tokenCodec;

    public AmbientScopeManager(ISystemClock clock, IScopeTokenCodec tokenCodec)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _tokenCodec = tokenCodec ?? throw new ArgumentNullException(nameof(tokenCodec));
    }

    public AmbientFrame? Current => _currentFrame.Value;

    public AmbientFrame RequireCurrent()
    {
        var frame = _currentFrame.Value;
        if (frame is null)
        {
            throw DomainException.Unauthenticated("No ambient caller scope is active on the current execution flow.");
        }

        if (!frame.IsSystemMaintenance && _clock.UtcNow >= frame.ExpiresAtUtc)
        {
            throw DomainException.Unauthenticated("Active caller scope has expired.");
        }

        return frame;
    }

    public void EnsureTenantMatch(string targetTenantId)
    {
        var current = RequireCurrent();
        var normalizedTarget = MnemonicNormalizer.NormalizeTenantId(targetTenantId);
        if (!string.Equals(current.TenantId, normalizedTarget, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainException.TenantIsolation(current.TenantId, normalizedTarget);
        }
    }

    public IDisposable BeginScope(
        string tenantId,
        string actorId,
        IEnumerable<string>? roles = null,
        string? correlationId = null,
        TimeSpan? ttl = null)
    {
        var prior = _currentFrame.Value;
        var now = _clock.UtcNow;
        var duration = ttl is { Ticks: > 0 } ? ttl.Value : DefaultScopeTtl;
        var next = new AmbientFrame(
            tenantId: tenantId,
            actorId: actorId,
            impersonatorId: null,
            delegatedFromActorId: null,
            substitutionRuleId: null,
            correlationId: correlationId ?? prior?.CorrelationId ?? Guid.NewGuid().ToString("N"),
            causationId: prior?.CorrelationId,
            roles: roles,
            issuedAtUtc: now,
            expiresAtUtc: now.Add(duration),
            depth: (prior?.Depth ?? 0) + 1);

        _currentFrame.Value = next;
        return new ScopeLease(this, prior);
    }

    public IDisposable BeginDelegatedScope(string principalActorId, string substitutionRuleId)
    {
        var current = RequireCurrent();
        var child = current.CreateDelegatedChild(principalActorId, substitutionRuleId, current.CorrelationId);
        _currentFrame.Value = child;
        return new ScopeLease(this, current);
    }

    public IDisposable BeginImpersonatedScope(string targetActorId, IEnumerable<string>? targetRoles = null)
    {
        var current = RequireCurrent();
        var child = current.CreateImpersonatedChild(targetActorId, targetRoles);
        _currentFrame.Value = child;
        return new ScopeLease(this, current);
    }

    public IDisposable RestoreTokenScope(string signedScopeToken, bool enforceExpiration = true)
    {
        var prior = _currentFrame.Value;
        var restored = _tokenCodec.VerifyAndDeserialize(signedScopeToken, enforceExpiration);
        if (!enforceExpiration && _clock.UtcNow >= restored.ExpiresAtUtc)
        {
            var now = _clock.UtcNow;
            restored = new AmbientFrame(
                tenantId: restored.TenantId,
                actorId: restored.ActorId,
                impersonatorId: restored.ImpersonatorId,
                delegatedFromActorId: restored.DelegatedFromActorId,
                substitutionRuleId: restored.SubstitutionRuleId,
                correlationId: restored.CorrelationId,
                causationId: restored.CausationId,
                roles: restored.Roles,
                issuedAtUtc: restored.IssuedAtUtc,
                expiresAtUtc: now.Add(DefaultScopeTtl),
                depth: (prior?.Depth ?? 0) + 1,
                isSystemMaintenance: false);
        }

        _currentFrame.Value = restored;
        return new ScopeLease(this, prior);
    }

    public IDisposable SuppressScope()
    {
        var prior = _currentFrame.Value;
        _currentFrame.Value = null;
        return new ScopeLease(this, prior);
    }

    public string MintCurrentScopeToken()
    {
        var current = RequireCurrent();
        return _tokenCodec.SerializeAndSign(current);
    }

    private sealed class ScopeLease : IDisposable
    {
        private readonly AmbientScopeManager _owner;
        private readonly AmbientFrame? _prior;
        private int _disposed;

        public ScopeLease(AmbientScopeManager owner, AmbientFrame? prior)
        {
            _owner = owner;
            _prior = prior;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner._currentFrame.Value = _prior;
            }
        }
    }
}
