using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>The union a bare variant VALUE takes, from the typing pass.</summary>
internal sealed record BareVariantValue(string Variant, VariantDomain Union)
{
    /// <summary>Whether the variant is a rejection head a declared clause
    /// slots (<see cref="TypeChecker.SlottedRejections"/>). Such a head is
    /// written <c>E.X</c>, the spelling its author could write, which the
    /// contract rules read as a member of <c>E</c>.</summary>
    public bool RejectionHead { get; init; }
}

/// <summary>
/// The union each variant written without its union in a VALUE position
/// (<c>Nothing</c>, <c>Holds(3)</c>, <c>Holds { Slot: 3 }</c>) takes, keyed by
/// the location of the variant name (#1116, #1241 D3 and D15). The typing pass
/// types a first rewrite of the module and resolves each bare variant there
/// (<see cref="Symbol.Variant"/>): the union of the slot it fills, or with no
/// slot the one visible union that declares it. <see cref="UfcsRewriter"/>
/// writes that union in on the analysis and the code-gen path, and the LSP
/// symbol graph reads it, so both read the table's answer. A bare variant the
/// pass leaves untyped (a slot whose union does not declare it, TRULIC2099;
/// two unions that declare it and no slot, TRULIC2133) is left out, and the
/// rule that refuses it reads the bare spelling.
/// </summary>
internal static class BareVariants
{
    private static readonly IReadOnlyDictionary<SourceLocation, BareVariantValue> None =
        new Dictionary<SourceLocation, BareVariantValue>();

    internal static IReadOnlyDictionary<SourceLocation, BareVariantValue> Resolve(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? UfcsRewriter.BuildModuleLookup(allModules) : null);
        IReadOnlyList<ModuleDecl> scope = allModules
            ?? lookup?.Values.ToList()
            ?? (IReadOnlyList<ModuleDecl>)[module];
        if (!scope.Any(m => ReferenceEquals(m, module)))
            scope = [module, .. scope.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))];

        if (!TypeChecker.HasBareVariantCandidate(module, scope, lookup))
            return None;

        var table = new SymbolTable(module.Name);
        table.Register(module);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                    || !lookup.TryGetValue(import.ModulePath, out var imported))
                {
                    continue;
                }
                var source = new SymbolTable(imported.Name);
                source.Register(imported);
                table.ImportFrom(source, import);
            }
        }

        var rewritten = UfcsRewriter.RewriteModule(
            module, table, allModules: scope, moduleLookup: lookup, calleeEmits: calleeEmits);
        var analysis = ModuleAnalysis.Build(
            rewritten, scope.Select(m => ReferenceEquals(m, module) ? rewritten : m).ToList());
        return Read(rewritten, analysis);
    }

    /// <summary>The bare variants the table of <paramref name="analysis"/>
    /// resolves in <paramref name="module"/>, the module it typed.</summary>
    internal static IReadOnlyDictionary<SourceLocation, BareVariantValue> Read(ModuleDecl module, ModuleAnalysis analysis)
    {
        var heads = TypeChecker.HeadLocations(module);
        var slotted = TypeChecker.SlottedRejections(module);
        var injection = analysis.VariantInjectionScope();
        var resolved = new Dictionary<SourceLocation, BareVariantValue>();

        void Visit(AstNode node)
        {
            // A slotted rejection takes a member of a declared error; an
            // alias's own rejection keeps its bare spelling (#751).
            var slot = slotted.Contains(node.Location);
            if ((slot || !heads.Contains(node.Location))
                && TypeChecker.BareVariantSpelling(node) is { } name
                && Union(node, name, analysis, injection) is { } union
                && (!slot || union is { IsError: true, IsAliasRejection: false }))
            {
                var key = TypeChecker.BareVariantNameLocation(node);
                if (!resolved.ContainsKey(key))
                    resolved[key] = new BareVariantValue(name, union) { RejectionHead = slot };
            }
            // A call's target is the variant name of the call, not a value.
            var children = node is CallExpr { Target: IdentifierExpr target }
                ? AstWalk.EvaluatedChildren(node).Where(child => !ReferenceEquals(child, target))
                : AstWalk.EvaluatedChildren(node);
            foreach (var child in children)
                Visit(child);
        }

        foreach (var root in TypeChecker.BareVariantRoots(module))
            Visit(root.Node);
        return resolved;
    }

    /// <summary>The union the table resolves the bare spelling
    /// <paramref name="value"/> to, or null: the name is no variant there,
    /// or the pass leaves the value untyped.</summary>
    private static VariantDomain? Union(
        AstNode value, string name, ModuleAnalysis analysis, VariantDomains.InjectionScope injection)
    {
        var typed = analysis.Typed;
        var owner = value switch
        {
            IdentifierExpr id => (typed.SymbolOf(id) as Symbol.Variant)?.Owner,
            CallExpr { Target: IdentifierExpr target } => (typed.SymbolOf(target) as Symbol.Variant)?.Owner,
            ConstructExpr construct when analysis.ConstructType(construct.Type) is null => typed.TypeOf(construct),
            _ => null,
        };
        if (owner is null || typed.TypeOf(value) is null)
            return null;
        return analysis.VariantDomainOf(owner, injection) is { } domain && domain.Declares(name) ? domain : null;
    }
}
