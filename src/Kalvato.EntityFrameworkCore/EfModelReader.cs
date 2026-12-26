using Kalvato.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Kalvato.EntityFrameworkCore;

/// <summary>Describes a DbContext in the terms that Kalvato uses.</summary>
internal static class EfModelReader
{
    public static DataModel Read(IModel model)
    {
        var entities = new Dictionary<IEntityType, EntityModel>();
        foreach (var type in model.GetEntityTypes().Where(type => !type.IsOwned() && !type.HasSharedClrType && type.ClrType != typeof(Dictionary<string, object>)))
        {
            entities[type] = Create(type, type.ClrType, type.ShortName(), type.FindPrimaryKey(), type.GetComment());
        }

        foreach (var (type, entity) in entities)
        {
            foreach (var navigation in type.GetNavigations())
            {
                if (navigation.TargetEntityType.IsOwned())
                {
                    AddOwned(entity, navigation);
                }
                else if (entities.TryGetValue(navigation.TargetEntityType, out var target))
                {
                    var key = navigation.ForeignKey;
                    var holds = navigation.IsOnDependent;
                    var local = Names(holds ? key.Properties : key.PrincipalKey.Properties);
                    var remote = Names(holds ? key.PrincipalKey.Properties : key.Properties);
                    entity.AddNavigation(new NavigationModel
                    {
                        Name = navigation.Name,
                        Kind = navigation.IsCollection ? NavigationKind.Collection : NavigationKind.Reference,
                        Target = target,
                        LocalKey = local,
                        TargetKey = remote,
                        HoldsForeignKey = holds,
                        IsRequired = holds && key.IsRequired,
                        CascadesDelete = !holds && key.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.ClientCascade,
                    });
                }
            }

            foreach (var navigation in type.GetSkipNavigations().Where(n => entities.ContainsKey(n.TargetEntityType)))
            {
                var join = navigation.JoinEntityType;
                var table = StoreObjectIdentifier.Create(join, StoreObjectType.Table);
                entity.AddNavigation(new NavigationModel
                {
                    Name = navigation.Name,
                    Kind = NavigationKind.ManyToMany,
                    Target = entities[navigation.TargetEntityType],
                    LocalKey = Names(navigation.ForeignKey.PrincipalKey.Properties),
                    TargetKey = Names(navigation.Inverse.ForeignKey.PrincipalKey.Properties),
                    Join = table is null ? null : new JoinTable(
                        join.GetSchema(),
                        join.GetTableName()!,
                        [.. navigation.ForeignKey.Properties.Select(p => p.GetColumnName(table.Value)!)],
                        [.. navigation.Inverse.ForeignKey.Properties.Select(p => p.GetColumnName(table.Value)!)]),
                });
            }

            foreach (var complex in type.GetComplexProperties().Where(p => !p.IsCollection))
            {
                AddOwned(entity, complex.Name, Create(complex.ComplexType, complex.ClrType, complex.Name, null, null));
            }
        }

        return new DataModel { Entities = [.. entities.Values.OrderBy(entity => entity.Name, StringComparer.Ordinal)] };
    }

    private static void AddOwned(EntityModel entity, INavigation navigation)
    {
        if (!navigation.IsCollection)
        {
            var type = navigation.TargetEntityType;
            AddOwned(entity, navigation.Name, Create(type, type.ClrType, navigation.Name, null, null, type.FindPrimaryKey()?.Properties));
        }
    }

    private static void AddOwned(EntityModel entity, string name, EntityModel target) => entity.AddNavigation(new NavigationModel
    {
        Name = name,
        Kind = NavigationKind.Reference,
        Target = target,
        LocalKey = [],
        TargetKey = [],
        IsOwned = true,
    });

    private static IReadOnlyList<string> Names(IEnumerable<IProperty> properties) => [.. properties.Select(p => p.Name)];

    /// <summary>EF Core 11 changed the type of this list, so code compiled for EF Core 10 cannot call it directly.</summary>
    private static List<string> PropertyNames(IIndex index) =>
        [.. ((System.Collections.IEnumerable)typeof(IIndex).GetProperty("Properties")!.GetValue(index)!).Cast<IReadOnlyPropertyBase>().Select(property => property.Name)];

    private static EntityModel Create(ITypeBase type, Type clrType, string name, IKey? key, string? comment, IEnumerable<IProperty>? hidden = null)
    {
        var entity = type as IEntityType;
        var discriminator = entity?.FindDiscriminatorProperty();
        var indexes = entity?.GetIndexes().Where(index => index.GetFilter() is null || index.GetFilter()!.Contains("IS NOT NULL", StringComparison.OrdinalIgnoreCase))
            .Select(index => (index.IsUnique, Names: PropertyNames(index))).ToList() ?? [];
        return new EntityModel
        {
            Name = name,
            ClrType = clrType,
            Schema = entity?.GetSchema(),
            Table = entity?.GetTableName() ?? entity?.GetViewName(),
            Comment = comment,
            IsReadOnly = entity is not null && (key is null || entity.GetTableName() is null) && !entity.IsOwned(),
            Key = key is null ? [] : Names(key.Properties),
            Properties =
            [
                .. type.GetProperties().Where(p => (p != discriminator || !p.IsShadowProperty()) && hidden?.Contains(p) != true).Select(p =>
                {
                    var columnType = p.GetRelationalTypeMapping().StoreType;
                    return new PropertyModel
                    {
                        Name = p.Name,
                        Type = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType,
                        Column = p.GetColumnName(),
                        ColumnType = columnType,
                        EnumValues = p.ClrType == typeof(string) && columnType.StartsWith("enum(", StringComparison.OrdinalIgnoreCase) ? DatabaseValue.EnumValues(columnType) : null,
                        IsNullable = p.IsNullable,
                        IsKey = key?.Properties.Contains(p) == true,
                        IsGenerated = p.ValueGenerated != ValueGenerated.Never,
                        IsReadOnly = p.GetComputedColumnSql() is not null || (p.GetAfterSaveBehavior() != PropertySaveBehavior.Save && key?.Properties.Contains(p) != true),
                        IsConcurrencyToken = p.IsConcurrencyToken,
                        IsUnique = indexes.Exists(index => index.IsUnique && index.Names is [var only] && only == p.Name),
                        IsIndexed = indexes.Exists(index => index.Names[0] == p.Name),
                        MaxLength = p.GetMaxLength(),
                        Scale = p.GetScale(),
                        IsUtc = columnType is "timestamp with time zone" or "timestamptz",
                        Comment = p.GetComment(),
                    };
                }),
            ],
        };
    }
}
