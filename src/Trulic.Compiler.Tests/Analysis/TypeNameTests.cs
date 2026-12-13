using System.Collections;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A bound type's <see cref="BoundType.Name"/> spells the type as its Ast node did, so a diagnostic,
/// a generated name or a hash that moves from the node to the name keeps its text.</summary>
public class TypeNameTests
{
    [Fact]
    public void Every_bound_type_of_the_corpus_spells_its_name_as_its_ast_type()
    {
        var failures = new SortedSet<string>(StringComparer.Ordinal);
        var checkedTypes = new HashSet<BoundType>(ReferenceEqualityComparer.Instance);
        var modules = 0;
        foreach (var (name, sources) in CorpusGroups())
        {
            var parsed = sources.Select(source => TrulicParser.TryParseWithTree(source).Module)
                .OfType<ModuleDecl>().ToList();
            if (parsed.Count == 0)
                continue;
            var hir = SemanticAnalyzer.Analyze(parsed).Hir;
            modules += hir.Count;
            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var module in hir)
                foreach (var type in BoundTypesIn(module, visited))
                    Check(type);

            void Check(BoundType type)
            {
                if (!checkedTypes.Add(type))
                    return;
                if (type.Name != TypeName.Of(type.Type) || type.Name.Format() != type.Type.Format())
                    failures.Add($"{name}: {type.Name.Format()} is spelled {type.Type.Format()}");
                foreach (var argument in type.TypeArguments)
                    Check(argument);
            }
        }
        Assert.True(modules > 200, $"only {modules} modules");
        Assert.True(checkedTypes.Count > 10000, $"only {checkedTypes.Count} bound types");
        Assert.Empty(failures);
    }

    [Fact]
    public void A_type_name_is_equal_to_the_same_spelling_written_elsewhere()
    {
        var here = TypeName.Of(Written("Map<String, List<Integer>>", new SourceLocation(1, 1)));
        var there = TypeName.Of(Written("Map<String, List<Integer>>", new SourceLocation(9, 4)));
        var other = TypeName.Of(Written("Map<String, List<Decimal>>", new SourceLocation(1, 1)));

        Assert.Equal(here, there);
        Assert.Equal(here.GetHashCode(), there.GetHashCode());
        Assert.NotEqual(here, other);
        Assert.Equal("Map<String, List<Integer>>", here.Format());
    }

    private static TypeRef Written(string spelled, SourceLocation at)
    {
        var function = (FunctionDecl)TrulicParser.Parse(
            $"module M\n\npure F(x: {spelled}): Boolean {{\n  return true;\n}}\n").Declarations.Single();
        return Relocated(function.Params.Single().Type, at);
    }

    private static TypeRef Relocated(TypeRef type, SourceLocation at) =>
        new(type.Name, [.. type.TypeArgs.Select(argument => Relocated(argument, at))], at);

    /// <summary>The corpus with the <c>.trulic</c> files of one folder analyzed together, so their imports
    /// resolve, and each Markdown snippet alone.</summary>
    private static IEnumerable<(string Name, IReadOnlyList<string> Sources)> CorpusGroups() =>
        SyntaxTreeTests.Corpus()
            .GroupBy(entry => entry.Name.Contains('#') ? entry.Name : Path.GetDirectoryName(entry.Name) ?? "")
            .Select(group => (group.Key, (IReadOnlyList<string>)[.. group.Select(entry => entry.Source)]));

    /// <summary>Every bound type a property of the typed IR holds, found by walking its records.</summary>
    private static IEnumerable<BoundType> BoundTypesIn(object root, HashSet<object> visited)
    {
        var pending = new Stack<object>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is BoundType type)
            {
                yield return type;
                continue;
            }
            if (!visited.Add(current))
                continue;
            if (current is IEnumerable sequence and not string)
            {
                foreach (var item in sequence)
                    if (item is not null && Walked(item.GetType()))
                        pending.Push(item);
                continue;
            }
            foreach (var property in current.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0 || !Walked(property.PropertyType))
                    continue;
                if (property.GetValue(current) is { } value)
                    pending.Push(value);
            }
        }
    }

    private static bool Walked(Type type) =>
        type == typeof(BoundType)
        || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) && type.GetGenericArguments().Any(Walked)
        || type.Namespace == typeof(BoundNode).Namespace && !type.IsEnum && !type.IsPrimitive
        || type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type)
            && (type.IsArray ? Walked(type.GetElementType()!) : type.GetGenericArguments().Any(Walked));
}
