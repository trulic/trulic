using System.Collections;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A bound type's <see cref="BoundType.Name"/> spells the type as its written node does, so a
/// diagnostic, a generated name or a hash that moves from the node to the name keeps its text.</summary>
public class TypeNameTests
{
    [Fact]
    public void Every_bound_type_of_the_corpus_spells_its_name_as_its_written_type()
    {
        var failures = new SortedSet<string>(StringComparer.Ordinal);
        var checkedTypes = new HashSet<BoundType>(ReferenceEqualityComparer.Instance);
        var modules = 0;
        var compared = 0;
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
            {
                var written = WrittenTypesIn(module.Syntax);
                foreach (var type in BoundTypesIn(module, visited))
                    Check(type, module.Analysis, written);
            }

            // A type at the place of a written type, and the type that node binds to, is spelled as the node.
            void Check(BoundType type, ModuleAnalysis analysis, IReadOnlyDictionary<SourceLocation, TypeReferenceSyntax> written)
            {
                if (!checkedTypes.Add(type))
                    return;
                if (written.TryGetValue(type.Location, out var node)
                    && analysis.BindType(node) is { } bound
                    && ModuleAnalysis.SameType(type, bound))
                {
                    compared++;
                    if (type.Name != TypeName.Of(node) || type.Name.Format() != node.Format())
                        failures.Add($"{name}: {type.Name.Format()} is written {node.Format()}");
                }
                foreach (var argument in type.TypeArguments)
                    Check(argument, analysis, written);
            }
        }
        Assert.True(modules > 200, $"only {modules} modules");
        Assert.True(checkedTypes.Count > 10000, $"only {checkedTypes.Count} bound types");
        Assert.True(compared > 1000, $"only {compared} bound types at a written type");
        Assert.Empty(failures);
    }

    [Fact]
    public void A_type_name_is_equal_to_the_same_spelling_written_elsewhere()
    {
        var hereSyntax = Written("Map<String, List<Integer>>", leadingNewlines: 0);
        var thereSyntax = Written("Map<String, List<Integer>>", leadingNewlines: 8);
        var otherSyntax = Written("Map<String, List<Decimal>>", leadingNewlines: 0);
        Assert.NotEqual(hereSyntax.Location, thereSyntax.Location);

        var here = TypeName.Of(hereSyntax);
        var there = TypeName.Of(thereSyntax);
        var other = TypeName.Of(otherSyntax);

        Assert.Equal(here, there);
        Assert.Equal(here.GetHashCode(), there.GetHashCode());
        Assert.NotEqual(here, other);
        Assert.Equal("Map<String, List<Integer>>", here.Format());
    }

    private static TypeReferenceSyntax Written(string spelled, int leadingNewlines)
    {
        var padding = new string('\n', leadingNewlines);
        var function = (FunctionDeclarationSyntax)TrulicParser.Parse(
            $"module M\n{padding}\npure F(x: {spelled}): Boolean {{\n  return true;\n}}\n").Declarations.Single();
        return function.Params.Single().Type!;
    }

    /// <summary>The corpus with the <c>.trulic</c> files of one folder analyzed together, so their imports
    /// resolve, and each Markdown snippet alone.</summary>
    private static IEnumerable<(string Name, IReadOnlyList<string> Sources)> CorpusGroups() =>
        SyntaxTreeTests.Corpus()
            .GroupBy(entry => entry.Name.Contains('#') ? entry.Name : Path.GetDirectoryName(entry.Name) ?? "")
            .Select(group => (group.Key, (IReadOnlyList<string>)[.. group.Select(entry => entry.Source)]));

    /// <summary>The type nodes written in <paramref name="module"/>, by where each is written.</summary>
    private static Dictionary<SourceLocation, TypeReferenceSyntax> WrittenTypesIn(ModuleDecl module)
    {
        var written = new Dictionary<SourceLocation, TypeReferenceSyntax>();
        foreach (var node in module.SyntaxTree.Root.DescendantNodes())
        {
            if (node.Kind == SyntaxKind.TypeReference && SyntaxView.Of(node) is TypeReferenceSyntax type)
                written.TryAdd(type.Location, type);
        }
        return written;
    }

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
