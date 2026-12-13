using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal static class GenericParameterEmission
{
    private static readonly string[] RecordMembers =
    [
        "EqualityContract", "Equals", "GetHashCode", "ToString", "PrintMembers", "Deconstruct",
    ];

    internal static IReadOnlyDictionary<string, string> For(Hir.BoundRecordDecl decl, bool emitsParsers) =>
        Allocate(decl.TypeParameters, [.. decl.Fields.Select(field => field.Name)], [.. decl.Examples.Select(example => example.Name)],
            decl.Checks.Length > 0, emitsParsers);

    internal static IReadOnlyDictionary<string, string> For(ShapeDecl decl, bool emitsParsers) =>
        Allocate(decl.TypeParams, [.. decl.Fields.Select(field => field.Name)], [.. decl.Examples.Select(example => example.Name)],
            decl.Checks.Count > 0, emitsParsers);

    internal static IReadOnlyDictionary<string, string> For(EntityDecl decl, bool emitsParsers) =>
        Allocate(decl.TypeParams, [.. decl.Fields.Select(field => field.Name)], [.. decl.Examples.Select(example => example.Name)],
            decl.Checks.Count > 0, emitsParsers);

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
        IReadOnlyList<string> typeParameters,
        IReadOnlyList<string> fields,
        IReadOnlyList<string> examples,
        bool emitsValidation,
        bool emitsParsers)
    {
        var memberNames = new HashSet<string>(RecordMembers, StringComparer.Ordinal);
        memberNames.UnionWith(fields);
        memberNames.UnionWith(examples);
        if (emitsValidation) memberNames.Add("Create");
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
