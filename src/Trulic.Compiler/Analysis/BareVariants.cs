using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal sealed record BareVariantValue(string Variant, VariantDomain Union, bool RejectionHead);

internal static class BareVariants
{
    internal static readonly IReadOnlyDictionary<SourceLocation, BareVariantValue> None =
        new Dictionary<SourceLocation, BareVariantValue>();

    internal static IReadOnlyDictionary<SourceLocation, BareVariantValue> Read(ModuleDecl module, ModuleAnalysis analysis)
    {
        var heads = TypeChecker.HeadLocations(module);
        var slotted = TypeChecker.SlottedBareRejections(module);
        var injection = analysis.VariantInjectionScope();
        var resolved = new Dictionary<SourceLocation, BareVariantValue>();

        void Visit(AstNode node)
        {
            var slot = slotted.Contains(node.Location);
            if ((slot || !heads.Contains(node.Location))
                && TypeChecker.BareVariantSpelling(node) is { } name
                && Union(node, name, analysis, injection) is { } union
                && (!slot || union is { IsAliasRejection: false }))
            {
                var key = TypeChecker.BareVariantNameLocation(node);
                if (!resolved.ContainsKey(key))
                    resolved[key] = new BareVariantValue(name, union, slot);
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

    private static VariantDomain? Union(
        AstNode value, string name, ModuleAnalysis analysis, VariantDomains.InjectionScope injection)
    {
        var typed = analysis.Facts;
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
