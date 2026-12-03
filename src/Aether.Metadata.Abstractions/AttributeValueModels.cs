using System.Collections.Frozen;
using System.Globalization;
using Aether.Abstractions;

namespace Aether.Metadata.Abstractions;

public sealed class DynamicValue : IEquatable<DynamicValue>, IDeepCloneable<DynamicValue>
{
    public AttributeDataType Kind { get; init; }
    public string? TextValue { get; init; }
    public long? IntegerValue { get; init; }
    public decimal? DecimalValue { get; init; }
    public bool? BooleanValue { get; init; }
    public DateTimeOffset? TimestampValue { get; init; }
    public IReadOnlyList<string>? ListValue { get; init; }

    [System.Text.Json.Serialization.JsonConstructor]
    public DynamicValue(
        AttributeDataType kind,
        string? textValue = null,
        long? integerValue = null,
        decimal? decimalValue = null,
        bool? booleanValue = null,
        DateTimeOffset? timestampValue = null,
        IReadOnlyList<string>? listValue = null)
    {
        Kind = kind;
        TextValue = textValue;
        IntegerValue = integerValue;
        DecimalValue = decimalValue;
        BooleanValue = booleanValue;
        TimestampValue = timestampValue?.ToUniversalTime();
        ListValue = listValue;
    }

    public static DynamicValue FromText(string value) =>
        new(AttributeDataType.Text, textValue: value ?? throw new ArgumentNullException(nameof(value)));

    public static DynamicValue FromInteger(long value) =>
        new(AttributeDataType.Integer, integerValue: value);

    public static DynamicValue FromDecimal(decimal value) =>
        new(AttributeDataType.Decimal, decimalValue: value);

    public static DynamicValue FromBoolean(bool value) =>
        new(AttributeDataType.Boolean, booleanValue: value);

    public static DynamicValue FromTimestamp(DateTimeOffset value) =>
        new(AttributeDataType.Timestamp, timestampValue: value.ToUniversalTime());

    public static DynamicValue FromStringList(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var copy = items.Select(static s => s?.Trim() ?? string.Empty).ToArray();
        return new DynamicValue(AttributeDataType.StringList, listValue: copy);
    }

    public bool TryGetNumeric(out decimal number)
    {
        if (Kind == AttributeDataType.Decimal && DecimalValue.HasValue)
        {
            number = DecimalValue.Value;
            return true;
        }

        if (Kind == AttributeDataType.Integer && IntegerValue.HasValue)
        {
            number = IntegerValue.Value;
            return true;
        }

        number = 0m;
        return false;
    }

    public string ToCanonicalString() => Kind switch
    {
        AttributeDataType.Text => TextValue ?? string.Empty,
        AttributeDataType.Integer => IntegerValue?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        AttributeDataType.Decimal => DecimalValue?.ToString("G29", CultureInfo.InvariantCulture) ?? string.Empty,
        AttributeDataType.Boolean => BooleanValue == true ? "true" : "false",
        AttributeDataType.Timestamp => TimestampValue?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
        AttributeDataType.StringList => ListValue is null ? "[]" : "[" + string.Join(",", ListValue) + "]",
        _ => string.Empty,
    };

    public DynamicValue DeepClone() =>
        Kind == AttributeDataType.StringList && ListValue is not null
            ? FromStringList(ListValue.ToArray())
            : this;

    public bool Equals(DynamicValue? other)
    {
        if (other is null || Kind != other.Kind)
        {
            return false;
        }

        return Kind switch
        {
            AttributeDataType.Text => string.Equals(TextValue, other.TextValue, StringComparison.Ordinal),
            AttributeDataType.Integer => IntegerValue == other.IntegerValue,
            AttributeDataType.Decimal => DecimalValue == other.DecimalValue,
            AttributeDataType.Boolean => BooleanValue == other.BooleanValue,
            AttributeDataType.Timestamp => TimestampValue == other.TimestampValue,
            AttributeDataType.StringList => (ListValue ?? Array.Empty<string>()).SequenceEqual(
                other.ListValue ?? Array.Empty<string>(),
                StringComparer.Ordinal),
            _ => false,
        };
    }

    public override bool Equals(object? obj) => Equals(obj as DynamicValue);

    public override int GetHashCode() => HashCode.Combine(Kind, ToCanonicalString());
}

public sealed class DynamicAttributeMap : IDeepCloneable<DynamicAttributeMap>
{
    public static readonly DynamicAttributeMap Empty = new((IReadOnlyDictionary<string, DynamicValue>?)null);

    private readonly IReadOnlyDictionary<string, DynamicValue> _entries;

    [System.Text.Json.Serialization.JsonConstructor]
    public DynamicAttributeMap(IReadOnlyDictionary<string, DynamicValue>? entries)
        : this((IEnumerable<KeyValuePair<string, DynamicValue>>?)entries)
    {
    }

    public DynamicAttributeMap(IEnumerable<KeyValuePair<string, DynamicValue>>? entries = null)
    {
        if (entries is null)
        {
            _entries = FrozenDictionary<string, DynamicValue>.Empty;
            return;
        }

        var dict = new Dictionary<string, DynamicValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in entries)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value is not null)
            {
                dict[kvp.Key.Trim()] = kvp.Value.DeepClone();
            }
        }

        _entries = dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public int Count => _entries.Count;
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Keys => _entries.Keys;
    public IReadOnlyDictionary<string, DynamicValue> Entries => _entries;

    public bool TryGet(string fieldName, out DynamicValue? value) =>
        _entries.TryGetValue(fieldName.Trim(), out value);

    public DynamicValue? GetOrDefault(string fieldName) =>
        _entries.TryGetValue(fieldName.Trim(), out var v) ? v : null;

    public DynamicAttributeMap WithMerged(IEnumerable<KeyValuePair<string, DynamicValue?>> patch)
    {
        var next = new Dictionary<string, DynamicValue>(_entries, StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in patch)
        {
            var key = kvp.Key.Trim();
            if (kvp.Value is null)
            {
                next.Remove(key);
            }
            else
            {
                next[key] = kvp.Value.DeepClone();
            }
        }

        return new DynamicAttributeMap(next);
    }

    public DynamicAttributeMap DeepClone() => new(_entries);
}
