using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aether.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Metadata.Runtime;

public sealed class ExpressionSchemaCompiler : ISchemaExpressionCompiler
{
    public ICompiledSchema Compile(DocumentSchemaSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateBlueprintStructure(spec);

        var fieldValidators = spec.Fields.Select(CompileFieldValidator).ToArray();
        var crossValidators = spec.CrossFieldRules.Select(CompileCrossRuleValidator).ToArray();
        var amountExtractor = CompileAmountExtractor(spec);
        var fingerprint = ComputeFingerprint(spec);

        return new CompiledSchemaInstance(spec, fingerprint, fieldValidators, crossValidators, amountExtractor);
    }

    private static void ValidateBlueprintStructure(DocumentSchemaSpec spec)
    {
        if (spec.Fields.Count == 0)
        {
            throw DomainException.SchemaValidation($"Schema '{spec.Mnemonic}' must declare at least one field.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in spec.Fields)
        {
            if (string.IsNullOrWhiteSpace(field.FieldName))
            {
                throw DomainException.SchemaValidation("Schema field name cannot be empty.");
            }

            if (!seen.Add(field.FieldName.Trim()))
            {
                throw DomainException.SchemaValidation($"Duplicate field '{field.FieldName}' in schema '{spec.Mnemonic}'.");
            }

            if (field.MinNumeric.HasValue && field.MaxNumeric.HasValue && field.MinNumeric > field.MaxNumeric)
            {
                throw DomainException.SchemaValidation($"Field '{field.FieldName}' has MinNumeric > MaxNumeric.");
            }

            if (field.MinLength.HasValue && field.MaxLength.HasValue && field.MinLength > field.MaxLength)
            {
                throw DomainException.SchemaValidation($"Field '{field.FieldName}' has MinLength > MaxLength.");
            }

            if (!string.IsNullOrWhiteSpace(field.RegexPattern))
            {
                try
                {
                    _ = new Regex(field.RegexPattern, RegexOptions.CultureInvariant);
                }
                catch (ArgumentException ex)
                {
                    throw DomainException.SchemaValidation($"Invalid regex on field '{field.FieldName}': {ex.Message}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(spec.ApprovalAmountField) && !seen.Contains(spec.ApprovalAmountField.Trim()))
        {
            throw DomainException.SchemaValidation(
                $"ApprovalAmountField '{spec.ApprovalAmountField}' is not defined in schema '{spec.Mnemonic}'.");
        }
    }

    private static Action<DynamicAttributeMap, bool, DynamicAttributeMap?, List<AttributeViolation>> CompileFieldValidator(
        AttributeFieldSpec field)
    {
        Regex? compiledRegex = string.IsNullOrWhiteSpace(field.RegexPattern)
            ? null
            : new Regex(field.RegexPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        HashSet<string>? allowedSet = field.AllowedValues is { Count: > 0 }
            ? new HashSet<string>(field.AllowedValues, StringComparer.OrdinalIgnoreCase)
            : null;

        var mapParam = Expression.Parameter(typeof(DynamicAttributeMap), "map");
        var isPostSubmitParam = Expression.Parameter(typeof(bool), "isPostSubmit");
        var prevMapParam = Expression.Parameter(typeof(DynamicAttributeMap), "prevMap");
        var listParam = Expression.Parameter(typeof(List<AttributeViolation>), "violations");

        var helperMethod = typeof(ExpressionSchemaCompiler).GetMethod(
            nameof(EvaluateSingleFieldRule),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        var call = Expression.Call(
            helperMethod,
            Expression.Constant(field),
            Expression.Constant(compiledRegex, typeof(Regex)),
            Expression.Constant(allowedSet, typeof(HashSet<string>)),
            mapParam,
            isPostSubmitParam,
            prevMapParam,
            listParam);

        return Expression.Lambda<Action<DynamicAttributeMap, bool, DynamicAttributeMap?, List<AttributeViolation>>>(
            call,
            mapParam,
            isPostSubmitParam,
            prevMapParam,
            listParam).Compile();
    }

    private static void EvaluateSingleFieldRule(
        AttributeFieldSpec field,
        Regex? compiledRegex,
        HashSet<string>? allowedSet,
        DynamicAttributeMap candidate,
        bool isPostSubmit,
        DynamicAttributeMap? previous,
        List<AttributeViolation> violations)
    {
        var val = candidate.GetOrDefault(field.FieldName);
        if (isPostSubmit && field.IsImmutableAfterSubmit && previous is not null)
        {
            var oldVal = previous.GetOrDefault(field.FieldName);
            if (!Equals(oldVal, val))
            {
                violations.Add(new AttributeViolation(
                    "immutable_after_submit",
                    field.FieldName,
                    $"Field '{field.FieldName}' cannot be modified after submission."));
                return;
            }
        }

        if (val is null)
        {
            if (field.IsRequired)
            {
                violations.Add(new AttributeViolation(
                    "required_field_missing",
                    field.FieldName,
                    $"Required field '{field.FieldName}' is missing."));
            }

            return;
        }

        if (val.Kind != field.DataType)
        {
            violations.Add(new AttributeViolation(
                "data_type_mismatch",
                field.FieldName,
                $"Field '{field.FieldName}' expects {field.DataType} but got {val.Kind}."));
            return;
        }

        if (val.TryGetNumeric(out var numericVal))
        {
            if (field.MinNumeric.HasValue && numericVal < field.MinNumeric.Value)
            {
                violations.Add(new AttributeViolation(
                    "min_numeric_violation",
                    field.FieldName,
                    $"Field '{field.FieldName}' ({numericVal}) is below minimum {field.MinNumeric.Value}."));
            }

            if (field.MaxNumeric.HasValue && numericVal > field.MaxNumeric.Value)
            {
                violations.Add(new AttributeViolation(
                    "max_numeric_violation",
                    field.FieldName,
                    $"Field '{field.FieldName}' ({numericVal}) exceeds maximum {field.MaxNumeric.Value}."));
            }
        }

        if (val.Kind == AttributeDataType.Text)
        {
            var text = val.TextValue ?? string.Empty;
            if (field.IsRequired && string.IsNullOrWhiteSpace(text))
            {
                violations.Add(new AttributeViolation(
                    "required_text_blank",
                    field.FieldName,
                    $"Required text field '{field.FieldName}' cannot be blank."));
                return;
            }

            if (field.MinLength.HasValue && text.Length < field.MinLength.Value)
            {
                violations.Add(new AttributeViolation(
                    "min_length_violation",
                    field.FieldName,
                    $"Field '{field.FieldName}' length {text.Length} is shorter than {field.MinLength.Value}."));
            }

            if (field.MaxLength.HasValue && text.Length > field.MaxLength.Value)
            {
                violations.Add(new AttributeViolation(
                    "max_length_violation",
                    field.FieldName,
                    $"Field '{field.FieldName}' length {text.Length} exceeds {field.MaxLength.Value}."));
            }

            if (compiledRegex is not null && !compiledRegex.IsMatch(text))
            {
                violations.Add(new AttributeViolation(
                    "regex_mismatch",
                    field.FieldName,
                    $"Field '{field.FieldName}' does not match pattern '{field.RegexPattern}'."));
            }

            if (allowedSet is not null && !allowedSet.Contains(text))
            {
                violations.Add(new AttributeViolation(
                    "disallowed_value",
                    field.FieldName,
                    $"Field '{field.FieldName}' value '{text}' is outside allowed set."));
            }
        }
    }

    private static Action<DynamicAttributeMap, List<AttributeViolation>> CompileCrossRuleValidator(
        CrossFieldConstraintSpec rule)
    {
        var mapParam = Expression.Parameter(typeof(DynamicAttributeMap), "map");
        var listParam = Expression.Parameter(typeof(List<AttributeViolation>), "violations");
        var method = typeof(ExpressionSchemaCompiler).GetMethod(
            nameof(EvaluateCrossFieldRule),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        var call = Expression.Call(method, Expression.Constant(rule), mapParam, listParam);
        return Expression.Lambda<Action<DynamicAttributeMap, List<AttributeViolation>>>(call, mapParam, listParam).Compile();
    }

    private static void EvaluateCrossFieldRule(
        CrossFieldConstraintSpec rule,
        DynamicAttributeMap map,
        List<AttributeViolation> violations)
    {
        if (!string.IsNullOrWhiteSpace(rule.ConditionField)
            && rule.ConditionOperator.HasValue
            && rule.ConditionLiteral is not null)
        {
            var condVal = map.GetOrDefault(rule.ConditionField);
            if (!MetadataComparisonHelper.Compare(condVal, rule.ConditionOperator.Value, rule.ConditionLiteral))
            {
                return;
            }
        }

        var left = map.GetOrDefault(rule.LeftField);
        var right = !string.IsNullOrWhiteSpace(rule.RightField)
            ? map.GetOrDefault(rule.RightField)
            : rule.RightLiteral;

        if (!MetadataComparisonHelper.Compare(left, rule.Operator, right))
        {
            violations.Add(new AttributeViolation(
                rule.RuleCode,
                rule.LeftField,
                rule.ErrorMessage ?? $"Cross-field constraint '{rule.RuleCode}' failed on '{rule.LeftField}'."));
        }
    }

    private static Func<DynamicAttributeMap, decimal?> CompileAmountExtractor(DocumentSchemaSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.ApprovalAmountField))
        {
            return static _ => null;
        }

        var fieldName = spec.ApprovalAmountField.Trim();
        var mapParam = Expression.Parameter(typeof(DynamicAttributeMap), "map");
        var method = typeof(ExpressionSchemaCompiler).GetMethod(
            nameof(ReadDecimalField),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var body = Expression.Call(method, mapParam, Expression.Constant(fieldName));
        return Expression.Lambda<Func<DynamicAttributeMap, decimal?>>(body, mapParam).Compile();
    }

    private static decimal? ReadDecimalField(DynamicAttributeMap map, string fieldName)
    {
        var val = map.GetOrDefault(fieldName);
        return val is not null && val.TryGetNumeric(out var dec) ? dec : null;
    }

    private static string ComputeFingerprint(DocumentSchemaSpec spec)
    {
        var sb = new StringBuilder();
        sb.Append(spec.TenantId).Append('|').Append(spec.Mnemonic).Append('|').Append(spec.Version).Append('|');
        sb.Append(spec.ApprovalAmountField ?? string.Empty).Append('|');
        foreach (var f in spec.Fields.OrderBy(static x => x.FieldName, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(f.FieldName).Append(':').Append(f.DataType).Append(':').Append(f.IsRequired).Append(':')
              .Append(f.IsImmutableAfterSubmit).Append(':').Append(f.IsRedactedInAudit).Append(':')
              .Append(f.MinNumeric?.ToString(CultureInfo.InvariantCulture)).Append(':')
              .Append(f.MaxNumeric?.ToString(CultureInfo.InvariantCulture)).Append(':')
              .Append(f.MinLength).Append(':').Append(f.MaxLength).Append(':').Append(f.RegexPattern).Append(';');
        }

        foreach (var r in spec.CrossFieldRules.OrderBy(static x => x.RuleCode, StringComparer.Ordinal))
        {
            sb.Append(r.RuleCode).Append(':').Append(r.LeftField).Append(':').Append(r.Operator).Append(':')
              .Append(r.RightField).Append(':').Append(r.RightLiteral?.ToCanonicalString()).Append(';');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private sealed class CompiledSchemaInstance : ICompiledSchema
    {
        private readonly Action<DynamicAttributeMap, bool, DynamicAttributeMap?, List<AttributeViolation>>[] _fieldRules;
        private readonly Action<DynamicAttributeMap, List<AttributeViolation>>[] _crossRules;
        private readonly Func<DynamicAttributeMap, decimal?> _amountExtractor;

        public string TenantId => Specification.TenantId;
        public string Mnemonic => Specification.Mnemonic;
        public int Version => Specification.Version;
        public string Fingerprint { get; }
        public DocumentSchemaSpec Specification { get; }

        public CompiledSchemaInstance(
            DocumentSchemaSpec spec,
            string fingerprint,
            Action<DynamicAttributeMap, bool, DynamicAttributeMap?, List<AttributeViolation>>[] fieldRules,
            Action<DynamicAttributeMap, List<AttributeViolation>>[] crossRules,
            Func<DynamicAttributeMap, decimal?> amountExtractor)
        {
            Specification = spec.DeepClone();
            Fingerprint = fingerprint;
            _fieldRules = fieldRules;
            _crossRules = crossRules;
            _amountExtractor = amountExtractor;
        }

        public DynamicAttributeMap ApplyDefaults(DynamicAttributeMap input)
        {
            var patches = new List<KeyValuePair<string, DynamicValue?>>();
            foreach (var f in Specification.Fields)
            {
                if (f.DefaultValue is not null && input.GetOrDefault(f.FieldName) is null)
                {
                    patches.Add(new KeyValuePair<string, DynamicValue?>(f.FieldName, f.DefaultValue.DeepClone()));
                }
            }

            return patches.Count == 0 ? input : input.WithMerged(patches);
        }

        public SchemaValidationReport Validate(
            DynamicAttributeMap candidate,
            bool isPostSubmitUpdate = false,
            DynamicAttributeMap? previousAttributes = null)
        {
            var violations = new List<AttributeViolation>();
            var allowedNames = Specification.Fields
                .Select(static f => f.FieldName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var providedKey in candidate.Keys)
            {
                if (!allowedNames.Contains(providedKey))
                {
                    violations.Add(new AttributeViolation(
                        "unknown_attribute",
                        providedKey,
                        $"Attribute '{providedKey}' is not declared on schema '{Mnemonic}'."));
                }
            }

            foreach (var rule in _fieldRules)
            {
                rule(candidate, isPostSubmitUpdate, previousAttributes, violations);
            }

            if (violations.Count == 0)
            {
                foreach (var cross in _crossRules)
                {
                    cross(candidate, violations);
                }
            }

            return new SchemaValidationReport(Mnemonic, Version, violations);
        }

        public decimal? ExtractApprovalAmount(DynamicAttributeMap attributes) =>
            _amountExtractor(attributes);
    }
}
