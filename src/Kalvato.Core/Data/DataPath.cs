using System.Linq.Expressions;

namespace Kalvato.Data;

/// <summary>A path from an entity to a value, such as "Number", "Customer.Name" or "Lines.Count".</summary>
public sealed class DataPath
{
    private DataPath(string text, IReadOnlyList<NavigationModel> navigations, PropertyModel? property, NavigationModel? counted)
    {
        Text = text;
        Navigations = navigations;
        Property = property;
        Counted = counted;
    }

    /// <summary>The path with the exact names of the model.</summary>
    public string Text { get; }

    /// <summary>The links to follow, each pointing to one row.</summary>
    public IReadOnlyList<NavigationModel> Navigations { get; }

    /// <summary>The value at the end. Null when the path counts linked rows.</summary>
    public PropertyModel? Property { get; }

    /// <summary>The link whose rows are counted.</summary>
    public NavigationModel? Counted { get; }

    /// <summary>The .NET type of the value, without Nullable.</summary>
    public Type Type => Property?.Type ?? typeof(int);

    /// <summary>The entity that holds the value.</summary>
    public EntityModel Owner(EntityModel root) => Navigations.Count == 0 ? root : Navigations[^1].Target;

    /// <summary>Resolves a path, or returns null when any part is unknown.</summary>
    public static DataPath? TryResolve(EntityModel entity, string path)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(path);

        var parts = path.Split('.');
        var navigations = new List<NavigationModel>();
        var names = new List<string>();
        var current = entity;
        for (var index = 0; index < parts.Length - 1; index++)
        {
            if (current.FindNavigation(parts[index]) is not { } navigation)
            {
                return null;
            }

            names.Add(navigation.Name);
            if (navigation.Kind == NavigationKind.Reference)
            {
                navigations.Add(navigation);
                current = navigation.Target;
                continue;
            }

            return index == parts.Length - 2 && parts[^1].Equals("Count", StringComparison.OrdinalIgnoreCase)
                ? new DataPath(string.Join('.', [.. names, "Count"]), navigations, null, navigation)
                : null;
        }

        return current.FindProperty(parts[^1]) is { } property
            ? new DataPath(string.Join('.', [.. names, property.Name]), navigations, property, null)
            : null;
    }

    /// <summary>Resolves a path, or throws an error that names the unknown part.</summary>
    public static DataPath Resolve(EntityModel entity, string path) =>
        TryResolve(entity, path) ?? throw new KalvatoConfigurationException(
            $"'{path}' was not found on {entity.Name}. Known values: {string.Join(", ", entity.Properties.Select(p => p.Name))}. " +
            $"Known links: {string.Join(", ", entity.Navigations.Select(n => n.Name))}.");

    /// <summary>Reads the path out of an expression such as o => o.Customer.Name.</summary>
    public static string FromExpression(LambdaExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return TryRead(expression.Body, expression.Parameters[0]) is { Length: > 0 } path
            ? path
            : throw new KalvatoConfigurationException($"'{expression}' is not a simple path. Use something like o => o.Customer.Name.");
    }

    internal static string? TryRead(Expression body, ParameterExpression parameter)
    {
        var names = new Stack<string>();
        var current = body;
        while (true)
        {
            switch (current)
            {
                case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } unary:
                    current = unary.Operand;
                    break;

                // Nullable<T>.Value has no meaning in a path.
                case MemberExpression { Expression: { } inner, Member.Name: "Value" } when Nullable.GetUnderlyingType(inner.Type) is not null:
                    current = inner;
                    break;
                case MemberExpression { Expression: { } inner } member:
                    names.Push(member.Member.Name);
                    current = inner;
                    break;

                // o.Lines.Count()
                case MethodCallExpression { Method.Name: "Count", Arguments: [var source] } call when call.Method.DeclaringType == typeof(Enumerable):
                    names.Push("Count");
                    current = source;
                    break;
                default:
                    return current == parameter ? string.Join('.', names) : null;
            }
        }
    }
}
