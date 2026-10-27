using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The alias landings a body makes (#751): every place a value enters an alias
/// slot and runs the alias's checks, read off the typing pass's conversions,
/// plus every explicit alias call. A landing is a call that can reject, so the
/// contract obligations count the rejections a landing leaves the function as
/// (<see cref="RejectionChannels.AcceptedAt"/>) exactly as they count a
/// <c>reject</c> statement.
/// <para>
/// Two positions are not landings of the body. A landing inside a lambda runs
/// whenever the lambda does, which may be after the function returns, so it
/// keeps its throw (the emitter does not wrap it either). An alias call that is
/// the subject of a handling-form <c>match</c> hands its rejection to the arms,
/// which handle it.
/// </para>
/// </summary>
internal static class LandingSites
{
    /// <summary>One landing: the node that lands, and the alias it lands at
    /// with the module that declares it.</summary>
    internal readonly record struct Landing(AstNode Node, TypeAliasDecl Alias, string Module);

    /// <summary>The landings under <paramref name="root"/> at an alias with a
    /// check, in source order.</summary>
    public static IReadOnlyList<Landing> In(AstNode? root, ModuleAnalysis analysis)
    {
        var landings = new List<Landing>();
        if (root is null)
            return landings;
        Walk(root);
        return landings;

        void Walk(AstNode node)
        {
            if (node is LambdaExpr)
                return;
            if (node is MatchExpr { Subject: CallExpr subject } match && IsHandledAliasCall(subject, analysis))
            {
                foreach (var argument in subject.Arguments)
                    Walk(argument);
                foreach (var child in AstWalk.Children(match))
                    if (!ReferenceEquals(child, subject))
                        Walk(child);
                return;
            }

            AddConversionLandings(node);
            if (node is CallExpr call && analysis.AliasCall(call.Target) is { } plan)
                Add(node, plan.AliasType);
            foreach (var child in AstWalk.Children(node))
                Walk(child);
        }

        void AddConversionLandings(AstNode node)
        {
            var typed = analysis.Typed;
            if (!typed.HasConversionEntry(node)
                || typed.SlotAt(node) is not { } slot
                || typed.TypeOf(node) is not { } type
                || ModuleAnalysis.SameType(type, slot)
                || Binding.ConversionLattice.Spelling(typed.ConversionAt(node), type, slot, analysis)
                    is not { TargetLandings.Count: > 0 } conversion)
                return;
            foreach (var landing in conversion.TargetLandings)
                Add(node, landing);
        }

        void Add(AstNode node, BoundType alias)
        {
            if (analysis.DeclarationOf(alias) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } declared } declaration
                && !landings.Any(l => ReferenceEquals(l.Node, node) && ReferenceEquals(l.Alias, declared)))
                landings.Add(new Landing(node, declared, declaration.Module.Name));
        }
    }

    /// <summary>
    /// Whether <paramref name="call"/>, a <c>match</c> subject, is an alias
    /// call the rewriter reads as the handling form: an alias whose checks
    /// each name a rejection, all of one owner.
    /// </summary>
    public static bool IsHandledAliasCall(CallExpr call, ModuleAnalysis analysis) =>
        call.Arguments.Count == 1
        && analysis.AliasCall(call.Target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl alias }
        && AliasRejectionKinds.HasOneOwner(alias);
}
