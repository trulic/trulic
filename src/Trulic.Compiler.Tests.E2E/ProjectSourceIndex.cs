using System.Collections.Frozen;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

internal sealed class ProjectSourceIndex
{
    private readonly Lazy<FrozenDictionary<string, ImmutableArray<string>>> _sources;

    public ProjectSourceIndex(
        IReadOnlyList<string> files,
        Func<string, CompilationUnitSyntax> parseFile)
    {
        var population = files.ToArray();
        _sources = new(() => Build(population, parseFile),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string SourceOf(string name)
    {
        ImmutableArray<string> matches = _sources.Value.TryGetValue(name, out var paths) ? paths : [];
        return matches.Length == 1
            ? matches[0]
            : throw new InvalidOperationException(
                $"{matches.Length} compiled file(s) of this project declare a type named "
                + $"'{name}'. The reader surface reads exactly one.");
    }

    private static FrozenDictionary<string, ImmutableArray<string>> Build(
        IReadOnlyList<string> files,
        Func<string, CompilationUnitSyntax> parseFile)
    {
        var sources = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var path in files)
        {
            var names = parseFile(path).DescendantNodes()
                .OfType<BaseTypeDeclarationSyntax>()
                .Select(declaration => declaration.Identifier.ValueText)
                .Distinct(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (!sources.TryGetValue(name, out var paths))
                {
                    paths = [];
                    sources.Add(name, paths);
                }
                paths.Add(path);
            }
        }
        return sources.ToFrozenDictionary(
            entry => entry.Key, entry => entry.Value.ToImmutableArray(), StringComparer.Ordinal);
    }
}
