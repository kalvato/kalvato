using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Kalvato.Data.Tests;

/// <summary>
/// Compares what the packages offer with the lists in the folder PublicApi. A change that breaks apps must not happen by accident.
/// After a change on purpose, run the tests once with KALVATO_WRITE_API=1 and commit the new lists.
/// </summary>
public sealed class PublicApiTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<Type, string> Short = new()
    {
        [typeof(void)] = "void",
        [typeof(string)] = "string",
        [typeof(int)] = "int",
        [typeof(long)] = "long",
        [typeof(bool)] = "bool",
        [typeof(object)] = "object",
        [typeof(double)] = "double",
        [typeof(decimal)] = "decimal",
        [typeof(byte)] = "byte",
        [typeof(char)] = "char",
    };

    [Theory]
    [InlineData("Kalvato.Core")]
    [InlineData("Kalvato.AspNetCore")]
    [InlineData("Kalvato.EntityFrameworkCore")]
    [InlineData("Kalvato.Sql")]
    [InlineData("Kalvato.Identity")]
    [InlineData("Kalvato.Mcp")]
    [InlineData("Kalvato.MongoDB")]
    [InlineData("Kalvato.Ask")]
    [InlineData("Kalvato.Testing")]
    public async Task Public_types_and_members_are_the_known_ones(string name)
    {
        var now = Describe(Assembly.Load(name));
        var file = Path.Combine(Project(), "PublicApi", name + ".txt");
        if (Environment.GetEnvironmentVariable("KALVATO_WRITE_API") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, now, TestContext.Current.CancellationToken);
        }

        var known = (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n").Split('\n');
        var lines = now.Split('\n');
        Assert.True(known.SequenceEqual(lines), $"The public API of {name} changed.\nGone: {string.Join("\n  ", known.Except(lines))}\nNew: {string.Join("\n  ", lines.Except(known))}");
    }

    /// <summary>The folder of this project, above bin. The path of the source file is not known in a build on GitHub.</summary>
    private static string Project()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Kalvato.Data.Tests.csproj")))
        {
            folder = folder.Parent ?? throw new DirectoryNotFoundException("The folder of the project was not found.");
        }

        return folder.FullName;
    }

    private static string Describe(Assembly assembly)
    {
        var text = new StringBuilder();
        foreach (var type in assembly.GetExportedTypes().OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            var kind = type.IsEnum ? "enum" : type.IsInterface ? "interface" : type.IsValueType ? "struct" : typeof(Delegate).IsAssignableFrom(type) ? "delegate" : "class";
            var parents = type.IsEnum || kind == "delegate" ? [] : new[] { type.BaseType }.Where(item => item is not null && item != typeof(object) && item != typeof(ValueType)).Concat(type.GetInterfaces().OrderBy(Name, StringComparer.Ordinal)).Select(item => Name(item!)).ToList();
            text.Append(type is { IsAbstract: true, IsSealed: true } ? "static " : type is { IsAbstract: true, IsInterface: false } ? "abstract " : type is { IsSealed: true, IsClass: true } ? "sealed " : "")
                .Append(kind).Append(' ').Append(type.Namespace).Append('.').Append(Name(type)).Append(parents.Count == 0 ? "" : " : " + string.Join(", ", parents)).Append('\n');
            foreach (var line in Members(type).Order(StringComparer.Ordinal))
            {
                text.Append("  ").Append(line).Append('\n');
            }
        }

        return text.ToString();
    }

    private static IEnumerable<string> Members(Type type)
    {
        if (type.IsEnum)
        {
            return Enum.GetNames(type).Select(name => $"{name} = {Convert.ToInt64(Enum.Parse(type, name), System.Globalization.CultureInfo.InvariantCulture)}");
        }

        return type.GetMembers(All).Select(member => member switch
        {
            // What the compiler adds to a record is not worth a line.
            _ when member.IsDefined(typeof(CompilerGeneratedAttribute)) && member is not FieldInfo => null,
            ConstructorInfo made when IsOpen(made) => $"new({Parameters(made)})",
            MethodInfo method when IsOpen(method) && (!method.IsSpecialName || method.Name.StartsWith("op_", StringComparison.Ordinal)) =>
                $"{Kind(method)}{Name(method.ReturnType)} {method.Name}{(method.IsGenericMethod ? $"<{string.Join(", ", method.GetGenericArguments().Select(Name))}>" : "")}({Parameters(method)})",
            PropertyInfo property when (property.GetMethod ?? property.SetMethod) is { } main && IsOpen(main) =>
                $"{Kind(main)}{Name(property.PropertyType)} {property.Name} {{ {(property.GetMethod is { } get && IsOpen(get) ? "get; " : "")}{(property.SetMethod is { } set && IsOpen(set) ? IsInit(set) ? "init; " : "set; " : "")}}}",
            EventInfo happens when IsOpen(happens.AddMethod!) => $"event {Name(happens.EventHandlerType!)} {happens.Name}",
            FieldInfo { IsPublic: true } field => $"{(field.IsStatic ? "static " : "")}{Name(field.FieldType)} {field.Name}",
            _ => null,
        }).OfType<string>();
    }

    private static bool IsOpen(MethodBase method) => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

    private static bool IsInit(MethodInfo set) => set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));

    private static string Kind(MethodInfo method) => (method.IsPublic ? "" : "protected ") + (method.IsStatic ? "static " : method.IsAbstract ? "abstract " : method is { IsVirtual: true, IsFinal: false } ? "virtual " : "");

    private static string Parameters(MethodBase method) => string.Join(", ", method.GetParameters().Select(item => $"{Name(item.ParameterType)} {item.Name}{(item.HasDefaultValue ? " = " + (item.DefaultValue ?? "null") : "")}"));

    private static string Name(Type type)
    {
        if (Short.TryGetValue(type, out var known))
        {
            return known;
        }

        if (type.IsArray)
        {
            return Name(type.GetElementType()!) + "[]";
        }

        if (type.IsByRef)
        {
            return "ref " + Name(type.GetElementType()!);
        }

        if (Nullable.GetUnderlyingType(type) is { } inner)
        {
            return Name(inner) + "?";
        }

        var name = type.Name.Split('`')[0];
        return type.IsGenericType ? $"{name}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>" : type is { IsNested: true, IsGenericParameter: false } ? $"{Name(type.DeclaringType!)}.{name}" : name;
    }
}
