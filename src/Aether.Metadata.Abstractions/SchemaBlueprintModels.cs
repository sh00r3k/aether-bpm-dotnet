using Aether.Abstractions;

namespace Aether.Metadata.Abstractions;

public sealed record AttributeFieldSpec(
    string FieldName,
    AttributeDataType DataType,
    bool IsRequired = false,
    bool IsImmutableAfterSubmit = false,
    bool IsRedactedInAudit = false,
    decimal? MinNumeric = null,
    decimal? MaxNumeric = null,
    int? MinLength = null,
    int? MaxLength = null,
    string? RegexPattern = null,
    IReadOnlyList<string>? AllowedValues = null,
    DynamicValue? DefaultValue = null) : IDeepCloneable<AttributeFieldSpec>
{
    public AttributeFieldSpec DeepClone() => new(
        FieldName,
        DataType,
        IsRequired,
        IsImmutableAfterSubmit,
        IsRedactedInAudit,
        MinNumeric,
        MaxNumeric,
        MinLength,
        MaxLength,
        RegexPattern,
        AllowedValues?.ToArray(),
        DefaultValue?.DeepClone());
}

public sealed record CrossFieldConstraintSpec(
    string RuleCode,
    string LeftField,
    ComparisonKind Operator,
    string? RightField = null,
    DynamicValue? RightLiteral = null,
    string? ConditionField = null,
    ComparisonKind? ConditionOperator = null,
    DynamicValue? ConditionLiteral = null,
    string? ErrorMessage = null) : IDeepCloneable<CrossFieldConstraintSpec>
{
    public CrossFieldConstraintSpec DeepClone() => new(
        RuleCode,
        LeftField,
        Operator,
        RightField,
        RightLiteral?.DeepClone(),
        ConditionField,
        ConditionOperator,
        ConditionLiteral?.DeepClone(),
        ErrorMessage);
}

public sealed record ConditionClauseSpec(
    string FieldName,
    ComparisonKind Operator,
    DynamicValue ExpectedValue) : IDeepCloneable<ConditionClauseSpec>
{
    public ConditionClauseSpec DeepClone() => new(
        FieldName,
        Operator,
        ExpectedValue.DeepClone());
}

public sealed record ConditionGroupSpec(
    IReadOnlyList<ConditionClauseSpec> Clauses,
    bool RequireAll = true) : IDeepCloneable<ConditionGroupSpec>
{
    public ConditionGroupSpec DeepClone() => new(
        Clauses.Select(static c => c.DeepClone()).ToArray(),
        RequireAll);
}

public sealed record DocumentSchemaSpec(
    string TenantId,
    string Mnemonic,
    string DisplayName,
    int Version,
    string? ApprovalAmountField,
    IReadOnlyList<AttributeFieldSpec> Fields,
    IReadOnlyList<CrossFieldConstraintSpec> CrossFieldRules,
    DateTimeOffset UpdatedAtUtc,
    long RowVersion) : ITenantOwned, IMnemonicResource, IVersionedRecord, IDeepCloneable<DocumentSchemaSpec>
{
    public DocumentSchemaSpec DeepClone() => new(
        TenantId,
        Mnemonic,
        DisplayName,
        Version,
        ApprovalAmountField,
        Fields.Select(static f => f.DeepClone()).ToArray(),
        CrossFieldRules.Select(static r => r.DeepClone()).ToArray(),
        UpdatedAtUtc,
        RowVersion);
}
