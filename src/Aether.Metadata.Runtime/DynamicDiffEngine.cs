using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Aether.Metadata.Abstractions;

namespace Aether.Metadata.Runtime;

public sealed class DynamicDiffEngine : IDynamicDiffEngine
{
    private const string RedactedMask = "[REDACTED]";

    private static readonly ConcurrentDictionary<Type, PropertyAccessor[]> HeaderAccessors = new();

    public DocumentDiffSummary ComputeDiff<THeader>(
        string aggregateId,
        DocumentSchemaSpec? schema,
        THeader? beforeHeader,
        DynamicAttributeMap? beforeAttributes,
        THeader? afterHeader,
        DynamicAttributeMap? afterAttributes)
    {
        var changes = new List<FieldChangeRecord>();

        if (beforeHeader is not null || afterHeader is not null)
        {
            var accessors = HeaderAccessors.GetOrAdd(typeof(THeader), BuildPropertyAccessors);
            foreach (var acc in accessors)
            {
                var oldStr = beforeHeader is null ? null : acc.ReadCanonical(beforeHeader);
                var newStr = afterHeader is null ? null : acc.ReadCanonical(afterHeader);
                if (!string.Equals(oldStr, newStr, StringComparison.Ordinal))
                {
                    changes.Add(new FieldChangeRecord($"header.{acc.Name}", oldStr, newStr, false));
                }
            }
        }

        var redactedSet = schema?.Fields
            .Where(static f => f.IsRedactedInAudit)
            .Select(static f => f.FieldName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var allKeys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (beforeAttributes is not null)
        {
            foreach (var k in beforeAttributes.Keys) allKeys.Add(k);
        }

        if (afterAttributes is not null)
        {
            foreach (var k in afterAttributes.Keys) allKeys.Add(k);
        }

        foreach (var key in allKeys)
        {
            var oldVal = beforeAttributes?.GetOrDefault(key);
            var newVal = afterAttributes?.GetOrDefault(key);
            if (Equals(oldVal, newVal))
            {
                continue;
            }

            var isRedacted = redactedSet.Contains(key);
            var oldStr = oldVal is null ? null : (isRedacted ? RedactedMask : oldVal.ToCanonicalString());
            var newStr = newVal is null ? null : (isRedacted ? RedactedMask : newVal.ToCanonicalString());
            changes.Add(new FieldChangeRecord($"attr.{key}", oldStr, newStr, isRedacted));
        }

        return new DocumentDiffSummary(
            aggregateId,
            schema?.Mnemonic ?? "system",
            changes.OrderBy(static c => c.FieldPath, StringComparer.Ordinal).ToArray());
    }

    private static PropertyAccessor[] BuildPropertyAccessors(Type targetType)
    {
        var props = targetType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static p =>
                p.CanRead
                && p.GetIndexParameters().Length == 0
                && p.PropertyType != typeof(DynamicAttributeMap)
                && (p.PropertyType.IsPrimitive
                    || p.PropertyType.IsEnum
                    || p.PropertyType == typeof(string)
                    || p.PropertyType == typeof(decimal)
                    || p.PropertyType == typeof(DateTimeOffset)
                    || Nullable.GetUnderlyingType(p.PropertyType) is not null))
            .OrderBy(static p => p.Name, StringComparer.Ordinal)
            .ToArray();

        var list = new List<PropertyAccessor>(props.Length);
        foreach (var prop in props)
        {
            var instanceParam = Expression.Parameter(typeof(object), "instance");
            var castInstance = Expression.Convert(instanceParam, targetType);
            var propAccess = Expression.Property(castInstance, prop);
            var boxed = Expression.Convert(propAccess, typeof(object));
            var getter = Expression.Lambda<Func<object, object?>>(boxed, instanceParam).Compile();
            list.Add(new PropertyAccessor(prop.Name, getter));
        }

        return list.ToArray();
    }

    private sealed record PropertyAccessor(string Name, Func<object, object?> Getter)
    {
        public string? ReadCanonical(object target)
        {
            var raw = Getter(target);
            return raw switch
            {
                null => null,
                DateTimeOffset dto => dto.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                IFormattable fmt => fmt.ToString(null, CultureInfo.InvariantCulture),
                _ => raw.ToString(),
            };
        }
    }
}
