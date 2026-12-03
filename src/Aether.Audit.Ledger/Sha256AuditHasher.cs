using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aether.Abstractions;
using Aether.Audit.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Audit.Ledger;

public sealed class Sha256AuditHasher : IAuditHashCalculator
{
    public string ComputeGenesisHash(string normalizedTenantId)
    {
        var raw = $"AETHER-AUDIT-GENESIS-V1::{normalizedTenantId.Trim().ToLowerInvariant()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    public string ComputeEntryHash(
        string normalizedTenantId,
        long sequenceNumber,
        string prevHash,
        AuditCategory category,
        string actionName,
        string aggregateId,
        string resourceMnemonic,
        string actorId,
        string? delegatedFromActorId,
        string? impersonatorId,
        string? substitutionRuleId,
        string correlationId,
        long oldRowVersion,
        long newRowVersion,
        DateTimeOffset occurredAtUtc,
        IReadOnlyList<FieldChangeRecord> changes)
    {
        var sb = new StringBuilder(512);
        sb.Append(normalizedTenantId.Trim().ToLowerInvariant()).Append('|');
        sb.Append(sequenceNumber.ToString(CultureInfo.InvariantCulture)).Append('|');
        sb.Append(prevHash).Append('|');
        sb.Append((int)category).Append('|');
        sb.Append(actionName).Append('|');
        sb.Append(aggregateId).Append('|');
        sb.Append(resourceMnemonic.Trim().ToLowerInvariant()).Append('|');
        sb.Append(actorId).Append('|');
        sb.Append(delegatedFromActorId ?? string.Empty).Append('|');
        sb.Append(impersonatorId ?? string.Empty).Append('|');
        sb.Append(substitutionRuleId ?? string.Empty).Append('|');
        sb.Append(correlationId).Append('|');
        sb.Append(oldRowVersion.ToString(CultureInfo.InvariantCulture)).Append('|');
        sb.Append(newRowVersion.ToString(CultureInfo.InvariantCulture)).Append('|');
        sb.Append(occurredAtUtc.ToUniversalTime().UtcTicks.ToString(CultureInfo.InvariantCulture)).Append('|');

        foreach (var ch in changes.OrderBy(static c => c.FieldPath, StringComparer.Ordinal))
        {
            sb.Append(ch.FieldPath).Append('=')
              .Append(ch.OldCanonicalValue ?? "<null>").Append("->")
              .Append(ch.NewCanonicalValue ?? "<null>").Append(':')
              .Append(ch.IsRedacted ? '1' : '0').Append(';');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
