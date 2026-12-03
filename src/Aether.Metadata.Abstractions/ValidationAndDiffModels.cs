namespace Aether.Metadata.Abstractions;

public sealed record AttributeViolation(
    string RuleCode,
    string FieldName,
    string Message);

public sealed record SchemaValidationReport(
    string SchemaMnemonic,
    int SchemaVersion,
    IReadOnlyList<AttributeViolation> Violations)
{
    public bool IsValid => Violations.Count == 0;
}

public sealed record FieldChangeRecord(
    string FieldPath,
    string? OldCanonicalValue,
    string? NewCanonicalValue,
    bool IsRedacted);

public sealed record DocumentDiffSummary(
    string AggregateId,
    string SchemaMnemonic,
    IReadOnlyList<FieldChangeRecord> Changes)
{
    public bool HasChanges => Changes.Count > 0;
}
