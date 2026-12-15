using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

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

        void Visit(SyntaxView node)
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
            var children = node is CallExpressionSyntax { Target: NameExpressionSyntax target }
                ? SyntaxWalk.EvaluatedChildren(node).Where(child => !ReferenceEquals(child.Node, target.Node))
                : SyntaxWalk.EvaluatedChildren(node);
            foreach (var child in children)
                Visit(child);
        }

        foreach (var root in TypeChecker.BareVariantRoots(module))
            Visit(root.Node);
        return resolved;
    }

    private static VariantDomain? Union(
        SyntaxView value, string name, ModuleAnalysis analysis, VariantDomains.InjectionScope injection)
    {
        var typed = analysis.Facts;
        var owner = value switch
        {
            NameExpressionSyntax id => (typed.SymbolOf(id) as Symbol.Variant)?.Owner,
            CallExpressionSyntax { Target: NameExpressionSyntax target } => (typed.SymbolOf(target) as Symbol.Variant)?.Owner,
            ConstructExpressionSyntax { Bare: false, Type: { } ctorType } construct when analysis.ConstructType(ctorType) is null =>
                typed.TypeOf(construct),
            _ => null,
        };
        if (owner is null || typed.TypeOf(value) is null)
            return null;
        return analysis.VariantDomainOf(owner, injection) is { } domain && domain.Declares(name) ? domain : null;
    }
}
