using System.Linq.Expressions;
using System.Reflection;
using Kalvato.Data;
using Kalvato.Languages;
using Microsoft.EntityFrameworkCore;

namespace Kalvato.EntityFrameworkCore;

/// <summary>Turns paths and filters into LINQ expressions that EF Core can translate.</summary>
internal static class EfExpressions
{
    private static readonly MethodInfo PropertyMethod = typeof(EF).GetMethod(nameof(EF.Property))!;

    /// <summary>Follows a path from a row to a value.</summary>
    public static Expression Path(Expression row, DataPath path)
    {
        var current = path.Navigations.Aggregate(row, (value, navigation) => Member(value, navigation.Name, navigation.Target.ClrType!));
        return path.Counted is { } counted
            ? Expression.Call(typeof(Enumerable), nameof(Enumerable.Count), [counted.Target.ClrType!], Collection(current, counted))
            : Value(current, path.Property!);
    }

    public static Expression Value(Expression row, PropertyModel property) =>
        Member(row, property.Name, property.IsNullable && property.Type.IsValueType ? typeof(Nullable<>).MakeGenericType(property.Type) : property.Type);

    public static Expression Collection(Expression row, NavigationModel navigation) =>
        Member(row, navigation.Name, typeof(IEnumerable<>).MakeGenericType(navigation.Target.ClrType!));

    /// <summary>Boxes a value. Going through Nullable keeps a missing linked row from failing.</summary>
    public static Expression Box(Expression value) => Expression.Convert(
        value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null ? Expression.Convert(value, typeof(Nullable<>).MakeGenericType(value.Type)) : value,
        typeof(object));

    public static Expression Filter(Expression row, EntityModel entity, Filter filter, bool ignoreCase) => filter switch
    {
        FilterGroup { Items.Count: 0 } group => Expression.Constant(!group.IsAny),
        FilterGroup group => group.Items.Select(item => Filter(row, entity, item, ignoreCase)).Aggregate(group.IsAny ? Expression.OrElse : Expression.AndAlso),
        FilterNot not => Expression.Not(Filter(row, entity, not.Inner, ignoreCase)),
        FilterLinked linked => Linked(row, entity, linked, ignoreCase),
        FilterCondition condition => Condition(row, DataPath.Resolve(entity, condition.Path), condition, ignoreCase),
        _ => throw new NotSupportedException(filter.GetType().Name),
    };

    public static LambdaExpression Lambda(EntityModel entity, Func<ParameterExpression, Expression> body)
    {
        var row = Expression.Parameter(entity.ClrType!, "e");
        return Expression.Lambda(body(row), row);
    }

    /// <summary>Wraps a value so that EF Core sends it as a parameter and can reuse the query plan.</summary>
    private static Expression Parameter(object? value, Type type)
    {
        var holder = typeof(Holder<>).MakeGenericType(type);
        return Expression.Property(Expression.Constant(Activator.CreateInstance(holder, value), holder), "Value");
    }

    private static Expression Linked(Expression row, EntityModel entity, FilterLinked linked, bool ignoreCase)
    {
        var navigation = entity.FindNavigation(linked.Navigation) ?? throw new KalvatoConfigurationException($"'{linked.Navigation}' is not a link on {entity.Name}.");
        var target = navigation.Target.ClrType!;
        var source = Collection(row, navigation);
        return linked.Inner is null
            ? Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [target], source)
            : Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [target], source, Lambda(navigation.Target, item => Filter(item, navigation.Target, linked.Inner, ignoreCase)));
    }

    private static Expression Condition(Expression row, DataPath path, FilterCondition condition, bool ignoreCase)
    {
        var value = Path(row, path);
        var nullable = value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null ? typeof(Nullable<>).MakeGenericType(value.Type) : value.Type;
        switch (condition.Operator)
        {
            case FilterOperator.IsNull:
                return Expression.Equal(Expression.Convert(value, nullable), Expression.Constant(null, nullable));
            case FilterOperator.IsNotNull:
                return Expression.NotEqual(Expression.Convert(value, nullable), Expression.Constant(null, nullable));
            case FilterOperator.In:
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(value.Type))!;
                foreach (var item in (System.Collections.IEnumerable)condition.Value!)
                {
                    list.Add(item);
                }

                return Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [value.Type], Parameter(list, list.GetType()), value);
            case FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith:
                var text = (string)condition.Value!;
                var method = typeof(string).GetMethod(condition.Operator.ToString(), [typeof(string)])!;
                return ignoreCase
                    ? Expression.Call(Expression.Call(value, nameof(string.ToLower), []), method, Parameter(text.ToLowerInvariant(), typeof(string)))
                    : Expression.Call(value, method, Parameter(text, typeof(string)));
        }

        var type = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
        var wanted = condition.Value is null || type.IsInstanceOfType(condition.Value) ? condition.Value
            : Convert.ChangeType(condition.Value, type, System.Globalization.CultureInfo.InvariantCulture);
        var right = Parameter(wanted, value.Type);
        if (condition.Operator is FilterOperator.Equal)
        {
            return Expression.Equal(value, right);
        }

        if (condition.Operator is FilterOperator.NotEqual)
        {
            return Expression.NotEqual(value, right);
        }

        var left = value;
        if (type == typeof(string))
        {
            left = Expression.Call(typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!, value, right);
            right = Expression.Constant(0);
        }
        else if (type == typeof(Guid) || type == typeof(bool))
        {
            throw KalvatoException.Invalid(Text.Get("'{name}' cannot be compared by size.", ("name", path.Text)));
        }

        return condition.Operator switch
        {
            FilterOperator.Less => Expression.LessThan(left, right),
            FilterOperator.LessOrEqual => Expression.LessThanOrEqual(left, right),
            FilterOperator.Greater => Expression.GreaterThan(left, right),
            _ => Expression.GreaterThanOrEqual(left, right),
        };
    }

    private static Expression Member(Expression row, string name, Type type)
    {
        var property = row.Type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return property is not null && property.GetMethod is not null
            ? Expression.Property(row, property)
            : Expression.Call(PropertyMethod.MakeGenericMethod(type), row, Expression.Constant(name));
    }

    private sealed class Holder<T>(T value)
    {
        public T Value { get; } = value;
    }
}
