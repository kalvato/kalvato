using System.Collections;
using System.Linq.Expressions;

namespace Kalvato.Data;

/// <summary>How a value is compared.</summary>
public enum FilterOperator
{
    /// <summary>Equal to the value.</summary>
    Equal,

    /// <summary>Not equal to the value. A missing value counts as not equal.</summary>
    NotEqual,

    /// <summary>Less than the value.</summary>
    Less,

    /// <summary>Less than or equal to the value.</summary>
    LessOrEqual,

    /// <summary>Greater than the value.</summary>
    Greater,

    /// <summary>Greater than or equal to the value.</summary>
    GreaterOrEqual,

    /// <summary>Text that contains the value, ignoring case.</summary>
    Contains,

    /// <summary>Text that starts with the value, ignoring case.</summary>
    StartsWith,

    /// <summary>Text that ends with the value, ignoring case.</summary>
    EndsWith,

    /// <summary>One of several values.</summary>
    In,

    /// <summary>The value is missing.</summary>
    IsNull,

    /// <summary>The value is present.</summary>
    IsNotNull,
}

/// <summary>A condition on rows. The same condition runs in EF Core, in SQL and in memory.</summary>
public abstract record Filter
{
    /// <summary>Combines conditions that must all hold. Null entries are skipped.</summary>
    public static Filter? All(params IEnumerable<Filter?> filters) => Combine(filters, any: false);

    /// <summary>Combines conditions of which at least one must hold. Null entries are skipped.</summary>
    public static Filter? Any(params IEnumerable<Filter?> filters) => Combine(filters, any: true);

    /// <summary>A condition that no row meets.</summary>
    public static Filter Never { get; } = new FilterGroup(true, []);

    /// <summary>Compares the value at a path.</summary>
    public static Filter Where(string path, FilterOperator op, object? value = null) => new FilterCondition(path, op, value);

    /// <summary>Turns an expression such as o => o.Total > 10 into a condition.</summary>
    public static Filter From<T>(Expression<Func<T, bool>> expression) => FilterTranslator.Translate(expression);

    /// <summary>The paths that the condition reads.</summary>
    public abstract IEnumerable<string> Paths { get; }

    /// <summary>Checks the condition against values in memory.</summary>
    /// <param name="read">Returns the value at a path.</param>
    public abstract bool Matches(Func<string, object?> read);

    private static Filter? Combine(IEnumerable<Filter?> filters, bool any)
    {
        var parts = filters.OfType<Filter>().ToList();
        return parts.Count switch { 0 => null, 1 => parts[0], _ => new FilterGroup(any, parts) };
    }
}

/// <summary>Compares the value at a path.</summary>
/// <param name="Path">The path of the value.</param>
/// <param name="Operator">How to compare.</param>
/// <param name="Value">The value, or a list of values for <see cref="FilterOperator.In"/>.</param>
public sealed record FilterCondition(string Path, FilterOperator Operator, object? Value) : Filter
{
    /// <inheritdoc />
    public override IEnumerable<string> Paths => [Path];

    /// <inheritdoc />
    public override bool Matches(Func<string, object?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var actual = read(Path);
        return Operator switch
        {
            FilterOperator.IsNull => actual is null,
            FilterOperator.IsNotNull => actual is not null,
            FilterOperator.Equal => Compare(actual, Value) == 0,
            FilterOperator.NotEqual => Compare(actual, Value) != 0,
            FilterOperator.In => Value is IEnumerable values && values.Cast<object?>().Any(value => Compare(actual, value) == 0),
            FilterOperator.Contains => Text(actual, (text, value) => text.Contains(value, StringComparison.OrdinalIgnoreCase)),
            FilterOperator.StartsWith => Text(actual, (text, value) => text.StartsWith(value, StringComparison.OrdinalIgnoreCase)),
            FilterOperator.EndsWith => Text(actual, (text, value) => text.EndsWith(value, StringComparison.OrdinalIgnoreCase)),
            _ when actual is null || Value is null => false,
            FilterOperator.Less => Compare(actual, Value) < 0,
            FilterOperator.LessOrEqual => Compare(actual, Value) <= 0,
            FilterOperator.Greater => Compare(actual, Value) > 0,
            _ => Compare(actual, Value) >= 0,
        };
    }

