using Kalvato.Data;

namespace Kalvato.Resources;

/// <summary>
/// Lines up plain classes with tables that were read from the database, so that o => o.Customer.Name and enums work without EF Core.
/// </summary>
internal static class ClassMap
{
    public static void Apply(DataModel model, EntityModel entity, Type type) => Apply(model, entity, type, []);

    private static void Apply(DataModel model, EntityModel entity, Type type, HashSet<Type> done)
    {
        if (entity.ClrType is not null || !done.Add(type))
        {
            return;
        }

        foreach (var member in type.GetProperties())
        {
            var memberType = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
            if (entity.FindProperty(member.Name) is { } property)
            {
                // The class says that a number or text column holds an enum.
                if (memberType.IsEnum && property.EnumValues is null && !property.Type.IsEnum)
                {
                    property.StoreType = property.Type;
                    property.Type = memberType;
                }
                else if (property.IsLoose && property.Type != memberType && IsScalar(memberType))
                {
                    property.Type = memberType;
                }

                continue;
            }

            // A document inside a document has a class of its own, but no table.
            if (entity.FindNavigation(member.Name) is { IsOwned: true } part)
            {
                Apply(model, part.Target, memberType, done);
                continue;
            }

            var isList = memberType != typeof(string) && memberType.IsGenericType && typeof(System.Collections.IEnumerable).IsAssignableFrom(memberType);
            var target = isList ? memberType.GetGenericArguments()[0] : memberType;
            if (!target.IsClass || target == typeof(string) || FindTable(model, target) is not { } targetEntity)
            {
                continue;
            }

            if (entity.FindNavigation(member.Name) is null)
            {
                var candidates = entity.Navigations.Where(n => n.Target == targetEntity && (n.Kind != NavigationKind.Reference) == isList).ToList();
                if (candidates.Count == 1)
                {
                    entity.RenameNavigation(candidates[0], member.Name);
                }
            }

            Apply(model, targetEntity, target, done);
        }
    }

    private static bool IsScalar(Type type) => type.IsPrimitive || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid) || type == typeof(byte[])
        || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan);

    public static EntityModel? FindTable(DataModel model, Type type) => model.Find(type.Name) ?? model.Find(Names.Singular(type.Name));
}
