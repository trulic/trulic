using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>Allocates emitted generic parameter names without changing source-facing names.</summary>
internal static class GenericParameterEmission
{
    private static readonly string[] RecordMembers =
    [
        "EqualityContract", "Equals", "GetHashCode", "ToString", "PrintMembers", "Deconstruct",
    ];

    internal static IReadOnlyDictionary<string, string> For(ShapeDecl decl, bool emitsParsers) =>
        Allocate(decl.Name, decl.TypeParams, decl.Fields, decl.Examples, decl.Checks.Count > 0,
            emitsParsers, emitsComparison: true);

    internal static IReadOnlyDictionary<string, string> For(EntityDecl decl, bool emitsParsers) =>
        Allocate(decl.Name, decl.TypeParams, decl.Fields, decl.Examples, decl.Checks.Count > 0,
            emitsParsers, emitsComparison: false);

    internal static string TypeParameterList(
        IReadOnlyList<string> sourceNames,
        IReadOnlyDictionary<string, string> emittedNames) =>
        sourceNames.Count == 0
            ? string.Empty
            : $"<{string.Join(", ", sourceNames.Select(name => Emitted(emittedNames, name)))}>";

    internal static string? Substitute(
        IReadOnlyDictionary<string, string> emittedNames,
        string sourceName) =>
        emittedNames.TryGetValue(sourceName, out var emitted) ? emitted : null;

    internal static string Emitted(
        IReadOnlyDictionary<string, string> emittedNames,
        string sourceName) =>
        emittedNames.TryGetValue(sourceName, out var emitted) ? emitted : sourceName;

    private static Dictionary<string, string> Allocate(
        string declarationName,
        IReadOnlyList<string> typeParameters,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<ExampleBlock> examples,
        bool emitsValidation,
        bool emitsParsers,
        bool emitsComparison)
    {
        var memberNames = new HashSet<string>(RecordMembers, StringComparer.Ordinal)
        {
            declarationName,
        };
        memberNames.UnionWith(fields.Select(field => field.Name));
        memberNames.UnionWith(examples.Select(example => example.Name));
        if (emitsValidation) memberNames.Add("Validate");
        if (emitsComparison) memberNames.Add("CompareTo");
        if (emitsParsers)
        {
            memberNames.Add("Parse");
            memberNames.Add("ParseDraft");
            memberNames.Add("ParseAt");
        }

        var claimed = new HashSet<string>(memberNames, StringComparer.Ordinal);
        claimed.UnionWith(typeParameters);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in typeParameters)
        {
            if (!memberNames.Contains(source))
            {
                result[source] = source;
                continue;
            }

            var candidate = "__" + source;
            var suffix = 2;
            while (!claimed.Add(candidate))
                candidate = "__" + source + suffix++;
            result[source] = candidate;
        }
        return result;
    }
}
