using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

public sealed class DocInferredTypes
{
    private readonly Dictionary<string, BoundModule> _byModule;

    private DocInferredTypes(Dictionary<string, BoundModule> byModule) => _byModule = byModule;

    public static DocInferredTypes None { get; } = new(new Dictionary<string, BoundModule>(StringComparer.Ordinal));

    internal Func<AstNode, string?> RejectionErrors(IReadOnlyList<ModuleDecl> modules)
    {
        var owners = new Dictionary<AstNode, string>(ByReference.Instance);
        foreach (var module in modules)
            foreach (var block in TransitionRejections.BlocksOf(module))
                foreach (var payload in TransitionRejections.RejectionPayloads(block)
                    .Concat(block.Entries.SelectMany(entry => entry.Clauses?.Checks.Select(check => check.RejectsExpr) ?? []))
                    .Concat(block.Handles.SelectMany(TransitionRejections.FactPayloads)))
                    if (!owners.ContainsKey(payload)) owners[payload] = module.Name;
        return payload => owners.TryGetValue(payload, out var module) && _byModule.TryGetValue(module, out var bound)
            ? TransitionRejections.ValueErrorSpelling(payload, bound.Analysis)
            : null;
    }

    internal string? FactErrorOf(string module, HandlesGroup group) =>
        _byModule.TryGetValue(module, out var bound) && TransitionRejections.FactError(group, bound.Analysis) is { } error
            ? TransitionRejections.Spelling(error, bound.Analysis)
            : null;

    public static DocInferredTypes From(AnalysisResult result) =>
        result is null ? throw new ArgumentNullException(nameof(result)) : From(result.Hir);

    internal static DocInferredTypes From(IReadOnlyList<BoundModule> modules)
    {
        var byModule = new Dictionary<string, BoundModule>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (!byModule.ContainsKey(module.Name))
                byModule[module.Name] = module;
        return new(byModule);
    }

    internal string? TypeOf(string module, AstNode value) =>
        Find(module, value) is { Type: { } type } ? HirInferredTypes.Spell(type) : null;

    internal string? InferredOf(string module, AstNode value) =>
        Find(module, value) is { Type: { } type } found && !HirInferredTypes.SpellsItsType(Written(value), found)
            ? HirInferredTypes.Spell(type)
            : null;

    private BoundExpr? Find(string module, AstNode value) =>
        _byModule.TryGetValue(module, out var bound) ? bound.RootValueAt(Written(value).Location) : null;

    private static AstNode Written(AstNode value) => value is FieldAssignment named ? named.Value : value;

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