    private bool Text(object? actual, Func<string, string, bool> test) =>
        actual is string text && Value is string value && test(text, value);

    private static int Compare(object? left, object? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null ? 0 : left is null ? -1 : 1;
        }

        if (left.GetType() != right.GetType())
        {
            if (left is Enum || right is Enum)
            {
                return string.CompareOrdinal(left.ToString(), right.ToString());
            }

            right = Convert.ChangeType(right, left.GetType(), System.Globalization.CultureInfo.InvariantCulture);
        }

        return left is string text ? string.CompareOrdinal(text, (string)right) : Comparer.Default.Compare(left, right);
    }
}

/// <summary>Several conditions joined by "and" or "or".</summary>
/// <param name="IsAny">True for "or", false for "and".</param>
/// <param name="Items">The conditions. An empty "or" matches nothing and an empty "and" matches everything.</param>
public sealed record FilterGroup(bool IsAny, IReadOnlyList<Filter> Items) : Filter
{
    /// <inheritdoc />
    public override IEnumerable<string> Paths => Items.SelectMany(item => item.Paths);

    /// <inheritdoc />
    public override bool Matches(Func<string, object?> read) =>
        IsAny ? Items.Any(item => item.Matches(read)) : Items.All(item => item.Matches(read));
}

/// <summary>Turns a condition around.</summary>
/// <param name="Inner">The condition that must not hold.</param>
public sealed record FilterNot(Filter Inner) : Filter
{
    /// <inheritdoc />
    public override IEnumerable<string> Paths => Inner.Paths;

    /// <inheritdoc />
    public override bool Matches(Func<string, object?> read) => !Inner.Matches(read);
}

/// <summary>Matches rows that have at least one linked row.</summary>
/// <param name="Navigation">A one-to-many or many-to-many link.</param>
/// <param name="Inner">A condition on the linked row.</param>
public sealed record FilterLinked(string Navigation, Filter? Inner) : Filter
{
    /// <inheritdoc />
    public override IEnumerable<string> Paths => [];

    /// <inheritdoc />
    public override bool Matches(Func<string, object?> read) => throw new NotSupportedException(
        $"A rule on the linked rows of '{Navigation}' can limit a list, but it cannot be checked on a single record.");
}

/// <summary>Turns C# conditions into filters.</summary>
internal static class FilterTranslator
{
    public static Filter Translate(LambdaExpression expression) => new Visitor(expression.Parameters[0]).Visit(expression.Body);

    private sealed class Visitor(ParameterExpression parameter)
    {
        public Filter Visit(Expression node)
        {
            switch (node)
            {
                case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And } and:
                    return new FilterGroup(false, [Visit(and.Left), Visit(and.Right)]);
                case BinaryExpression { NodeType: ExpressionType.OrElse or ExpressionType.Or } or:
                    return new FilterGroup(true, [Visit(or.Left), Visit(or.Right)]);
                case UnaryExpression { NodeType: ExpressionType.Not } not:
                    return new FilterNot(Visit(not.Operand));
                case UnaryExpression { NodeType: ExpressionType.Convert } convert:
                    return Visit(convert.Operand);
                case BinaryExpression comparison when Operator(comparison.NodeType) is { } op:
                    return Compare(comparison, op);
                case MethodCallExpression call when Call(call) is { } filter:
                    return filter;
                case MemberExpression { Member.Name: "HasValue" } member when DataPath.TryRead(member.Expression!, parameter) is { } path:
                    return new FilterCondition(path, FilterOperator.IsNotNull, null);
            }

            if (node.Type == typeof(bool))
            {
                if (DataPath.TryRead(node, parameter) is { Length: > 0 } flag)
                {
                    return new FilterCondition(flag, FilterOperator.Equal, true);
                }

                if (!UsesParameter(node))
                {
                    return new FilterGroup(!(bool)Value(node)!, []);
                }
            }

            throw Unsupported(node);
        }

