using Aether.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Metadata.Runtime;

internal static class MetadataComparisonHelper
{
    public static bool Compare(DynamicValue? left, ComparisonKind op, DynamicValue? right)
    {
        if (left is null || right is null)
        {
            return op switch
            {
                ComparisonKind.Equals => left is null && right is null,
                ComparisonKind.NotEquals => !(left is null && right is null),
                _ => false,
            };
        }

        if (left.TryGetNumeric(out var lNum) && right.TryGetNumeric(out var rNum))
        {
            return op switch
            {
                ComparisonKind.Equals => lNum == rNum,
                ComparisonKind.NotEquals => lNum != rNum,
                ComparisonKind.GreaterThan => lNum > rNum,
                ComparisonKind.GreaterOrEqual => lNum >= rNum,
                ComparisonKind.LessThan => lNum < rNum,
                ComparisonKind.LessOrEqual => lNum <= rNum,
                _ => false,
            };
        }

        if (left.Kind == AttributeDataType.Timestamp && right.Kind == AttributeDataType.Timestamp)
        {
            var lt = left.TimestampValue!.Value;
            var rt = right.TimestampValue!.Value;
            return op switch
            {
                ComparisonKind.Equals => lt == rt,
                ComparisonKind.NotEquals => lt != rt,
                ComparisonKind.GreaterThan => lt > rt,
                ComparisonKind.GreaterOrEqual => lt >= rt,
                ComparisonKind.LessThan => lt < rt,
                ComparisonKind.LessOrEqual => lt <= rt,
                _ => false,
            };
        }

        if (op == ComparisonKind.InSet && right.Kind == AttributeDataType.StringList && right.ListValue is not null)
        {
            var probe = left.ToCanonicalString();
            return right.ListValue.Any(item => string.Equals(item, probe, StringComparison.OrdinalIgnoreCase));
        }

        if (op == ComparisonKind.Contains)
        {
            if (left.Kind == AttributeDataType.StringList && left.ListValue is not null)
            {
                var needle = right.ToCanonicalString();
                return left.ListValue.Any(item => string.Equals(item, needle, StringComparison.OrdinalIgnoreCase));
            }

            if (left.Kind == AttributeDataType.Text && right.Kind == AttributeDataType.Text)
            {
                return (left.TextValue ?? string.Empty).Contains(
                    right.TextValue ?? string.Empty,
                    StringComparison.OrdinalIgnoreCase);
            }
        }

        var leftStr = left.ToCanonicalString();
        var rightStr = right.ToCanonicalString();
        return op switch
        {
            ComparisonKind.Equals => string.Equals(leftStr, rightStr, StringComparison.OrdinalIgnoreCase),
            ComparisonKind.NotEquals => !string.Equals(leftStr, rightStr, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }
}

public sealed class MetadataConditionEvaluator : IMetadataConditionEvaluator
{
    public bool Evaluate(ConditionGroupSpec? conditionGroup, DynamicAttributeMap attributes)
    {
        if (conditionGroup is null || conditionGroup.Clauses.Count == 0)
        {
            return true;
        }

        if (conditionGroup.RequireAll)
        {
            foreach (var clause in conditionGroup.Clauses)
            {
                var actual = attributes.GetOrDefault(clause.FieldName);
                if (!MetadataComparisonHelper.Compare(actual, clause.Operator, clause.ExpectedValue))
                {
                    return false;
                }
            }

            return true;
        }

        foreach (var clause in conditionGroup.Clauses)
        {
            var actual = attributes.GetOrDefault(clause.FieldName);
            if (MetadataComparisonHelper.Compare(actual, clause.Operator, clause.ExpectedValue))
            {
                return true;
            }
        }

        return false;
    }
}
