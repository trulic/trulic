using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis.MatchPatternPolicy;

namespace Trulic.Compiler.Analysis;

internal static class BinderSpellsCaseAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var scope = analysis.VariantInjectionScope();
        var seen = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            foreach (var node in Descendants(root.Node))
            {
                if (!seen.Add(node))
                    continue;
                switch (node)
                {
                    case MatchExpr match:
                        var handling = RejectionSites.HandlingOf(match, analysis.HandlingForms);
                        foreach (var arm in match.Arms)
                            foreach (var diagnostic in Pattern(arm.Pattern, handling, analysis, scope))
                                yield return diagnostic;
                        break;
                    case TableExpr table:
                        foreach (var row in table.Rows)
                            foreach (var cell in row.Patterns)
                                foreach (var diagnostic in Pattern(cell, null, analysis, scope))
                                    yield return diagnostic;
                        break;
                }
            }
    }

    private static IEnumerable<Diagnostic> Pattern(
        AstNode top, RejectionHandling? handling, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        foreach (var (binder, slot, isTop) in Binders(top, analysis.Typed.PatternSlotOf(top), analysis, isTop: true))
        {
            if (isTop && handling is not null && KindSpelled(binder.Name, handling) is { } kind)
            {
                yield return Warn(binder, KindMessage(binder.Name, kind.Owner, kind.Name, handling));
                continue;
            }
            if (slot is not null && CaseSpelled(binder.Name, slot, analysis, scope) is { } found)
            {
                var noun = MatchPatternPolicyFunctions.CaseNoun(found.Owner);
                yield return Warn(binder,
                    $"`{binder.Name}` binds the value, so it matches every `{slot.Type.Format()}`; "
                    + $"the {noun} is `{found.Name}`. Write `{found.Name}` to match the {noun}, "
                    + $"or rename `{binder.Name}` to keep the binding.");
            }
        }
    }

    private static IEnumerable<(IdentifierExpr Binder, BoundType? Slot, bool IsTop)> Binders(
        AstNode pattern, BoundType? slot, ModuleAnalysis analysis, bool isTop)
    {
        switch (pattern)
        {
            case BindingPattern binding when ExpressionTypes.TopBinder(binding) is { } name:
                yield return (name, slot, isTop);
                yield break;
            case IdentifierExpr id when ExpressionTypes.IsBinder(id):
                yield return (id, slot, isTop);
                yield break;
            // The operand of a comparison or a sign is a value, not a binder.
            case UnaryExpr or BinaryExpr:
                yield break;
        }
        foreach (var below in PatternPositions.Below(pattern, slot, null, analysis))
            foreach (var nested in Binders(below.Node, below.Slot, analysis, isTop: false))
                yield return nested;
    }

    private static string KindMessage(string binder, string owner, string kind, RejectionHandling handling)
    {
        var sharing = RejectionSites.OwnersSharing(handling, kind);
        if (sharing.Count == 0)
            return $"`{binder}` binds the success value; the kind of `{owner}` is `{kind}`. "
                + $"Write `{kind}` to handle the kind, or rename `{binder}` to keep the binding.";
        var owners = sharing.Select(o => $"`{o.Errors.Format()}`").ToList();
        var spellings = sharing.Select(o => $"`{o.Errors.Format()}.{kind}`").ToList();
        return $"`{binder}` binds the success value; {string.Join(" and ", owners)} each declare the kind `{kind}`. "
            + $"Write {string.Join(" or ", spellings)} to handle a kind, or rename `{binder}` to keep the binding.";
    }

    private static (string Owner, string Name)? KindSpelled(string binder, RejectionHandling handling)
    {
        foreach (var owner in handling.Owners ?? [handling])
            foreach (var kind in owner.Kinds)
                if (MatchPatternPolicyFunctions.SpellsCase(binder, kind))
                    return (owner.Errors.Format(), kind);
        return null;
    }

    private static (CaseOwner Owner, string Name)? CaseSpelled(
        string binder, BoundType slot, ModuleAnalysis analysis, VariantDomains.InjectionScope scope)
    {
        if (OptionOrdering.IsOption(slot, analysis))
        {
            foreach (var name in (string[])["Some", "None"])
                if (MatchPatternPolicyFunctions.SpellsCase(binder, name))
                    return (CaseOwner.TypeCase, name);
            return null;
        }
        if (analysis.VariantDomainOf(slot, scope) is not { } domain)
            return null;
        foreach (var variant in domain.EffectiveVariants)
        {
            var name = variant.Name;
            var spelled = UnionCases.TypeOf(variant) is { } type ? type.Name.Split('.')[^1] : name;
            if (!MatchPatternPolicyFunctions.SpellsCase(binder, spelled))
                continue;
            var owner = domain.IsEnum ? CaseOwner.Member
                : domain.IsError ? CaseOwner.Kind
                : UnionCases.TypeOf(variant) is not null ? CaseOwner.TypeCase
                : CaseOwner.Variant;
            return (owner, name);
        }
        return null;
    }

    private static Diagnostic Warn(IdentifierExpr binder, string message) =>
        new Diagnostic(DiagnosticCodes.BinderSpellsCase, message, DiagnosticSeverity.Warning, binder.Location);

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var d in Descendants(child))
                yield return d;
    }
}
