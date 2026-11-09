using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim families of a guarded chain (#744). The arrows of one
/// transition that list a source form that source's chain, read top down:
/// the first whose <c>when</c> holds is taken.
/// <list type="bullet">
/// <item><see cref="ModuleVcClaim.TransitionArrowReachability"/>: each arrow
/// of a guarded chain is taken for some input, <c>gᵢ ∧ ¬(g₁ ∨ … ∨ gᵢ₋₁)</c>
/// SAT. A fully shadowed arrow is a defect (<c>Failed</c>), as an unreachable
/// decision-table row is. An arrow an earlier UNGUARDED arrow takes is
/// TRULIC2049's, syntactically, and has no VC here.</item>
/// <item><see cref="ModuleVcClaim.TransitionFallthrough"/>: for a chain that
/// <c>otherwise rejects</c> closes, the inputs that fall through, reported
/// with a witness (<c>reason = Transient, attempts = 2</c>). An
/// <c>otherwise</c> no input reaches is dead (<c>Failed</c>).</item>
/// </list>
/// <para>
/// A fact's guarded chain (#744) is read the same way, per state it leaves,
/// with the fact's binding among the inputs (see <c>CollectFactChains</c>);
/// a fact is never refused, so it has no fallthrough claim.
/// </para>
/// <para>
/// The inputs are the transition's parameters and the host's fields, each a
/// free value of its declared type, ranging over what its type admits (the
/// alias checks and the representable width). A union-typed input ranges over
/// its effective variants. On a shape or an entity the record is one the host
/// admits, so the chain assumes the host's own <c>check</c> invariants, and
/// the governed field holds the chain's source state: a guard that
/// contradicts either is a shadowed arrow, not a reachable one (#744). A host
/// check the encoder cannot state is left out, which only widens the search;
/// a parameter that shadows a field drops the assumptions over that field.
/// </para>
/// <para>
/// When the encoder cannot state a guard (a date, a string beyond equality),
/// the chain's rows are <c>Refused</c> and the command gets TRULIC3006, a
/// warning: which arrow an input takes is uncertified.
/// </para>
/// </summary>
internal static class TransitionChainGenerator
{
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module, string sourceFile, ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        foreach (var declaration in module.Declarations)
        {
            var (host, kind, fields, checks, block) = declaration switch
            {
                ShapeDecl s => (s.Name, "shape", s.Fields, s.Checks, s.Transitions),
                EntityDecl e => (e.Name, "entity", e.Fields, e.Checks, e.Transitions),
                UnionDecl u => (u.Name, "union", (IReadOnlyList<FieldDecl>)[], (IReadOnlyList<CheckClause>)[], u.Transitions),
                _ => (null, null, null, null, null),
            };
            if (host is null || block is null) continue;
            foreach (var entry in block.Entries)
            {
                // An inherited chain (#744, Q5) is the union's: its claims are
                // the union block's subjects, not the decorating shape's.
                if (!TransitionChains.IsGuarded(entry) || entry.Arrows.Any(arrow => arrow.Inherited)) continue;
                var inputs = Inputs(fields!, entry);
                var shadowed = entry.Params.Select(p => p.Name).ToHashSet(System.StringComparer.Ordinal);
                var invariants = checks!
                    .Where(check => !Names(check.Condition).Any(shadowed.Contains))
                    .Select(check => check.Condition)
                    .ToList();
                var governed = block.TargetField is { } field && !shadowed.Contains(field)
                    && fields!.Any(f => f.Name == field)
                    ? field
                    : null;
                // An overloaded name carries the overload's place in the
                // block, as its claim function does: the state store keys a
                // result by its entry name, so two overloads' chains must not
                // share one.
                var name = TransitionChains.OverloadName(block, entry);
                var target = TransitionChains.ChainOwner($"{module.Name}.{host}", block, entry);
                var context = $"transition '{entry.Name}' in {kind} '{host}'";
                var uncertified = new UncertifiedOnce(entry, context);
                foreach (var source in TransitionChains.Sources(entry))
                {
                    var chain = TransitionChains.Chain(entry, source)
                        .Where(arrow => !TransitionChains.ArmShadowed(entry, arrow, source))
                        .ToList();
                    if (chain.All(arrow => arrow.Guard is null)) continue;
                    var from = source == TransitionChains.Init ? "`init`" : $"'{source}'";
                    // A source that binds (#744, #1241 D16) reads the state
                    // the arrow leaves: its names are that state's value and
                    // payload, read from the governed field, or from the
                    // union value a union's block holds.
                    var (chainInputs, bindingsOf, sourceEvents) = SourceBindings(
                        analysis, inputs, chain, source, kind == "union" ? host : null, governed, block, fields!);
                    var hostFacts = new HostFacts(
                        invariants, source == TransitionChains.Init ? null : governed, source)
                    {
                        Events = sourceEvents,
                        BindingsOf = bindingsOf,
                    };
                    for (var i = 0; i < chain.Count; i++)
                    {
                        var index = i;
                        var arrow = chain[i];
                        subjects.Add(new ModuleVcSubject(
                            EntryName: $"vc.arrow.{host}.{name}.{source}.{index}",
                            SourceFile: sourceFile,
                            Line: arrow.Location.Line,
                            Column: arrow.Location.Column,
                            TargetFunction: target,
                            Claim: ModuleVcClaim.TransitionArrowReachability,
                            Tier: VcTier.Fast,
                            Discharge: (s, ctx) => Discharge(
                                s, analysis, chainInputs, hostFacts, chain.Take(index).ToList(), arrow, ctx.Diagnostics,
                                uncertified,
                                onSat: (_, _) => null,
                                onUnsat: () =>
                                    $"an arrow of {context} is never taken from {from}: " +
                                    (index == 0
                                        ? "no input satisfies its `when` guard"
                                        : "the earlier arrows' guards already hold for every input its guard admits"))));
                    }
                    if (entry.OtherwiseRejects is not { } otherwise || chain.Any(arrow => arrow.Guard is null))
                        continue;
                    var rejects = TrulicExpressionFormatter.Format(otherwise);
                    subjects.Add(new ModuleVcSubject(
                        EntryName: $"vc.fallthrough.{host}.{name}.{source}",
                        SourceFile: sourceFile,
                        Line: (entry.OtherwiseLocation ?? otherwise.Location).Line,
                        Column: (entry.OtherwiseLocation ?? otherwise.Location).Column,
                        TargetFunction: target,
                        Claim: ModuleVcClaim.TransitionFallthrough,
                        Tier: VcTier.Fast,
                        Discharge: (s, ctx) => Discharge(
                            s, analysis, chainInputs, hostFacts, chain, current: null, ctx.Diagnostics, uncertified,
                            onSat: (rendered, _) =>
                                $"{context} falls through to `otherwise rejects {rejects}` from {from}"
                                + (rendered.Length == 0 ? "" : $", e.g. {rendered}"),
                            onUnsat: () =>
                                $"the `otherwise` of {context} is never reached from {from}: "
                                + "for every input one of its arrows' guards holds")));
                }
            }
            CollectFactChains(subjects, module, sourceFile, analysis, declaration, host, kind!, fields!, checks!, block);
        }
        return subjects;
    }

    /// <summary>
    /// A fact's guarded chains (#744), read as a command's are: the arrows
    /// of one variant, across every member of the group that names it, that
    /// leave one state, top down; an arm an earlier unguarded arrow takes
    /// first is TRULIC2049's and has no VC. The inputs are the host's fields
    /// and the fact's value, one input that ranges over that variant of the
    /// handled union: every member's binding, whole, by position or by field,
    /// is a path into it, so two members that bind the fact as <c>a</c> and
    /// <c>b</c> read the one value (Codex 4396674802). A fact is never
    /// refused, so there is no <c>otherwise</c> to reach. The states are the
    /// block's: a union block's cases, type cases included
    /// (<see cref="TransitionFacts.StatesOf"/>, Codex 4396674800), a field
    /// machine's governed union's effective variants, which hold its type
    /// cases too, and a whole record's one state, <c>_</c>.
    /// </summary>
    private static void CollectFactChains(
        List<ModuleVcSubject> subjects, ModuleDecl module, string sourceFile, ModuleAnalysis analysis,
        AstNode declaration, string host, string kind, IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks, TransitionsBlock block)
    {
        if (block.Handles.Count == 0) return;
        IReadOnlyList<string?> states;
        if (block.WholeRecord)
            states = [null];
        else if (declaration is UnionDecl union)
            states = [.. TransitionFacts.StatesOf(union)];
        else if (block.TargetField is { } field
                 && fields.FirstOrDefault(f => f.Name == field) is { } governedField
                 && analysis.EffectiveVariantsOf(analysis.BaseTypeName(governedField.Type)) is { } variants)
            states = [.. variants.Select(v => v.Name)];
        else
            return;

        foreach (var group in block.Handles)
        {
            foreach (var variant in TransitionFacts.VariantsNamed(group))
            {
                var arrows = TransitionFacts.ArrowsOf(group, variant);
                if (arrows.All(pair => pair.Arrow.Guard is null) || arrows.Any(pair => pair.Arrow.Inherited)) continue;
                var member = arrows[0].Fact;
                // Every member's binding reads the one fact (#744, #1241
                // D16; Codex 4396674802): a whole binding is the fact's
                // value, a head that binds by position or by field its
                // payload, each a path into one input.
                // Each member's names are its own arrow's (Codex 4397022536,
                // recheck R4 of 7b3bf025): two members may bind one name in
                // two shapes, `Captured c` and `Captured(c)`.
                // A type case's binding reads the value it holds, as a match
                // arm's does (Codex 4398829154): `Integer n` of
                // `union Ev(Integer)` is the integer, not the union value.
                var factUnion = analysis.BaseTypeName(group.Union.Name);
                var factVariants = analysis.EffectiveVariantsOf(factUnion);
                var headBindingsOf = new Dictionary<TransitionArrow, IReadOnlyList<CaseBinding>>(ReferenceEqualityComparer.Instance);
                foreach (var pair in arrows)
                {
                    var head = pair.Fact.HeadPattern is { } written && written is not BindingPattern && TransitionPatterns.Binds(written)
                        ? written
                        : null;
                    var own = CaseBindingOf(FactInput, factUnion, variant, pair.Fact.Binding, head, factVariants);
                    headBindingsOf[pair.Arrow] = own.Names.Count > 0 ? [own] : [];
                }
                var bindings = headBindingsOf.Values.SelectMany(own => own).SelectMany(own => own.Names)
                    .ToHashSet(System.StringComparer.Ordinal);
                var inputs = new Dictionary<string, string>(System.StringComparer.Ordinal);
                foreach (var f in fields) inputs[f.Name] = f.Type.Name;
                if (bindings.Count > 0) inputs[FactInput] = group.Union.Name;
                var inputList = inputs.Select(pair => (Name: pair.Key, TypeName: pair.Value)).ToList();
                var invariants = checks
                    .Where(check => !Names(check.Condition).Any(bindings.Contains))
                    .Select(check => check.Condition)
                    .ToList();
                var governed = block.TargetField is { } targetField && !bindings.Contains(targetField)
                    && fields.Any(f => f.Name == targetField)
                    ? targetField
                    : null;
                var target = TransitionChains.FactChainOwner($"{module.Name}.{host}", group, variant);
                var context = $"fact '{variant}' of `{group.Union.Name}` in {kind} '{host}'";
                var uncertified = new UncertifiedOnce(member, context);
                foreach (var state in states)
                {
                    var chain = arrows
                        .Select(pair => pair.Arrow)
                        .Where(arrow => TransitionFacts.Leaves(arrow, state)
                            && !TransitionChains.FactArmShadowed(group, variant, arrow, state))
                        .ToList();
                    if (chain.All(arrow => arrow.Guard is null)) continue;
                    var source = state ?? TransitionChains.Any;
                    var from = state is null ? "`_`" : $"'{state}'";
                    var (chainInputs, sourceBindingsOf, sourceEvents) = SourceBindings(
                        analysis, inputList, chain, source, declaration is UnionDecl ? host : null,
                        state is null ? null : governed, block, fields);
                    var hostFacts = new HostFacts(invariants, state is null ? null : governed, source)
                    {
                        Events = [.. bindings.Count > 0 ? [(FactInput, variant)] : System.Array.Empty<(string, string)>(),
                            .. sourceEvents],
                        BindingsOf = arrow => [
                            .. headBindingsOf.TryGetValue(arrow, out var own) ? own : [],
                            .. sourceBindingsOf(arrow)],
                    };
                    for (var i = 0; i < chain.Count; i++)
                    {
                        var index = i;
                        var arrow = chain[i];
                        subjects.Add(new ModuleVcSubject(
                            EntryName: $"vc.arrow.{host}.{group.Union.Name}.{variant}.{source}.{index}",
                            SourceFile: sourceFile,
                            Line: arrow.Location.Line,
                            Column: arrow.Location.Column,
                            TargetFunction: target,
                            Claim: ModuleVcClaim.TransitionArrowReachability,
                            Tier: VcTier.Fast,
                            Discharge: (s, ctx) => Discharge(
                                s, analysis, chainInputs, hostFacts, chain.Take(index).ToList(), arrow, ctx.Diagnostics,
                                uncertified,
                                onSat: (_, _) => null,
                                onUnsat: () =>
                                    $"an arrow of {context} is never taken from {from}: " +
                                    (index == 0
                                        ? "no input satisfies its `when` guard"
                                        : "the earlier arrows' guards already hold for every input its guard admits"))));
                    }
                }
            }
        }
    }

    /// <summary>The values a guard reads: the host's fields, then the
    /// transition's parameters, which shadow a field of the same name.</summary>
    private static List<(string Name, string TypeName)> Inputs(
        IReadOnlyList<FieldDecl> fields, TransitionEntry entry)
    {
        var inputs = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var field in fields) inputs[field.Name] = field.Type.Name;
        foreach (var parameter in entry.Params) inputs[parameter.Name] = parameter.Type.Name;
        return inputs.Select(pair => (Name: pair.Key, TypeName: pair.Value)).ToList();
    }

    /// <summary>What a shape's or an entity's record brings to a chain: the
    /// host's <c>check</c> conditions, and the governed field (null on a union
    /// or a creation chain), which holds <paramref name="Source"/>.</summary>
    private sealed record HostFacts(IReadOnlyList<AstNode> Invariants, string? GovernedField, string Source)
    {
        /// <summary>The inputs that hold one case (#744): the fact's value,
        /// the variant the chain is about, and a union block's state where a
        /// source binds.</summary>
        public IReadOnlyList<(string Input, string Variant)> Events { get; init; } = [];

        /// <summary>What an arrow's fact head and source bind (#744, #1241
        /// D16), each over the input it matches. Each arrow's own, read in
        /// its own guard: siblings may bind one name in two shapes (Codex
        /// 4397022536).</summary>
        public System.Func<TransitionArrow, IReadOnlyList<CaseBinding>> BindingsOf { get; init; } = _ => [];
    }

    /// <summary>
    /// What one pattern binds over <paramref name="Input"/>, which holds the
    /// case <paramref name="Case"/> of <paramref name="Union"/> (null: the
    /// wildcard case): <paramref name="Whole"/> names the whole value, and
    /// <paramref name="Payload"/> holds the payload's binders, a positional
    /// slot that binds nothing kept as <c>_</c>. The encoder reads them as a
    /// match arm does (<see cref="SmtExprEncoder.BindCase"/>; Codex
    /// 4398829154): a type case's whole binding is the value it holds.
    /// </summary>
    private sealed record CaseBinding(
        string Input, string Union, string? Case, string? Whole, IReadOnlyList<AstNode> Payload)
    {
        public IReadOnlyList<string> Names { get; } = [
            .. Whole is null ? [] : new[] { Whole },
            .. Payload.Select(item => item is FieldAssignment named ? named.Value : item)
                .OfType<IdentifierExpr>()
                .Where(ExpressionTypes.IsBinder)
                .Select(id => id.Name)];
    }

    /// <summary>The input a fact's value is read from where its head binds
    /// by position or by field.</summary>
    private const string FactInput = "__fact";

    /// <summary>The input a union block's state is read from where a
    /// source binds.</summary>
    private const string SourceInput = "__source";

    /// <summary>
    /// What the sources of <paramref name="chain"/> that leave
    /// <paramref name="source"/> bind (#744, #1241 D16): each name read from
    /// the state, the governed field's value on a shape or an entity, or a
    /// union block's own value, which joins the inputs and holds that state.
    /// Each arrow's names are its own, read in its own guard, so two arrows
    /// may bind one name to two readings.
    /// </summary>
    private static (List<(string Name, string TypeName)> Inputs,
        System.Func<TransitionArrow, IReadOnlyList<CaseBinding>> BindingsOf,
        IReadOnlyList<(string Input, string Variant)> Events)
        SourceBindings(
            ModuleAnalysis analysis, IReadOnlyList<(string Name, string TypeName)> inputs, IReadOnlyList<TransitionArrow> chain,
            string source, string? unionHost, string? governed, TransitionsBlock block, IReadOnlyList<FieldDecl> fields)
    {
        var written = chain
            .Select(arrow => TransitionPatterns.SourceFor(arrow, source))
            .OfType<AstNode>()
            .Where(TransitionPatterns.Binds)
            .ToList();
        static IReadOnlyList<CaseBinding> None(TransitionArrow arrow) => [];
        if (written.Count == 0)
            return ([.. inputs], None, []);
        var stateType = unionHost ?? (block.TargetField is { } field ? fields.FirstOrDefault(f => f.Name == field)?.Type.Name : null);
        var baseName = unionHost is not null ? SourceInput : governed;
        if (stateType is null || baseName is null)
            return ([.. inputs], None, []);
        var stateUnion = analysis.BaseTypeName(stateType);
        var variants = analysis.EffectiveVariantsOf(stateUnion);
        IReadOnlyList<CaseBinding> BindingsOf(TransitionArrow arrow) =>
            TransitionPatterns.SourceFor(arrow, source) is { } pattern && TransitionPatterns.Binds(pattern)
                ? [CaseBindingOf(baseName, stateUnion, TransitionPatterns.StateName(pattern),
                    pattern is BindingPattern binding ? binding.Name.Name : null, ExpressionTypes.CaseOf(pattern), variants)]
                : [];
        if (unionHost is null)
            return ([.. inputs], BindingsOf, []);
        return ([.. inputs, (SourceInput, stateType)], BindingsOf, [(SourceInput, source)]);
    }

    /// <summary>What a pattern over <paramref name="input"/>, the case
    /// <paramref name="caseName"/> of <paramref name="union"/>, binds: the
    /// whole value as <paramref name="whole"/>, and the binders of
    /// <paramref name="shape"/>, the case it writes (by position or by
    /// field). A slot that tests rather than binds is not this claim's to
    /// state, as before, so it is dropped; a positional pattern over a type
    /// case, whose slots no payload field names, binds nothing.</summary>
    private static CaseBinding CaseBindingOf(
        string input, string union, string? caseName, string? whole, AstNode? shape,
        IReadOnlyList<EffectiveVariant>? variants)
    {
        var typeCase = variants?.FirstOrDefault(v => v.Name == caseName) is { Holds: not null };
        IReadOnlyList<AstNode> payload = shape switch
        {
            CallExpr call when !typeCase && call.Arguments.Any(ExpressionTypes.IsBinder) =>
                [.. call.Arguments.Select(argument => ExpressionTypes.IsBinder(argument)
                    ? argument
                    : new IdentifierExpr("_", argument.Location))],
            ConstructExpr construct =>
                [.. construct.Assignments.Where(assignment =>
                    assignment.Path.Count == 1 && ExpressionTypes.IsBinder(assignment.Value))],
            _ => [],
        };
        return new CaseBinding(input, union, caseName, whole, payload);
    }

    /// <summary>
    /// Asks whether some input takes the position after <paramref name="priors"/>:
    /// every prior guard false and the guard of <paramref name="current"/> (true when null)
    /// holding, over a record <paramref name="host"/> admits. SAT is
    /// <c>Verified</c>; <paramref name="onSat"/> may name the witness. UNSAT
    /// is <c>Failed</c>, named by <paramref name="onUnsat"/>.
    /// </summary>
    private static VerificationResult Discharge(
        ModuleVcSubject subject,
        ModuleAnalysis analysis,
        IReadOnlyList<(string Name, string TypeName)> inputs,
        HostFacts host,
        IReadOnlyList<TransitionArrow> priors,
        TransitionArrow? current,
        List<Diagnostic> diagnostics,
        UncertifiedOnce uncertified,
        System.Func<string, WitnessModel, string?> onSat,
        System.Func<string> onUnsat)
    {
        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var encoder = SmtEncoder.ForModuleVc(ctx, analysis);
            using var solver = SolverBounds.NewSolver(ctx);
            var legalInputs = new List<BoolExpr>();
            void Assume(BoolExpr fact) { solver.Assert(fact); legalInputs.Add(fact); }

            var env = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
            var consts = new List<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)>();
            foreach (var (name, typeName) in inputs)
            {
                var baseType = analysis.BaseTypeName(typeName);
                var variants = analysis.EffectiveVariantsOf(baseType);
                var term = ctx.MkConst($"__input_{name}", SmtTypeMapping.SortFor(ctx, baseType));
                encoder.NoteInput(term, baseType);
                env[name] = term;
                consts.Add((name, baseType, term, variants));
                var valueEnv = new Dictionary<string, Expr> { ["value"] = term };
                foreach (var clause in analysis.CollectInheritedChecks(typeName))
                    Assume(encoder.EncodeBool(clause.Condition, valueEnv));
                if (encoder.RepresentableRange(term, baseType) is { } range)
                    Assume(range);
                if (variants is not null)
                    encoder.AssertVariantDomain(term, baseType, variants);
            }

            // The record is one the host admits: its governed field holds
            // the chain's state, and its checks hold.
            if (host.GovernedField is { } governed
                && consts.FirstOrDefault(c => c.Name == governed) is { Variants: not null } state
                && state.Variants.Any(v => v.Name == host.Source))
            {
                Assume((BoolExpr)ctx.MkApp(
                    encoder.RecogniserFor(state.Const, state.TypeName, host.Source), state.Const));
            }
            foreach (var (input, variant) in host.Events)
            {
                if (consts.FirstOrDefault(c => c.Name == input) is { Variants: not null } bound
                    && bound.Variants.Any(v => v.Name == variant))
                {
                    Assume((BoolExpr)ctx.MkApp(
                        encoder.RecogniserFor(bound.Const, bound.TypeName, variant), bound.Const));
                }
            }
            // A pattern's names read the value it matched as a match arm
            // reads it (#744, #1241 D8/D16; Codex 4398829154), each arrow's in
            // its own guard (Codex 4397022536). A name one arrow binds to two
            // values (which the binder reports, TRULIC2003) is left out.
            Dictionary<string, Expr> EnvFor(TransitionArrow arrow)
            {
                var bound = new Dictionary<string, Expr?>(System.StringComparer.Ordinal);
                foreach (var binding in host.BindingsOf(arrow))
                {
                    var read = new Dictionary<string, Expr>(System.StringComparer.Ordinal);
                    encoder.BindCase(env[binding.Input], binding.Union, binding.Case, binding.Whole, binding.Payload, read);
                    foreach (var (name, value) in read)
                        bound[name] = bound.TryGetValue(name, out var known)
                            ? known is not null && known.Equals(value) ? known : null
                            : value;
                }
                var own = new Dictionary<string, Expr>(env, System.StringComparer.Ordinal);
                foreach (var (name, value) in bound)
                    if (value is not null)
                        own[name] = value;
                return own;
            }
            var guard = current?.Guard;
            foreach (var invariant in host.Invariants)
                Assume(Encode(encoder, invariant, env));

            var earlier = new List<BoolExpr>(legalInputs);
            BoolExpr OnReachedPath(AstNode predicate, Dictionary<string, Expr> bindings)
            {
                var depth = encoder.PathDepth;
                encoder.PushPathGuard(ctx.MkAnd(earlier.ToArray()));
                try { return Encode(encoder, predicate, bindings); }
                finally { encoder.TrimPath(depth); }
            }
            foreach (var prior in priors)
            {
                var missed = ctx.MkNot(OnReachedPath(prior.Guard!, EnvFor(prior)));
                solver.Assert(missed);
                earlier.Add(missed);
            }
            if (guard is not null)
                solver.Assert(OnReachedPath(guard, EnvFor(current!)));
            // What each case of a union input carries, read as a match arm
            // reads it, so the witness shows it (#1241). Read before the
            // domain axioms are asserted, so the facts the reads' declared
            // types carry are among them.
            var readings = consts
                .Where(c => c.Variants is not null)
                .ToDictionary(
                    c => c.Name,
                    c => c.Variants!.ToDictionary(
                        v => v.Name,
                        v => encoder.CaseReadings(c.Const, c.TypeName, v),
                        System.StringComparer.Ordinal),
                    System.StringComparer.Ordinal);
            foreach (var axiom in encoder.DomainAxioms)
                solver.Assert(axiom);

            // The terms a witness reads are registered with the check.
            var evaluations = consts
                .SelectMany(c => c.Variants is null
                    ? [c.Const]
                    : c.Variants.Select(v => ctx.MkApp(encoder.RecogniserFor(c.Const, c.TypeName, v.Name), c.Const)))
                .Concat(readings.Values.SelectMany(r => r.Values).SelectMany(r => r.Select(reading => reading.Value)))
                .ToArray();
            switch (encoder.CheckWitness(solver, legalInputs.Concat(encoder.DomainAxioms), evaluations))
            {
                case Status.SATISFIABLE:
                {
                    // The witness names the inputs the guards read, nothing else.
                    var read = priors.Select(p => p.Guard!).Append(guard).OfType<AstNode>()
                        .SelectMany(Names).ToHashSet(System.StringComparer.Ordinal);
                    var (witness, rendered) = Witness(encoder, solver.Model, consts.Where(c => read.Contains(c.Name)).ToList(), readings);
                    var message = onSat(rendered, witness);
                    return Result(subject, VerificationState.Verified, message, reason: null,
                        witness: message is null ? null : witness);
                }
                case Status.UNSATISFIABLE:
                    return Result(subject, VerificationState.Failed, onUnsat(),
                        VerificationFailureReason.TransitionArrowUnreachable);
                default:
                    return Result(subject, VerificationState.Unverified,
                        $"solver returned unknown for the guarded chain{SolverUnknown.Describe(solver.ReasonUnknown)}",
                        SolverUnknown.Classify(solver.ReasonUnknown));
            }
        }
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
        {
            uncertified.Report(diagnostics, ex.Message);
            return Result(subject, VerificationState.Refused,
                $"refused by the guarded-chain encoder: {ex.Message}", ModuleVcGenerator.RefusalReasonFor(ex));
        }
        catch (System.Exception ex)
        {
            if (ex is EncoderResourceException) throw;
            diagnostics.Add(ModuleVcGenerator.EncoderInternalDiagnostic(
                "guarded chain", subject.TargetFunction, ex.Message, new SourceLocation(subject.Line, subject.Column)));
            return Result(subject, VerificationState.Unverified, $"encoder failure: {ex.Message}",
                VerificationFailureReason.EncoderError);
        }
    }

    /// <summary>A guard reads a field as <c>self.Field</c> once the transition
    /// rewrite has rooted it; the inputs are bound by the field's own name.</summary>
    private static BoolExpr Encode(SmtExprEncoder encoder, AstNode guard, Dictionary<string, Expr> env) =>
        encoder.EncodeBool(SelfFieldNormalizer.Normalize(guard), env);

    private static IEnumerable<string> Names(AstNode node)
    {
        switch (node)
        {
            case IdentifierExpr id:
                yield return id.Name;
                break;
            case QualifiedIdentifierExpr q:
                yield return q.Parts[0];
                if (q.Parts.Count >= 2 && q.Parts[0] == "self") yield return q.Parts[1];
                break;
            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } m:
                yield return m.MemberName;
                break;
        }
        foreach (var child in AstWalk.Children(node))
            foreach (var name in Names(child))
                yield return name;
    }

    private static (WitnessModel Model, string Rendered) Witness(
        SmtExprEncoder encoder,
        RemoteModel model,
        IReadOnlyList<(string Name, string TypeName, Expr Const, IReadOnlyList<EffectiveVariant>? Variants)> consts,
        Dictionary<string, Dictionary<string, IReadOnlyList<(string? Field, Expr Value)>>> readings)
    {
        var fields = new Dictionary<string, WitnessModel>(System.StringComparer.Ordinal);
        var parts = new List<string>();
        foreach (var (name, typeName, term, variants) in consts)
        {
            string? value = variants is not null
                ? encoder.VariantInModel(model, term, typeName, variants)
                : Z3Values.Render(model.Eval(term));
            if (value is null || value.StartsWith("__", System.StringComparison.Ordinal) || value.Contains('!'))
                continue;
            if (variants is not null)
            {
                // A union input shows what its case carries, as a forall
                // counter-example does (#1241): `Integer 2`, `After { Seconds: 5 }`.
                var (text, shown) = SmtEncoder.ShowCase(model, value, readings[name][value]);
                fields[name] = shown ?? new WitnessModel(WitnessKind.Variant, VariantName: value);
                parts.Add($"{name} = {text}");
                continue;
            }
            fields[name] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: value);
            parts.Add($"{name} = {value}");
        }
        return (new WitnessModel(WitnessKind.Shape, Fields: fields), string.Join(", ", parts));
    }

    private static VerificationResult Result(
        ModuleVcSubject subject, VerificationState state, string? message, VerificationFailureReason? reason,
        WitnessModel? witness = null) =>
        new(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: state,
            Message: message,
            TargetFunction: subject.TargetFunction,
            Claim: subject.Claim,
            Reason: reason,
            Witness: witness,
            Tier: VcTier.Fast);

    /// <summary>One diagnostic per transition whose chain the encoder refuses:
    /// the command's arrows are uncertified. The code and its severity are the
    /// policy's (<c>VerificationPolicy.trulic</c>, <c>DiagnosticFor</c>): a
    /// chain the solver refuses surfaces as a claim Z3 refused does,
    /// TRULIC3006.</summary>
    private sealed class UncertifiedOnce(TransitionEntry entry, string context)
    {
        private int _reported;

        public void Report(List<Diagnostic> diagnostics, string why)
        {
            if (System.Threading.Interlocked.Exchange(ref _reported, 1) == 1) return;
            if (VerificationPolicy.ClaimKind.Forall.DiagnosticFor(
                    VerificationState.Refused.ToPolicy(), false, false, false, false, false,
                    VerificationPolicy.CrossCheckFinding.NoFinding)
                is not VerificationPolicy.DiagnosticChoice.Variants.Emit emit)
            {
                return;
            }
            diagnostics.Add(new Diagnostic(
                emit.Code,
                $"The guards of {context} are uncertified: the solver refuses them ({why}), so which arrow "
                    + "an input takes, and whether one is shadowed, is not proven",
                VerificationDischargePolicy.FromPolicy(emit.Severity),
                entry.Location)
            {
                Help = "state the guard over integers, decimals, Booleans or union variants, or cover each arrow with a verify row",
            });
        }
    }
}
