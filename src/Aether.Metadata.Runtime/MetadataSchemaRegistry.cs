using System.Collections.Concurrent;
using Aether.Abstractions;
using Aether.Ambient;
using Aether.Caching.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Metadata.Runtime;

public sealed class MetadataSchemaRegistry : IMetadataSchemaRegistry
{
    private readonly IAmbientScopeManager _ambient;
    private readonly ISchemaBackingStore _store;
    private readonly ISchemaExpressionCompiler _compiler;
    private readonly ITwoTierCacheEngine _cache;
    private readonly ISystemClock _clock;
    private readonly ConcurrentDictionary<string, ICompiledSchema> _compiledByVersionKey = new(StringComparer.Ordinal);

    public MetadataSchemaRegistry(
        IAmbientScopeManager ambient,
        ISchemaBackingStore store,
        ISchemaExpressionCompiler compiler,
        ITwoTierCacheEngine cache,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public DocumentSchemaSpec UpsertSchema(
        string mnemonic,
        string displayName,
        string? approvalAmountField,
        IReadOnlyList<AttributeFieldSpec> fields,
        IReadOnlyList<CrossFieldConstraintSpec>? crossFieldRules = null)
    {
        var caller = _ambient.RequireCurrent();
        var normMnemonic = MnemonicNormalizer.NormalizeMnemonic(mnemonic);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw DomainException.SchemaValidation("Schema display name must not be blank.");
        }

        var existing = _store.GetSchema(caller.TenantId, normMnemonic);
        var nextVersion = (existing?.Version ?? 0) + 1;
        var nextRowVersion = (existing?.RowVersion ?? 0L) + 1L;

        var candidateSpec = new DocumentSchemaSpec(
            TenantId: caller.TenantId,
            Mnemonic: normMnemonic,
            DisplayName: displayName.Trim(),
            Version: nextVersion,
            ApprovalAmountField: string.IsNullOrWhiteSpace(approvalAmountField) ? null : approvalAmountField.Trim(),
            Fields: fields.Select(static f => f.DeepClone()).ToArray(),
            CrossFieldRules: (crossFieldRules ?? Array.Empty<CrossFieldConstraintSpec>()).Select(static r => r.DeepClone()).ToArray(),
            UpdatedAtUtc: _clock.UtcNow,
            RowVersion: nextRowVersion);

        var compiled = _compiler.Compile(candidateSpec);
        var tenantCopy = caller.TenantId;

        _store.SaveSchema(candidateSpec, () =>
        {
            var versionKey = BuildVersionKey(tenantCopy, normMnemonic, nextVersion);
            _compiledByVersionKey[versionKey] = compiled;
            if (existing is not null)
            {
                _compiledByVersionKey.TryRemove(BuildVersionKey(tenantCopy, normMnemonic, existing.Version), out _);
            }

            _cache.InvalidateTags(
                tenantCopy,
                new[]
                {
                    MnemonicNormalizer.FormatCacheTag("schema", normMnemonic),
                    MnemonicNormalizer.FormatCacheTag("projection-mnemonic", normMnemonic),
                });
        });

        return candidateSpec.DeepClone();
    }

    public DocumentSchemaSpec? FindSchema(string mnemonic)
    {
        var caller = _ambient.RequireCurrent();
        var normMnemonic = MnemonicNormalizer.NormalizeMnemonic(mnemonic);

        if (_store.HasUncommittedSchemaWrite(caller.TenantId, normMnemonic))
        {
            return _store.GetSchema(caller.TenantId, normMnemonic)?.DeepClone();
        }

        var cacheKey = $"schema-spec:{normMnemonic}";
        var probe = _cache.TryGet<DocumentSchemaSpec>(caller.TenantId, cacheKey);
        if (probe.Found && probe.Value is not null)
        {
            return probe.Value.DeepClone();
        }

        var fromStore = _store.GetSchema(caller.TenantId, normMnemonic);
        if (fromStore is null)
        {
            return null;
        }

        var tag = MnemonicNormalizer.FormatCacheTag("schema", normMnemonic);
        _cache.Set(caller.TenantId, cacheKey, fromStore.DeepClone(), CacheWritePolicy.Default(tag));
        return fromStore.DeepClone();
    }

    public ICompiledSchema GetRequiredCompiledSchema(string mnemonic)
    {
        var spec = FindSchema(mnemonic);
        if (spec is null)
        {
            throw DomainException.NotFound("DocumentSchema", mnemonic);
        }

        var versionKey = BuildVersionKey(spec.TenantId, spec.Mnemonic, spec.Version);
        return _compiledByVersionKey.GetOrAdd(versionKey, _ => _compiler.Compile(spec));
    }

    private static string BuildVersionKey(string tenantId, string mnemonic, int version) =>
        $"{tenantId}::{mnemonic}::v{version}";
}
