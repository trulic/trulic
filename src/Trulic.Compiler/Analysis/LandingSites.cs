using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The landings a body makes (#751): every place a value enters an alias
/// slot and runs the alias's checks, read off the typing pass's conversions,
/// plus every explicit alias call, and every record literal or <c>with</c> of
/// a shape or an entity that has checks, which builds the record and runs its
/// checks wherever it stands. A landing is a call that can reject, so the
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
    /// <summary>One landing: the node that lands, and the type with checks
    /// it lands at with the module that declares it.</summary>
    internal readonly record struct Landing(AstNode Node, CheckedType Type, ModuleDecl Declaring)
    {
        /// <summary>The name of the module that declares the type.</summary>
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
        if (typed.IsOperand(node))
            return [];
        if (LiteralTypedAsAlias(node, analysis) is { } literal)
            return Checked(literal.TargetLandings, analysis);
        if (!typed.HasConversionEntry(node)
            || typed.SlotAt(node) is not { } slot
            || typed.TypeOf(node) is not { } type
            || ModuleAnalysis.SameType(type, slot)
            || Binding.ConversionLattice.Spelling(typed.ConversionAt(node), type, slot, analysis)
                is not { TargetLandings.Count: > 0 } conversion)
            return [];
        return Checked(conversion.TargetLandings, analysis);
    }

    /// <summary>
    /// A literal the slot types as an alias itself (#751): <c>[]</c>,
    /// <c>None</c>, <c>Some(…)</c>, a list literal or an empty map at an alias
    /// over a container takes the slot's type, so it converts nothing, and the
    /// host still builds the alias from it, running every check up the chain.
    /// It lands at each alias of the chain as a conversion from the base
    /// would, innermost first. Null for any other node, and for a literal in
    /// a comparison, which takes the other operand's type and builds no
    /// alias value.
    /// </summary>
    internal static BoundTypeConversion? LiteralTypedAsAlias(AstNode node, ModuleAnalysis analysis)
    {
        if (node is not (ListExpr or NoneExpr or SomeExpr or ConstructExpr { Type.Name: "Map" or "Set" or "List" })
            || analysis.Typed.IsOperand(node)
            || analysis.Typed.SlotAt(node) is not { } slot
            || analysis.Typed.TypeOf(node) is not { } type
            || !ModuleAnalysis.SameType(type, slot)
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolution)
            return null;
        return Binding.ConversionLattice.Spelling(
            new Binding.Conversion.ToAlias(resolution.AliasHops), resolution.Base, type, analysis);
    }

    private static List<(TypeAliasDecl, ModuleDecl)> Checked(IReadOnlyList<BoundType> landings, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDecl, ModuleDecl)>();
        foreach (var landing in landings)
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

    /// <summary>
    /// The shape or the entity with checks that <paramref name="node"/>
    /// builds, with the module that declares it: a record literal, and a
    /// <c>with</c>, which builds a new record from its base and re-runs every
    /// check. Null for any other node. A record is built wherever its literal
    /// stands, so one in a comparison lands too.
    /// </summary>
    public static (CheckedType Record, ModuleDecl Declaring)? RecordLandingAt(AstNode node, ModuleAnalysis analysis)
    {
        var built = node switch
        {
            ConstructExpr { OptionAliasWrap: false } construct => analysis.Typed.TypeOf(construct),
            WithExpr with => analysis.Typed.TypeOf(with.Base),
            _ => null,
        };
        return built is not null
            && analysis.DeclarationOf(built) is { } declaration
            && CheckedType.OfRecord(declaration.Declaration) is { } record
                ? (record, declaration.Module)
                : null;
    }

    /// <summary>Every type with checks <paramref name="node"/> lands at: each
    /// alias (<see cref="LandingsAt"/>) and the record it builds
    /// (<see cref="RecordLandingAt"/>).</summary>
    public static IReadOnlyList<(CheckedType Type, ModuleDecl Declaring)> TypesAt(AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(CheckedType, ModuleDecl)>();
        foreach (var (alias, declaring) in LandingsAt(node, analysis))
            found.Add((CheckedType.Of(alias), declaring));
        if (RecordLandingAt(node, analysis) is { } record)
            found.Add(record);
        return found;
    }

    /// <summary>The landings under <paramref name="root"/> at a type with a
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
            if (!IsHandledMatch(node, analysis))
                foreach (var (type, declaring) in TypesAt(node, analysis))
                    Add(node, type, declaring);
            foreach (var child in Children(node, analysis))
                Walk(child);
        }

        void Add(AstNode node, CheckedType type, ModuleDecl declaring)
        {
            if (!landings.Any(l => ReferenceEquals(l.Node, node) && l.Type.Equals(type)))
                landings.Add(new Landing(node, type, declaring));
        }
    }

    /// <summary>
    /// The children a landing walk descends into: the evaluated ones
    /// (<see cref="AstWalk.EvaluatedChildren"/>), so a pattern, which binds and
    /// builds no value, is never read as a landing. Under a handling-form
    /// <c>match</c> the subject call is replaced by its argument: the call
    /// hands its rejection to the arms and does not land, while its argument
    /// is ordinary code. <see cref="In"/> and the constant judge
    /// (<see cref="LandingConstantJudge"/>) both walk with it.
    /// </summary>
    public static IEnumerable<AstNode> Children(AstNode node, ModuleAnalysis analysis)
    {
        var subject = IsHandledMatch(node, analysis) ? ((MatchExpr)node).Subject as CallExpr : null;
        foreach (var child in AstWalk.EvaluatedChildren(node))
        {
            if (subject is not null && ReferenceEquals(child, subject))
            {
                foreach (var argument in subject.Arguments)
                    yield return argument;
                continue;
            }
            yield return child;
        }
    }

    /// <summary>Whether <paramref name="node"/> is a handling-form
    /// <c>match</c>: one whose subject is an alias call the rewriter reads as
    /// handled (<see cref="IsHandledAliasCall"/>). Such a match is not itself
    /// read as a landing by the walks.</summary>
    public static bool IsHandledMatch(AstNode node, ModuleAnalysis analysis) =>
        node is MatchExpr { Subject: CallExpr subject } && IsHandledAliasCall(subject, analysis);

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
