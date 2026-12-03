namespace Aether.Metadata.Abstractions;

public interface ICompiledSchema
{
    string TenantId { get; }
    string Mnemonic { get; }
    int Version { get; }
    string Fingerprint { get; }
    DocumentSchemaSpec Specification { get; }
    DynamicAttributeMap ApplyDefaults(DynamicAttributeMap input);
    SchemaValidationReport Validate(
        DynamicAttributeMap candidate,
        bool isPostSubmitUpdate = false,
        DynamicAttributeMap? previousAttributes = null);
    decimal? ExtractApprovalAmount(DynamicAttributeMap attributes);
}

public interface ISchemaExpressionCompiler
{
    ICompiledSchema Compile(DocumentSchemaSpec spec);
}

public interface IDynamicDiffEngine
{
    DocumentDiffSummary ComputeDiff<THeader>(
        string aggregateId,
        DocumentSchemaSpec? schema,
        THeader? beforeHeader,
        DynamicAttributeMap? beforeAttributes,
        THeader? afterHeader,
        DynamicAttributeMap? afterAttributes);
}

public interface IMetadataConditionEvaluator
{
    bool Evaluate(ConditionGroupSpec? conditionGroup, DynamicAttributeMap attributes);
}

public interface ISchemaBackingStore
{
    bool HasUncommittedSchemaWrite(string normalizedTenantId, string normalizedMnemonic);
    DocumentSchemaSpec? GetSchema(string normalizedTenantId, string normalizedMnemonic);
    void SaveSchema(DocumentSchemaSpec spec, Action postCommitInvalidation);
}

public interface IMetadataSchemaRegistry
{
    DocumentSchemaSpec UpsertSchema(
        string mnemonic,
        string displayName,
        string? approvalAmountField,
        IReadOnlyList<AttributeFieldSpec> fields,
        IReadOnlyList<CrossFieldConstraintSpec>? crossFieldRules = null);

    ICompiledSchema GetRequiredCompiledSchema(string mnemonic);
    DocumentSchemaSpec? FindSchema(string mnemonic);
}
