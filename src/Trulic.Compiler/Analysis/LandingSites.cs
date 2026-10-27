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
    internal readonly record struct Landing(AstNode Node, TypeAliasDecl Alias, ModuleDecl Declaring)
    {
        /// <summary>The name of the module that declares the alias.</summary>
        public string Module => Declaring.Name;
    }

    /// <summary>
    /// The landings of <paramref name="fn"/>: those in each <c>check</c>
    /// condition, which run before the body and can reject on the same
    /// clause, then those in the body.
    /// </summary>
    public static IReadOnlyList<Landing> InFunction(FunctionDecl fn, ModuleAnalysis analysis)
    {
        var landings = new List<Landing>();
        foreach (var check in fn.Checks)
            landings.AddRange(In(check.Condition, analysis));
        landings.AddRange(In(fn.Body, analysis));
        return landings;
    }

    /// <summary>
    /// The aliases with a check that <paramref name="node"/> lands at through
    /// the conversion the typing pass records for it, each with the module
    /// that declares it. Empty where the node converts to no alias. The one
    /// reading of "this value enters an alias slot": the obligations, the
    /// emitter and the Z3 tier all ask here.
    /// </summary>
    public static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> ConversionLandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var typed = analysis.Typed;
        if (!typed.HasConversionEntry(node)
            || typed.IsOperand(node)
            || typed.SlotAt(node) is not { } slot
            || typed.TypeOf(node) is not { } type
            || ModuleAnalysis.SameType(type, slot)
            || Binding.ConversionLattice.Spelling(typed.ConversionAt(node), type, slot, analysis)
                is not { TargetLandings.Count: > 0 } conversion)
            return [];
        var found = new List<(TypeAliasDecl, ModuleDecl)>();
        foreach (var landing in conversion.TargetLandings)
            if (analysis.DeclarationOf(landing) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } alias } declaration)
                found.Add((alias, declaration.Module));
        return found;
    }

    /// <summary>
    /// Every alias with a check that <paramref name="node"/> lands at: through
    /// its conversion, and as an explicit alias call, whose argument's value
    /// the call is. The node-level reading <see cref="In"/> walks with.
    /// </summary>
    public static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> LandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDecl, ModuleDecl)>(ConversionLandingsAt(node, analysis));
        if (AliasCalled(node, analysis) is { } called)
            found.Add(called);
        return found;
    }

    /// <summary>The alias an explicit alias call <c>WireId(i)</c> lands its
    /// argument at, when that alias has a check; null for any other node.</summary>
    public static (TypeAliasDecl Alias, ModuleDecl Declaring)? AliasCalled(AstNode node, ModuleAnalysis analysis) =>
        node is CallExpr { Arguments.Count: 1 } call
        && analysis.AliasCall(call.Target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } called } declaration
            ? (called, declaration.Module)
            : null;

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

            foreach (var (alias, declaring) in LandingsAt(node, analysis))
                Add(node, alias, declaring);
            foreach (var child in AstWalk.Children(node))
                Walk(child);
        }

        void Add(AstNode node, TypeAliasDecl alias, ModuleDecl declaring)
        {
            if (!landings.Any(l => ReferenceEquals(l.Node, node) && ReferenceEquals(l.Alias, alias)))
                landings.Add(new Landing(node, alias, declaring));
        }
    }

    /// <summary>
    /// The results a landing value produces (R2.1): each arm of a
    /// <c>match</c>, each row of a <c>table</c>, each side of an <c>if</c>,
    /// and a block's trailing value, followed down; the value itself for any
    /// other form. Each result lands on its own, so each is judged alone.
    /// </summary>
    public static IReadOnlyList<AstNode> ResultLeaves(AstNode value)
    {
        var leaves = new List<AstNode>();
        Collect(value);
        return leaves;

        void Collect(AstNode node)
        {
            switch (node)
            {
                case MatchExpr match:
                    foreach (var arm in match.Arms)
                        Collect(arm.Body);
                    break;
                case TableExpr table:
                    foreach (var row in table.Rows)
                        Collect(row.Result);
                    break;
                case IfExpr conditional:
                    Collect(conditional.ThenBranch);
                    Collect(conditional.ElseBranch);
                    break;
                case Block { Statements.Count: 0, TrailingExpr: { } trailing }:
                    Collect(trailing);
                    break;
                default:
                    leaves.Add(node);
                    break;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="call"/>, a <c>match</c> subject, is an alias
    /// call the rewriter reads as the handling form: an alias whose checks
    /// each name a rejection, of one owner or of several
    /// (<see cref="AliasRejectionKinds.HandledOwners"/>).
    /// </summary>
    public static bool IsHandledAliasCall(CallExpr call, ModuleAnalysis analysis) =>
        call.Arguments.Count == 1
        && analysis.AliasCall(call.Target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl alias }
        && AliasRejectionKinds.HandledOwners(alias) is not null;
}