        private Filter Compare(BinaryExpression node, FilterOperator op)
        {
            var (left, right) = (node.Left, node.Right);
            if (DataPath.TryRead(left, parameter) is not { Length: > 0 } path)
            {
                path = DataPath.TryRead(right, parameter) is { Length: > 0 } other ? other : throw Unsupported(node);
                (left, right) = (right, left);
                op = op switch
                {
                    FilterOperator.Less => FilterOperator.Greater,
                    FilterOperator.LessOrEqual => FilterOperator.GreaterOrEqual,
                    FilterOperator.Greater => FilterOperator.Less,
                    FilterOperator.GreaterOrEqual => FilterOperator.LessOrEqual,
                    _ => op,
                };
            }

            if (UsesParameter(right))
            {
                throw Unsupported(node);
            }

            var value = Value(right);

            // The compiler turns enum comparisons into number comparisons.
            var type = Nullable.GetUnderlyingType(Unwrap(left).Type) ?? Unwrap(left).Type;
            if (type.IsEnum && value is not null and not Enum)
            {
                value = Enum.ToObject(type, value);
            }

            return (op, value) switch
            {
                (FilterOperator.Equal, null) => new FilterCondition(path, FilterOperator.IsNull, null),
                (FilterOperator.NotEqual, null) => new FilterCondition(path, FilterOperator.IsNotNull, null),
                _ => new FilterCondition(path, op, value),
            };
        }

        private Filter? Call(MethodCallExpression call)
        {
            if (call.Object is not null && call.Method.DeclaringType == typeof(string)
                && DataPath.TryRead(call.Object, parameter) is { } path && !call.Arguments.Any(UsesParameter))
            {
                FilterOperator? op = call.Method.Name switch
                {
                    nameof(string.Contains) => FilterOperator.Contains,
                    nameof(string.StartsWith) => FilterOperator.StartsWith,
                    nameof(string.EndsWith) => FilterOperator.EndsWith,
                    nameof(string.Equals) => FilterOperator.Equal,
                    _ => null,
                };
                return op is null ? null : new FilterCondition(path, op.Value, Value(call.Arguments[0])?.ToString());
            }

            // list.Contains(o.Status), as a list method, an extension method or a span method.
            if (call.Method.Name == "Contains")
            {
                var source = Unwrap(call.Object ?? call.Arguments[0]);
                var item = call.Object is null ? call.Arguments[1] : call.Arguments[0];
                if (source is MethodCallExpression { Method.Name: "op_Implicit" } span)
                {
                    source = span.Arguments[0];
                }

                if (!UsesParameter(source) && DataPath.TryRead(item, parameter) is { } itemPath && Value(source) is IEnumerable values)
                {
                    return new FilterCondition(itemPath, FilterOperator.In, values.Cast<object?>().ToList());
                }
            }

            if (call.Method.Name == "Any" && call.Method.DeclaringType == typeof(Enumerable)
                && DataPath.TryRead(call.Arguments[0], parameter) is { Length: > 0 } navigation)
            {
                return new FilterLinked(navigation, call.Arguments.Count == 1 ? null : Translate((LambdaExpression)call.Arguments[1]));
            }

            return null;
        }

        private bool UsesParameter(Expression node)
        {
            var finder = new ParameterFinder(parameter);
            finder.Visit(node);
            return finder.Found;
        }

        private static Expression Unwrap(Expression node) =>
            node is UnaryExpression { NodeType: ExpressionType.Convert } convert ? Unwrap(convert.Operand) : node;

        private static object? Value(Expression node) => node is ConstantExpression constant
            ? constant.Value
            : Expression.Lambda<Func<object?>>(Expression.Convert(node, typeof(object))).Compile(preferInterpretation: true)();

        private static FilterOperator? Operator(ExpressionType type) => type switch
        {
            ExpressionType.Equal => FilterOperator.Equal,
            ExpressionType.NotEqual => FilterOperator.NotEqual,
            ExpressionType.LessThan => FilterOperator.Less,
            ExpressionType.LessThanOrEqual => FilterOperator.LessOrEqual,
            ExpressionType.GreaterThan => FilterOperator.Greater,
            ExpressionType.GreaterThanOrEqual => FilterOperator.GreaterOrEqual,
            _ => null,
        };

        private static KalvatoConfigurationException Unsupported(Expression node) => new(
            $"Kalvato cannot turn '{node}' into a filter. Compare a property with a value, combine conditions with && and ||, " +
            "or use Contains, StartsWith, EndsWith and Any.");
    }

    private sealed class ParameterFinder(ParameterExpression parameter) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= node == parameter;
            return node;
        }
    }
}
