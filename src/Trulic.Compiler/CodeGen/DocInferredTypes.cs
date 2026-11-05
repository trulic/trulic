using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The inferred type of each verify-row value and example value, for the
/// generated docs (#1241, D5). It reads the typed table, so a page shows the
/// type every other reader sees.
/// </summary>
public sealed class DocInferredTypes
{
    private readonly Dictionary<string, (TypedModule Typed, IReadOnlyDictionary<SourceLocation, (AstNode Node, BoundType Type)> Values)> _byModule;

    private DocInferredTypes(
        Dictionary<string, (TypedModule, IReadOnlyDictionary<SourceLocation, (AstNode, BoundType)>)> byModule) =>
        _byModule = byModule;

    /// <summary>No types: a page rendered without an analysis shows none.</summary>
    public static DocInferredTypes None { get; } = new([]);

    /// <summary>The types the analysis gave each module's values.</summary>
    public static DocInferredTypes From(AnalysisResult result)
    {
        var byModule = new Dictionary<string, (TypedModule, IReadOnlyDictionary<SourceLocation, (AstNode, BoundType)>)>(StringComparer.Ordinal);
        if (result.Analyses is not { } analyses) return new(byModule);
        foreach (var module in analyses.Modules)
        {
            if (byModule.ContainsKey(module.Name)) continue;
            var typed = analyses.For(module).Typed;
            byModule[module.Name] = (typed, InferredTypes.RootValues(module, typed));
        }
        return new(byModule);
    }

    /// <summary>The type of the value at <paramref name="value"/>'s place, or
    /// null where the table holds none.</summary>
    internal string? TypeOf(string module, AstNode value) =>
        Find(module, value) is { } found ? InferredTypes.Spell(found.Type) : null;

    /// <summary>The type of a value whose text does not name it, or null:
    /// the Markdown page shows only what it would otherwise hide.</summary>
    internal string? InferredOf(string module, AstNode value) =>
        Find(module, value) is { } found && !InferredTypes.SpellsItsType(Written(value), found.Node, found.Typed)
            ? InferredTypes.Spell(found.Type)
            : null;

    private (TypedModule Typed, AstNode Node, BoundType Type)? Find(string module, AstNode value) =>
        _byModule.TryGetValue(module, out var entry)
        && entry.Values.TryGetValue(Written(value).Location, out var found)
            ? (entry.Typed, found.Node, found.Type)
            : null;

    /// <summary>A row binds a capability by name (`Moment: "…"`): the value
    /// is what it binds.</summary>
    private static AstNode Written(AstNode value) => value is FieldAssignment named ? named.Value : value;
}
