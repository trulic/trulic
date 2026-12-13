using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

public sealed class DocInferredTypes
{
    private readonly Dictionary<string, BoundModule> _byModule;

    private DocInferredTypes(Dictionary<string, BoundModule> byModule) => _byModule = byModule;

    public static DocInferredTypes None { get; } = new(new Dictionary<string, BoundModule>(StringComparer.Ordinal));

    /// <summary>The error type a rejection payload of a <c>transitions</c> block of <paramref name="modules"/> reads,
    /// when the payload is a value that holds an error.</summary>
    internal Func<BoundExpr, string?> RejectionErrors(IReadOnlyList<BoundModule> modules)
    {
        var owners = new Dictionary<BoundNode, string>(SameSyntax.Instance);
        void Add(BoundExpr payload, string module)
        {
            if (!owners.ContainsKey(payload)) owners[payload] = module;
        }
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                var block = declaration switch
                {
                    BoundRecordDecl record => record.Transitions,
                    BoundUnionDecl union => union.Transitions,
                    _ => null,
                };
                if (block is null) continue;
                foreach (var entry in block.Entries)
                {
                    foreach (var check in entry.Arrows.SelectMany(arrow => arrow.Checks))
                        Add(check.Rejects, module.Name);
                    if (entry.OtherwiseRejects is { } otherwise)
                        Add(otherwise, module.Name);
                }
                foreach (var check in block.Entries.SelectMany(entry => entry.Clauses?.Checks ?? []))
                    Add(check.Rejects, module.Name);
                foreach (var check in block.Handles.SelectMany(group => group.Facts).SelectMany(fact => fact.Arrows).SelectMany(arrow => arrow.Checks))
                    Add(check.Rejects, module.Name);
            }
        return payload => owners.TryGetValue(payload, out var module) && _byModule.TryGetValue(module, out var bound)
            ? bound.ValueErrorSpelling(payload)
            : null;
    }

    internal string? FactErrorOf(string module, BoundHandlesGroup group) =>
        _byModule.TryGetValue(module, out var bound) && group.ErrorIn(bound.Analysis) is { } error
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

    internal string? TypeOf(string module, BoundExpr value) =>
        Find(module, value) is { Type: { } type } ? HirInferredTypes.Spell(type) : null;

    internal string? InferredOf(string module, BoundExpr value) =>
        Find(module, value) is { Type: { } type } found && !HirInferredTypes.SpellsItsType(value, found)
            ? HirInferredTypes.Spell(type)
            : null;

    private BoundExpr? Find(string module, BoundExpr value) =>
        _byModule.TryGetValue(module, out var bound) ? bound.RootValueAt(value.Location) : null;
}
