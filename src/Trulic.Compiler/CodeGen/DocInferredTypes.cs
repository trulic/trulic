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
    private readonly Dictionary<string, ModuleAnalysis> _analyses;

    private DocInferredTypes(
        Dictionary<string, (TypedModule, IReadOnlyDictionary<SourceLocation, (AstNode, BoundType)>)> byModule,
        Dictionary<string, ModuleAnalysis>? analyses = null)
    {
        _byModule = byModule;
        _analyses = analyses ?? new Dictionary<string, ModuleAnalysis>(StringComparer.Ordinal);
    }

    /// <summary>No types: a page rendered without an analysis shows none.</summary>
    public static DocInferredTypes None { get; } = new([]);

    /// <summary>
    /// The declared error each transition rejection of <paramref name="modules"/>,
    /// a fact's among them, rejects with where the binder reads it as a value, read in the module
    /// that writes it (<see cref="DocRejections"/>). A decorating block's
    /// displayed graph holds its union's checks, so each payload is looked up
    /// by the module whose block holds it.
    /// </summary>
    internal Func<AstNode, string?> RejectionErrors(IReadOnlyList<ModuleDecl> modules)
    {
        var owners = new Dictionary<AstNode, string>(ByReference.Instance);
        foreach (var module in modules)
            foreach (var block in TransitionRejections.BlocksOf(module))
                foreach (var payload in TransitionRejections.RejectionPayloads(block)
                    .Concat(block.Entries.SelectMany(entry => entry.Clauses?.Checks.Select(check => check.RejectsExpr) ?? []))
                    .Concat(block.Handles.SelectMany(TransitionRejections.FactPayloads)))
                    if (!owners.ContainsKey(payload)) owners[payload] = module.Name;
        return payload => owners.TryGetValue(payload, out var module) && _analyses.TryGetValue(module, out var analysis)
            ? TransitionRejections.ValueErrorSpelling(payload, analysis)
            : null;
    }

    /// <summary>The error a group of facts in <paramref name="module"/>
    /// rejects into (<see cref="TransitionRejections.FactError"/>), as that
    /// module spells it, or null where the group names none or no analysis
    /// ran.</summary>
    internal string? FactErrorOf(string module, HandlesGroup group) =>
        _analyses.TryGetValue(module, out var analysis) && TransitionRejections.FactError(group, analysis) is { } error
            ? TransitionRejections.Spelling(error, analysis)
            : null;

    /// <summary>That error by its declaring module and name, for the
    /// reference graph (<see cref="CrossModuleGraph.Build"/>).</summary>
    internal (string Module, string Name)? FactErrorIdentity(string module, HandlesGroup group) =>
        _analyses.TryGetValue(module, out var analysis)
        && TransitionRejections.FactError(group, analysis) is { DeclaringModule: { } declaring } error
            ? (declaring, error.Name)
            : null;

    /// <summary>The types the analysis gave each module's values.</summary>
    public static DocInferredTypes From(AnalysisResult result)
    {
        var byModule = new Dictionary<string, (TypedModule, IReadOnlyDictionary<SourceLocation, (AstNode, BoundType)>)>(StringComparer.Ordinal);
        var byName = new Dictionary<string, ModuleAnalysis>(StringComparer.Ordinal);
        if (result.Analyses is not { } analyses) return new(byModule);
        foreach (var module in analyses.Modules)
        {
            if (byModule.ContainsKey(module.Name)) continue;
            var analysis = analyses.For(module);
            byName[module.Name] = analysis;
            byModule[module.Name] = (analysis.Typed, InferredTypes.RootValues(module, analysis.Typed));
        }
        return new(byModule, byName);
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

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
